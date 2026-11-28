using System.Net;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;
namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    // This connection is private to the board adapter. Never insert protected folders into the explorer's reachable-file cache.
    async Task<string> BoardChild(string parent,string name,bool create,CancellationToken ct)
    {
        DriveBoundary.Id(parent);
        var matches=new List<string>();string next="";var seen=new HashSet<string>();
        do{
            var args=new Dictionary<string,string>{["q"]=$"'{parent}' in parents and trashed=false and mimeType='{DriveEntry.FolderMime}'",
                ["fields"]="nextPageToken,incompleteSearch,files(id,name,parents,mimeType,trashed)",["pageSize"]="1000",["supportsAllDrives"]="true",["includeItemsFromAllDrives"]="true"};
            if(next!="")args["pageToken"]=next;
            var found=await JsonAsync(FilesUrl+"?"+Query(args),driveToken,null,ct);
            Require(!found.TryGetProperty("incompleteSearch",out var incomplete)||!incomplete.GetBoolean(),"DRIVE_INCOMPLETE_SEARCH");
            foreach(var f in found.GetProperty("files").EnumerateArray()){
                var n=Text(f,"name");
                if(!string.Equals(name,n,StringComparison.OrdinalIgnoreCase)&&!(name=="resources"&&string.Equals(n,"resouces",StringComparison.OrdinalIgnoreCase)))continue;
                Require(DirectChild(f,parent)&&Text(f,"mimeType")==DriveEntry.FolderMime,"DRIVE_FOLDER_SCOPE");
                string id=Text(f,"id");DriveBoundary.Id(id);matches.Add(id);
            }
            next=Text(found,"nextPageToken");Require(next==""||seen.Add(next),"CLOUD_PAGE_INVALID");
        }while(next!="");
        if(matches.Count==1)return matches[0];
        Require(matches.Count==0&&create,"DRIVE_FOLDER_SCOPE");
        await JsonAsync(FilesUrl+"?supportsAllDrives=true",driveToken,new{name,parents=new[]{parent},mimeType=DriveEntry.FolderMime},ct);
        return await BoardChild(parent,name,false,ct);
    }
    static bool DirectChild(JsonElement f,string parent)=>f.TryGetProperty("trashed",out var t)&&!t.GetBoolean()&&
        f.TryGetProperty("parents",out var parents)&&parents.GetArrayLength()==1&&parents[0].GetString()==parent;
    async Task<string> ResourceFolder(bool create,CancellationToken ct){
        await EnsureWriteAccess(ct);
        var root=await JsonAsync(FilesUrl+"/"+driveRoot+"?supportsAllDrives=true&fields=id,mimeType,trashed",driveToken,null,ct);
        Require(Text(root,"id")==driveRoot&&Text(root,"mimeType")==DriveEntry.FolderMime&&!root.GetProperty("trashed").GetBoolean(),"DRIVE_ROOT_INVALID");
        return await BoardChild(await BoardChild(driveRoot,".system",create,ct),"resources",create,ct);
    }
    async Task CheckResource(string id,string folder,CancellationToken ct){
        DriveBoundary.Id(id);
        var file=await JsonAsync(FilesUrl+"/"+id+"?supportsAllDrives=true&fields=id,parents,mimeType,trashed",driveToken,null,ct);
        Require(Text(file,"id")==id&&DirectChild(file,folder)&&!Text(file,"mimeType").StartsWith("application/vnd.google-apps.",StringComparison.Ordinal),"DRIVE_FOLDER_SCOPE");
    }
    public IBoardUploads BoardUploads()=>new Uploads(this);
    sealed class Uploads(CloudReadService71 store):IBoardUploads
    {
        readonly HashSet<string> pending=[];
        public Task<CloudAttachment> UploadAsync(string name,Stream source,CancellationToken ct)=>store.Community("board","drive.upload",1,async token=>{
            Require(name.Length is >0 and <=255 && Path.GetFileName(name)==name && !name.Any(char.IsControl),"DRIVE_INVALID_NAME");
            var folder=await store.ResourceFolder(true,token);string id="";
            await store.UploadSession(folder,name,source,null,store.driveToken,token,created:value=>{id=value;pending.Add(value);});
            string mime=(OperatingSystem.IsWindows()?Microsoft.Win32.Registry.GetValue(@"HKEY_CLASSES_ROOT\"+Path.GetExtension(name),"Content Type",null) as string:null)??"application/octet-stream";
            return new CloudAttachment(id,name,source.Length,mime);
        },ct);
        public void Accept()=>pending.Clear();
        public Task RollbackAsync(CancellationToken ct)=>store.Community("board","drive.trash",pending.Count,async token=>{
            if(pending.Count==0)return true;
            var folder=await store.ResourceFolder(false,token);
            foreach(string id in pending.ToArray()){
                await store.CheckResource(id,folder,token);
                await store.Metadata(HttpMethod.Patch,FilesUrl+"/"+id+"?supportsAllDrives=true",new{trashed=true},token);
                pending.Remove(id);
            }
            return true;
        },ct);
    }
    public Task BoardDownloadAsync(string id,Stream target,CancellationToken ct)=>Community("board","drive.download",1,async token=>{
        await CheckResource(id,await ResourceFolder(false,token),token);
        using var req=new HttpRequestMessage(HttpMethod.Get,FilesUrl+"/"+id+"?alt=media&supportsAllDrives=true");req.Headers.Authorization=new("Bearer",driveToken);
        using var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);Require(res.IsSuccessStatusCode,Failure(res));
        using var body=await res.Content.ReadAsStreamAsync(token);await body.CopyToAsync(target,token);return true;
    },ct);
}
