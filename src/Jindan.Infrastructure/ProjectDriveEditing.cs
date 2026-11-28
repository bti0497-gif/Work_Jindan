using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    const string StateFields="id,name,mimeType,md5Checksum,headRevisionId,modifiedTime,parents,appProperties";
    static DriveFileState FileState(JsonElement data){
        data.TryGetProperty("appProperties",out var props);
        string Property(string key)=>props.ValueKind==JsonValueKind.Object?Text(props,key):"";
        var rev=Text(data,"headRevisionId");var md5=Text(data,"md5Checksum");
        if(rev.Length==0)rev=md5.Length>0?md5:Text(data,"modifiedTime");
        Require(rev.Length>0,"DRIVE_VERSION_UNKNOWN");
        return new(rev,md5,data.GetProperty("parents")[0].GetString()!,Property("jindanEditor"),Property("jindanSession"),
            DateTimeOffset.TryParse(Property("jindanSince"),out var since)?since:null);
    }
    async Task<(DriveFileState State,string? ETag)> Inspect(string id,CancellationToken ct){
        Require(Status.DriveConnected,"GOOGLE_SIGN_IN_REQUIRED");
        var entry=await CheckTarget(id,false,ct,requireListed:false);
        Require(!entry.Folder,"DRIVE_SELECTION_REQUIRED");
        using var req=new HttpRequestMessage(HttpMethod.Get,FilesUrl+"/"+id+"?supportsAllDrives=true&fields="+StateFields);
        req.Headers.Authorization=new("Bearer",driveToken);
        using var response=await http.SendAsync(req,ct);Require(response.IsSuccessStatusCode,Failure(response));
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var mime=Text(json.RootElement,"mimeType");Require(!mime.StartsWith("application/vnd.google-apps.",StringComparison.Ordinal),"DRIVE_EXPORT_NOT_SUPPORTED");
        if(!known.ContainsKey(id)){
            // Recover a journal from a previous process by re-listing the live route from this root.
            var route=new Stack<string>();var folder=entry.Parent;
            while(folder!=driveRoot){
                DriveBoundary.Id(folder);Require(!route.Contains(folder),"DRIVE_FOLDER_SCOPE");route.Push(folder);
                var meta=await JsonAsync(FilesUrl+"/"+folder+"?supportsAllDrives=true&fields=parents",driveToken,null,ct);
                folder=meta.GetProperty("parents")[0].GetString()!;
            }
            await ListDriveCore(driveRoot,ct);foreach(var child in route)await ListDriveCore(child,ct);
            Require(known.ContainsKey(id),"DRIVE_FOLDER_SCOPE");
        }
        var state=FileState(json.RootElement);Require(state.Parent==entry.Parent,"DRIVE_FOLDER_SCOPE");
        return (state,response.Headers.ETag?.ToString());
    }
    public Task<IReadOnlyList<DriveVersion>> FileVersionsAsync(string id,CancellationToken ct)=>Run<IReadOnlyList<DriveVersion>>("drive.list",async token=>{
        await Inspect(id,token);
        var result=new List<DriveVersion>();var seen=new HashSet<string>();string next="";
        do{
            var query=new Dictionary<string,string>{["pageSize"]="200",["fields"]="nextPageToken,revisions(id,modifiedTime,size,lastModifyingUser(displayName),keepForever)"};
            if(next.Length>0)query["pageToken"]=next;
            var response=await JsonAsync(FilesUrl+"/"+id+"/revisions?"+Query(query),driveToken,null,token);
            foreach(var row in response.GetProperty("revisions").EnumerateArray())result.Add(new(Text(row,"id"),DateTimeOffset.TryParse(Text(row,"modifiedTime"),out var when)?when:null,long.TryParse(Text(row,"size"),out var size)?size:null,row.TryGetProperty("lastModifyingUser",out var by)?Text(by,"displayName"):null,row.TryGetProperty("keepForever",out var kept)&&kept.GetBoolean()));
            next=Text(response,"nextPageToken");Require(next==""||seen.Add(next),"CLOUD_LIST_LIMIT");
        }while(next.Length>0);
        return result.OrderByDescending(r=>r.Modified).ToArray();
    },ct);
    static string RevisionUrl(string id,string revision){
        DriveBoundary.Id(revision);return FilesUrl+"/"+id+"/revisions/"+revision;
    }
    public Task KeepRevisionAsync(string id,string revision,CancellationToken ct)=>Mutate("drive.update",0,async token=>{
        await Inspect(id,token);
        using var req=new HttpRequestMessage(HttpMethod.Patch,RevisionUrl(id,revision)){Content=JsonContent.Create(new{keepForever=true})};
        req.Headers.Authorization=new("Bearer",driveToken);
        using var response=await http.SendAsync(req,token);Require(response.IsSuccessStatusCode,Failure(response));
    },ct);
    public Task ReadRevisionAsync(string id,string revision,Stream output,CancellationToken ct)=>Run("drive.download",async token=>{
        await Inspect(id,token);
        using var req=new HttpRequestMessage(HttpMethod.Get,RevisionUrl(id,revision)+"?alt=media");
        req.Headers.Authorization=new("Bearer",driveToken);
        using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
        Require(response.IsSuccessStatusCode,Failure(response));
        using var content=await response.Content.ReadAsStreamAsync(token);await content.CopyToAsync(output,token);return true;
    },ct);
    public async Task RestoreRevisionAsync(string id,string revision,string expectedHead,CancellationToken ct){
        var state=await InspectFileAsync(id,ct);
        Require(!state.OtherEditor("",DateTimeOffset.UtcNow),"DRIVE_EDITING");
        Require(state.Revision==expectedHead,"DRIVE_CONFLICT");
        using var temp=new FileStream(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
        await ReadRevisionAsync(id,revision,temp,ct);temp.Position=0;
        await UpdateFileContentAsync(id,expectedHead,temp,ct,true);
    }
    public Task<DriveFileState> InspectFileAsync(string id,CancellationToken ct)=>Run("drive.list",async token=>(await Inspect(id,token)).State,ct);

    public Task MarkFileAsync(string id,string marker,string display,bool release,CancellationToken ct)=>Mutate("drive.edit",0,async token=>{
        var (state,etag)=await Inspect(id,token);
        if(release && state.Marker!=marker || !release && state.OtherEditor(marker,DateTimeOffset.UtcNow))return;
        using var req=new HttpRequestMessage(HttpMethod.Patch,FilesUrl+"/"+id+"?supportsAllDrives=true"){
            Content=JsonContent.Create(new {appProperties=new Dictionary<string,string?>{["jindanEditor"]=release?null:display,["jindanSince"]=release?null:DateTimeOffset.UtcNow.ToString("O"),["jindanSession"]=release?null:marker}})};
        req.Headers.Authorization=new("Bearer",driveToken);if(etag!=null)req.Headers.TryAddWithoutValidation("If-Match",etag);
        using var result=await http.SendAsync(req,token);Require(result.IsSuccessStatusCode,Failure(result));
    },ct);

    public async Task<DriveFileState> UpdateFileContentAsync(string id,string revision,Stream input,CancellationToken ct,bool restoring=false){
        DriveFileState? updated=null;
        await Track("drive.update",input.Length,async ()=>{
            var lease=await Run("drive.update",async token=>{
                await EnsureWriteAccess(token);var (state,tag)=await Inspect(id,token);
                if(restoring)Require(!state.OtherEditor("",DateTimeOffset.UtcNow),"DRIVE_EDITING");
                Require(state.Revision==revision,"DRIVE_CONFLICT");
                return (tag,bearer:driveToken,stop:CancellationTokenSource.CreateLinkedTokenSource(token,ct,lifetime.Token,session.Token));
            },ct);
            using var stop=lease.stop;var token=stop.Token;var etag=lease.tag;
            // Without a strong precondition a concurrent save between metadata GET and PATCH could be lost.
            Require(etag!=null && !etag.StartsWith("W/",StringComparison.Ordinal),"DRIVE_VERSION_UNKNOWN");
            if(input.Length>5L*1024*1024){
                updated=await UploadSession("","",input,null,lease.bearer,token,id,etag);
                return;
            }
            using var req=new HttpRequestMessage(HttpMethod.Patch,"https://www.googleapis.com/upload/drive/v3/files/"+id+"?uploadType=media&supportsAllDrives=true&fields="+StateFields){
                Content=new StreamContent(input)};
            req.Headers.Authorization=new("Bearer",lease.bearer);
            if(etag!=null)req.Headers.TryAddWithoutValidation("If-Match",etag);
            using var response=await http.SendAsync(req,token);
            Require(response.StatusCode!=HttpStatusCode.PreconditionFailed,"DRIVE_CONFLICT");Require(response.IsSuccessStatusCode,Failure(response));
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));updated=FileState(json.RootElement);
        });
        return updated!;
    }
}
