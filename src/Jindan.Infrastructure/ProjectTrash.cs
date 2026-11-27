using System.Text.Json;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    const string TrashFields="id,name,mimeType,parents,trashed,explicitlyTrashed,trashedTime,trashingUser(displayName),size,appProperties";
    static string AppProperty(JsonElement e,string key)=>e.TryGetProperty("appProperties",out var p)?Text(p,key):"";
    async Task<List<JsonElement>> TrashQuery(string filter,CancellationToken ct){
        var rows=new List<JsonElement>();var tokens=new HashSet<string>();string next="";
        do{
            var query=new Dictionary<string,string>{["q"]=filter,["supportsAllDrives"]="true",["includeItemsFromAllDrives"]="true",["pageSize"]="1000",["fields"]="nextPageToken,incompleteSearch,files("+TrashFields+")"};
            if(next.Length!=0)query["pageToken"]=next;
            var data=await JsonAsync(FilesUrl+"?"+Query(query),driveToken,null,ct);
            Require(!data.TryGetProperty("incompleteSearch",out var incomplete)||!incomplete.GetBoolean(),"DRIVE_INCOMPLETE_SEARCH");
            rows.AddRange(data.GetProperty("files").EnumerateArray());next=Text(data,"nextPageToken");
            Require(rows.Count<=20000 && (next.Length==0 || tokens.Add(next)),"CLOUD_LIST_LIMIT");
        }while(next.Length>0);
        return rows;
    }

    public Task<IReadOnlyList<ProjectTrashItem>> ProjectTrashAsync(CancellationToken ct)=>Run<IReadOnlyList<ProjectTrashItem>>("drive.list",async token=>{
        Require(Status.DriveConnected,"GOOGLE_SIGN_IN_REQUIRED");var queue=new Queue<string>();queue.Enqueue(driveRoot);
        var visited=new HashSet<string>();var items=new Dictionary<string,ProjectTrashItem>();
        void Append(JsonElement row){
            var id=Text(row,"id");DriveBoundary.Id(id);var name=Text(row,"name");var mime=Text(row,"mimeType");
            if(id==driveRoot || mime==DriveEntry.FolderMime && DriveBoundary.ProtectedFolder(name))return;
            var who=row.TryGetProperty("trashingUser",out var u)?Text(u,"displayName"):AppProperty(row,"jindanTrashBy");
            var date=Text(row,"trashedTime");if(date=="")date=AppProperty(row,"jindanTrashAt");
            items[id]=new(new(id,name,mime,long.TryParse(Text(row,"size"),out var size)?size:0),who,DateTimeOffset.TryParse(date,out var when)?when:null);
        }
        while(queue.TryDequeue(out var folder)){
            if(!visited.Add(folder))continue;
            Require(visited.Count<=20000,"CLOUD_LIST_LIMIT");
            await CheckTarget(folder,true,token,requireListed:false,allowTrashedParents:true);
            foreach(var row in await TrashQuery($"'{folder}' in parents and (trashed=true or mimeType='{DriveEntry.FolderMime}')",token)){
                if(Text(row,"mimeType")==DriveEntry.FolderMime && DriveBoundary.ProtectedFolder(Text(row,"name")))continue;
                if(row.GetProperty("trashed").GetBoolean() && (!row.TryGetProperty("explicitlyTrashed",out var explicitTrash) || explicitTrash.GetBoolean()))Append(row);
                if(Text(row,"mimeType")==DriveEntry.FolderMime){var child=Text(row,"id");DriveBoundary.Id(child);queue.Enqueue(child);}
            }
        }
        foreach(var row in await TrashQuery($"trashed=true and appProperties has {{ key='jindanTrashRoot' and value='{Hash(driveRoot)}' }}",token)){
            if(!row.TryGetProperty("parents",out var parents)||parents.GetArrayLength()==0)Append(row);
        }
        return items.Values.OrderByDescending(i=>i.DeletedAt).ToArray();
    },ct);
    public async Task<bool> RestoreProjectItemAsync(string id,CancellationToken ct){
        bool root=false;
        await Mutate("drive.restore",0,async token=>{
            DriveBoundary.Id(id);Require(id!=driveRoot,"DRIVE_PROTECTED");
            var row=await JsonAsync(FilesUrl+"/"+id+"?supportsAllDrives=true&fields="+TrashFields,driveToken,null,token);
            Require(Text(row,"id")==id && row.GetProperty("trashed").GetBoolean(),"DRIVE_FOLDER_SCOPE");
            Require(Text(row,"mimeType")!=DriveEntry.FolderMime || !DriveBoundary.ProtectedFolder(Text(row,"name")),"DRIVE_PROTECTED");
            string args="";
            if(row.TryGetProperty("parents",out var parents)&&parents.GetArrayLength()>0){
                Require(parents.GetArrayLength()==1,"DRIVE_FOLDER_SCOPE");var parent=parents[0].GetString()!;
                await CheckTarget(parent,true,token,requireListed:false,allowTrashedParents:true);
                var origin=await JsonAsync(FilesUrl+"/"+parent+"?supportsAllDrives=true&fields=trashed",driveToken,null,token);
                if(origin.GetProperty("trashed").GetBoolean()){args="&addParents="+driveRoot+"&removeParents="+parent;root=true;}
            }else{
                Require(AppProperty(row,"jindanTrashRoot")==Hash(driveRoot),"DRIVE_FOLDER_SCOPE");
                await CheckTarget(driveRoot,true,token);args="&addParents="+driveRoot;root=true;
            }
            await Metadata(HttpMethod.Patch,FilesUrl+"/"+id+"?supportsAllDrives=true"+args,new{trashed=false,appProperties=new Dictionary<string,string?>{["jindanTrashRoot"]=null,["jindanTrashBy"]=null,["jindanTrashAt"]=null}},token);
        },ct);
        return root;
    }
}
