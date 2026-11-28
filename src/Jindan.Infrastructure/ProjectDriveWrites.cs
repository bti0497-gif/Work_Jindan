using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71 : IProjectDriveWrites
{
    const string FilesUrl = "https://www.googleapis.com/drive/v3/files";
    const string WriteScope = "https://www.googleapis.com/auth/drive";
    string driveClient = "", driveSecret = "";
    bool writeGranted;

    async Task EnsureWriteAccess(CancellationToken ct)
    {
        Require(Status.DriveConnected, "GOOGLE_SIGN_IN_REQUIRED");
        if (writeGranted) return;
        var grant = await AuthorizeGoogle(driveClient, driveSecret, ct, WriteScope);
        Require(Text(grant, "scope").Split(' ').Contains(WriteScope), "DRIVE_WRITE_SCOPE");
        var bearer = Text(grant, "access_token");
        Require(bearer.Length > 0, "CLOUD_TOKEN_INVALID");
        var root = await JsonAsync(FilesUrl + "/" + driveRoot + "?supportsAllDrives=true&fields=id,mimeType,trashed", bearer, null, ct);
        Require(Text(root,"id") == driveRoot && Text(root,"mimeType") == DriveEntry.FolderMime && !root.GetProperty("trashed").GetBoolean(), "DRIVE_ROOT_INVALID");
        var expiry = Expiry(grant);
        ct.ThrowIfCancellationRequested();
        RememberGrant(grant,driveClient,true); driveToken = bearer; driveExpiry = expiry; writeGranted = true;
    }

    // Re-read the complete parent chain before mutation: a previously listed folder can have moved.
    async Task<(string Parent, bool Folder)> CheckTarget(string id, bool destination, CancellationToken ct, string? moving = null,bool requireListed=true,bool allowTrashedParents=false,bool reading=false)
    {
        DriveBoundary.Id(id);
        Require(!requireListed || known.ContainsKey(id), "DRIVE_FOLDER_SCOPE");
        Require(destination || id != driveRoot, "DRIVE_PROTECTED");
        var seen = new HashSet<string>();
        string current = id, parent = "";
        bool folder = false;
        while (true)
        {
            DriveBoundary.Id(current);
            Require(current != moving && seen.Add(current), "DRIVE_MOVE_INVALID");
            var item = await JsonAsync(FilesUrl + "/" + current + "?supportsAllDrives=true&fields=id,name,parents,mimeType,trashed", driveToken,null,ct);
            Require(Text(item,"id") == current && (!item.GetProperty("trashed").GetBoolean() || allowTrashedParents && current!=driveRoot), "DRIVE_FOLDER_SCOPE");
            bool isFolder = Text(item,"mimeType") == DriveEntry.FolderMime;
            Require(reading || !isFolder || current == driveRoot || !DriveBoundary.ProtectedFolder(Text(item,"name")), "DRIVE_PROTECTED");
            if (current == id) { folder = isFolder; Require(!destination || isFolder,"DRIVE_FOLDER_SCOPE"); }
            else Require(isFolder,"DRIVE_FOLDER_SCOPE");
            if (current == driveRoot) return (parent,folder);
            Require(item.TryGetProperty("parents",out var parents) && parents.GetArrayLength() == 1,"DRIVE_FOLDER_SCOPE");
            current = parents[0].GetString() ?? "";
            if (seen.Count == 1) parent = current;
        }
    }

    async Task NameFree(string folder, string name, bool isFolder, string? except, CancellationToken ct)
    {
        ProjectFileNames.Validate(name);
        Require(!isFolder || !DriveBoundary.ProtectedFolder(name), "DRIVE_PROTECTED");
        Require(DriveBoundary.Visible(new("",name,"")), "DRIVE_PROTECTED");
        var entries = await ListDriveCore(folder,ct);
        Require(!entries.Any(e => e.Id != except && StringComparer.OrdinalIgnoreCase.Equals(e.Name,name)), "DRIVE_NAME_TAKEN");
    }

    Task Mutate(string operation, long bytes, Func<CancellationToken,Task> body, CancellationToken ct) =>
        Track(operation,bytes,()=>Run(operation,async token=>{
            await EnsureWriteAccess(token);await body(token);return true;
        },ct));

    static async Task Track(string operation,long bytes,Func<Task> action)
    {
        var counts=new Dictionary<string,object?> { ["items"]=1, ["bytes"]=bytes };
        void Log(string phase,string? code=null)=>DiagnosticLog.Write("files",operation,phase,code,ctx:counts,assembly:typeof(CloudReadService71).Assembly);
        Log("start");
        try{await action();Log("success");}
        catch(OperationCanceledException){Log("cancelled","CANCELLED");throw;}
        catch(Exception e){Log("failure",e is CloudConnectionException?e.Message:"CLOUD_REQUEST_FAILED");throw;}
    }

    async Task Metadata(HttpMethod method,string url,object data,CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method,url) { Content=JsonContent.Create(data) };
        req.Headers.Authorization = new("Bearer",driveToken);
        using var response = await http.SendAsync(req,ct);
        Require(response.IsSuccessStatusCode,Failure(response));
    }

    static string Failure(HttpResponseMessage response) => response.StatusCode switch {
        HttpStatusCode.Forbidden => "CLOUD_ACCESS_DENIED", HttpStatusCode.Unauthorized => "CLOUD_SIGN_IN_REQUIRED",
        HttpStatusCode.TooManyRequests => "CLOUD_RETRY_LATER", _ => "CLOUD_REQUEST_REJECTED" };

    public Task CreateFolderAsync(string? parent,string name,CancellationToken ct) => Mutate("drive.create",0,async token => {
        var folder = parent ?? driveRoot;
        await CheckTarget(folder,true,token); await NameFree(folder,name,true,null,token);
        await Metadata(HttpMethod.Post,FilesUrl+"?supportsAllDrives=true",new {name,mimeType=DriveEntry.FolderMime,parents=new[]{folder}},token);
    },ct);

    public Task RenameAsync(string item,string name,CancellationToken ct) => Mutate("drive.rename",0,async token => {
        var current = await CheckTarget(item,false,token); await NameFree(current.Parent,name,current.Folder,item,token);
        await Metadata(HttpMethod.Patch,FilesUrl+"/"+item+"?supportsAllDrives=true",new {name},token);
    },ct);

    public Task CopyAsync(string item,string? destination,CancellationToken ct) => Mutate("drive.copy",0,async token=>{
        var folder=destination??driveRoot;
        await CheckTarget(folder,true,token,item);
        await CopyBranch(item,folder,new HashSet<string>(),token);
    },ct);

    async Task CopyBranch(string id,string folder,HashSet<string> ancestors,CancellationToken ct){
        var source=await CheckTarget(id,false,ct);
        await CheckTarget(folder,true,ct,id);
        var entry=known[id];
        var name=ProjectFileNames.Available(entry.Name,(await ListDriveCore(folder,ct)).Select(e=>e.Name));
        ProjectFileNames.Validate(name);
        if(!source.Folder){
            await Metadata(HttpMethod.Post,FilesUrl+"/"+id+"/copy?supportsAllDrives=true",new {name,parents=new[]{folder}},ct);
            return;
        }
        Require(ancestors.Add(id),"DRIVE_MOVE_INVALID");
        var children=await ListDriveCore(id,ct);
        var copy=await JsonAsync(FilesUrl+"?supportsAllDrives=true&fields=id",driveToken,new {name,mimeType=DriveEntry.FolderMime,parents=new[]{folder}},ct);
        var newId=Text(copy,"id");DriveBoundary.Id(newId);
        await ListDriveCore(folder,ct);
        foreach(var child in children.Where(e=>!e.IsFolder || !DriveBoundary.ProtectedFolder(e.Name)))await CopyBranch(child.Id,newId,ancestors,ct);
        ancestors.Remove(id);
    }

    public Task MoveAsync(string item,string? destination,CancellationToken ct) => Mutate("drive.move",0,async token => {
        var folder = destination ?? driveRoot;
        var current = await CheckTarget(item,false,token);
        Require(folder != current.Parent,"DRIVE_MOVE_INVALID");
        await CheckTarget(folder,true,token,item);
        await NameFree(folder,known[item].Name,current.Folder,null,token);
        await Metadata(HttpMethod.Patch,FilesUrl+"/"+item+"?supportsAllDrives=true&addParents="+folder+"&removeParents="+current.Parent,new {},token);
        known.Remove(item); children.Remove(item);
    },ct);

    public Task TrashAsync(string item,CancellationToken ct) => TrashProjectAsync(item,"",ct);
    public Task TrashProjectAsync(string item,string display,CancellationToken ct) => Mutate("drive.trash",0,async token => {
        await CheckTarget(item,false,token);
        await Metadata(HttpMethod.Patch,FilesUrl+"/"+item+"?supportsAllDrives=true",new {trashed=true,appProperties=new Dictionary<string,string>{["jindanTrashRoot"]=Hash(driveRoot),["jindanTrashAt"]=DateTimeOffset.UtcNow.ToString("O"),["jindanTrashBy"]=display.Length<=24?display:""}},token);
        known.Remove(item); children.Remove(item);
    },ct);

    public Task UploadAsync(string? parent,string name,Stream source,IProgress<long>? progress,CancellationToken ct) =>
        Track("drive.upload",source.Length,async ()=>{
            var lease=await Run("drive.upload",async token=>{
                await EnsureWriteAccess(token);
                var folder=parent??driveRoot;
                await CheckTarget(folder,true,token);await NameFree(folder,name,false,null,token);
                return (folder,bearer:driveToken,stop:CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token,session.Token));
            },ct);
            using(lease.stop)await UploadSession(lease.folder,name,source,progress,lease.bearer,lease.stop.Token);
        });

    async Task<DriveFileState?> UploadSession(string folder,string name,Stream source,IProgress<long>? progress,string bearer,CancellationToken ct,string? updateId=null,string? etag=null,Action<string>? created=null)
    {
        var start="https://www.googleapis.com/upload/drive/v3/files"+(updateId==null?"":"/"+updateId)+"?uploadType=resumable&supportsAllDrives=true"+(updateId==null?"":"&fields="+StateFields);
        long length=source.Length;
        Uri? sessionUri=null;
        for(int attempt=0; sessionUri==null; attempt++)
        {
            using var request=new HttpRequestMessage(updateId==null?HttpMethod.Post:HttpMethod.Patch,start){
                Content=updateId==null?JsonContent.Create(new {name,parents=new[]{folder}}):JsonContent.Create(new Dictionary<string,string>())};
            if(etag!=null)request.Headers.TryAddWithoutValidation("If-Match",etag);
            request.Headers.Authorization=new("Bearer",bearer);
            request.Headers.Add("X-Upload-Content-Length",length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Upload-Content-Type","application/octet-stream");
            try
            {
                using var response=await http.SendAsync(request,ct);
                Require(response.StatusCode!=HttpStatusCode.PreconditionFailed,"DRIVE_CONFLICT");
                if (await Retry(response,attempt,ct)) continue;
                Require(response.IsSuccessStatusCode,Failure(response));
                sessionUri=response.Headers.Location;
                Require(sessionUri is {IsAbsoluteUri:true, Scheme:"https", IsDefaultPort:true, Host:"www.googleapis.com"} &&
                    sessionUri.AbsolutePath.StartsWith("/upload/drive/",StringComparison.Ordinal),"DRIVE_UPLOAD_FAILED");
            }
            catch(Exception e) when((e is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested && attempt<4) { await Backoff(attempt,ct); }
        }
        var buffer=new byte[1024*1024];
        long offset=0; int failures=0; bool probe=false;
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            int count=probe?0:(int)Math.Min(length-offset,buffer.Length);
            source.Position=offset;
            if(count>0) await source.ReadExactlyAsync(buffer.AsMemory(0,count),ct);
            using var req=new HttpRequestMessage(HttpMethod.Put,sessionUri){Content=new ByteArrayContent(buffer,0,count)};
            req.Headers.Authorization=new("Bearer",bearer);if(etag!=null)req.Headers.TryAddWithoutValidation("If-Match",etag);
            req.Content.Headers.ContentType=new("application/octet-stream");
            if(count>0) req.Content.Headers.ContentRange=new ContentRangeHeaderValue(offset,offset+count-1,length);
            else if(probe) req.Content.Headers.ContentRange=new ContentRangeHeaderValue(length);
            try
            {
                using var response=await http.SendAsync(req,ct);
                Require(response.StatusCode!=HttpStatusCode.PreconditionFailed,"DRIVE_CONFLICT");
                if(await Retry(response,failures,ct)) { failures++; probe=true; continue; }
                if(response.IsSuccessStatusCode){
                    Require(probe || offset+count==length,"DRIVE_UPLOAD_FAILED");progress?.Report(length);
                    if(updateId==null){
                        if(created!=null){using var reply=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));var id=Text(reply.RootElement,"id");DriveBoundary.Id(id);created(id);}
                        return null;
                    }
                    using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                    return FileState(json.RootElement);
                }
                Require((int)response.StatusCode==308,Failure(response));
                var acknowledged=0L;
                if(response.Headers.TryGetValues("Range",out var ranges)){
                    Require(RangeHeaderValue.TryParse(ranges.Single(),out var range) && range.Ranges.Count==1 &&
                        range.Ranges.First() is { From:0, To:not null },"DRIVE_UPLOAD_FAILED");
                    acknowledged=checked(range!.Ranges.First().To!.Value+1);
                }
                Require(acknowledged>=offset && acknowledged<=length,"DRIVE_UPLOAD_FAILED");
                if(acknowledged>offset) failures=0;
                else if(!probe) { Require(++failures<=4,"DRIVE_UPLOAD_FAILED"); await Backoff(failures,ct); }
                offset=acknowledged; probe=offset==length; progress?.Report(offset);
                if(probe) Require(++failures<=4,"DRIVE_UPLOAD_FAILED");
            }
            catch(Exception error) when((error is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested && failures<4)
            { await Backoff(failures++,ct); probe=true; }
        }
    }

    static Task Backoff(int attempt,CancellationToken ct) => Task.Delay(TimeSpan.FromMilliseconds(250*(1<<Math.Min(attempt,5))),ct);
    static async Task<bool> Retry(HttpResponseMessage response,int attempt,CancellationToken ct)
    {
        if(attempt>=4 || (int)response.StatusCode!=429 && (int)response.StatusCode<500)return false;
        var retry=response.Headers.RetryAfter;
        var delay=retry?.Delta ?? retry?.Date-DateTimeOffset.UtcNow;
        if(delay is {} wait && wait>=TimeSpan.Zero) await Task.Delay(wait,ct); else await Backoff(attempt,ct);
        return true;
    }
}
