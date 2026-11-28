using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Contracts.ProjectFiles;
using Jindan.Infrastructure.Cloud;
using Jindan.Infrastructure.Drive;
namespace Jindan.Startup.Server;

internal sealed partial class ProjectWorkspace(ProjectChoice choice, ProjectFile77 manifest, CloudReadService71 server, string user, string display, DriveGrantVault vault, Func<bool> authorized) : IProjectWorkspace, IProjectDriveWrites, IProjectDriveEditing, IProjectTrash, IWorkManagement, ITeamTasks, ITeamBoard, ITeamMembers, IDriveListingProvider
{
    // Each selected project has a separate root, token and reachable-file set.
    private readonly CloudReadService71 drive = new(){GrantVault=vault};
    public WorkRecord Project { get; } = new(choice.Id,"projects",null,"",1,false,new() {
        ["title"]=choice.Name, ["startDate"]=choice.StartDate, ["endDate"]=choice.EndDate });
    public bool HasDriveRoot => !string.IsNullOrWhiteSpace(manifest.Drive.RootFolderId);
    public bool DriveConnected => authorized() && drive.Status.DriveConnected;
    private void RequireSession()
    {
        if (!authorized()) throw new CloudConnectionException("FIREBASE_SIGN_IN_REQUIRED");
    }
    public async Task<IReadOnlyList<WorkRecord>> ProcessesAsync(CancellationToken ct)
    {
        RequireSession();
        var rows = await server.ReadProcessesAsync(manifest.Server.ScopeProjectId, ct);
        return rows.Select(r => r with {ProjectId=choice.Id}).ToArray();
    }
    public ITeamTasks TeamTasks => this;
    public Task<IReadOnlyList<TeamTask>> ReadTasksAsync(CancellationToken ct)
    { RequireSession(); return server.ReadTasksAsync(ct); }
    public Task SaveTaskAsync(TaskEdit edit, CancellationToken ct)
    { RequireSession(); return server.SaveTaskAsync(edit,ct); }
    public Task<int> PersonalTaskCountAsync(DateOnly day,CancellationToken ct)
    { RequireSession(); return server.PersonalTaskCountAsync(day,ct); }
    readonly SemaphoreSlim connecting=new(1);
    public async Task<bool> ConnectConfiguredAsync(bool interactive,CancellationToken ct){
        RequireSession();
        await connecting.WaitAsync(ct);
        try{
            if(DriveConnected)return true;
            var host=new DirectoryInfo(AppContext.BaseDirectory);
            string root=host.Name=="host" && host.Parent?.Name=="modules"?host.Parent.Parent!.FullName:
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan");
            var path=Path.Combine(root,"config","project-drive.json");
            if(!File.Exists(path))return false;
            using var stream=File.OpenRead(path);if(stream.Length>65536)return false;
            using var json=await System.Text.Json.JsonDocument.ParseAsync(stream,cancellationToken:ct);
            var config=json.RootElement;
            if(!config.TryGetProperty("client_id",out var id)||!config.TryGetProperty("client_secret",out var secret))return false;
            if(!interactive && vault.Read(id.GetString()!)==null)return false;
            return await ConnectCore(id.GetString()!,secret.GetString()!,interactive,ct);
        }finally{connecting.Release();}
    }
    public async Task ConnectAsync(string clientId,string clientSecret,CancellationToken ct)=>await ConnectCore(clientId,clientSecret,true,ct);
    async Task<bool> ConnectCore(string clientId,string clientSecret,bool interactive,CancellationToken ct)
    {
        RequireSession();
        if (!HasDriveRoot) throw new CloudConnectionException("DRIVE_ROOT_INVALID");
        if(!await drive.ConnectProjectDriveAsync(clientId,clientSecret,manifest.Drive.RootFolderId,interactive,ct))return false;
        RequireSession();
        cache?.Dispose();
        cache = new DriveListingCache(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan","drive-cache"),new DriveScope(user,choice.Id,manifest.Drive.RootFolderId),this);
        primed.Clear();return true;
    }

    DriveListingCache? cache;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> primed = new();
    public string WorkCacheDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan","drive-work",user,
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(choice.Id+"\0"+manifest.Drive.RootFolderId))));
    public async Task DownloadSourceAsync(string id,Stream target,long remaining,CancellationToken ct){
        RequireSession();var before=await drive.InspectFileAsync(id,ct);
        await drive.DownloadDriveAsync(id,target,ct,remaining);
        var after=await drive.InspectFileAsync(id,ct);RequireSession();
        if(before.Revision!=after.Revision)throw new CloudConnectionException("DRIVE_CONFLICT");
    }
    public IProjectTrash Trash=>this;
    Task<IReadOnlyList<ProjectTrashItem>> IProjectTrash.ListAsync(CancellationToken ct){RequireSession();return drive.ProjectTrashAsync(ct);}
    async Task<bool> IProjectTrash.RestoreAsync(string id,CancellationToken ct){
        RequireSession();var moved=await drive.RestoreProjectItemAsync(id,ct);primed.Clear();return moved;
    }
    public IProjectDriveEditing Editing=>this;
    public Task<IReadOnlyList<DriveVersion>> VersionsAsync(string id,CancellationToken ct){RequireSession();return drive.FileVersionsAsync(id,ct);}
    public Task ReadRevisionAsync(string id,string revision,Stream target,CancellationToken ct){RequireSession();return drive.ReadRevisionAsync(id,revision,target,ct);}
    public Task KeepRevisionAsync(string id,string revision,CancellationToken ct){RequireSession();return drive.KeepRevisionAsync(id,revision,ct);}
    public Task RestoreRevisionAsync(string id,string revision,string expectedHead,CancellationToken ct)=>Change(()=>drive.RestoreRevisionAsync(id,revision,expectedHead,ct),id,null);
    public Task<DriveFileState> InspectAsync(string id,CancellationToken ct){RequireSession();return drive.InspectFileAsync(id,ct);}
    public Task MarkAsync(string id,string marker,bool release,CancellationToken ct){RequireSession();return drive.MarkFileAsync(id,marker,display,release,ct);}
    public async Task<DriveFileState> UpdateContentAsync(string id,string revision,Stream input,CancellationToken ct){
        DriveFileState? result=null;
        await Change(async()=>{result=await drive.UpdateFileContentAsync(id,revision,input,ct);},id,null);
        return result!;
    }
    public IProjectDriveWrites Writes => this;
    bool IDriveListingProvider.IsSynthetic => false;
    async Task<DriveListing> IDriveListingProvider.ListAsync(DriveScope scope,string folder,CancellationToken ct)
        => new(scope,folder,await drive.ListDriveAsync(folder,ct));

    async Task<IReadOnlyList<DriveEntry>> List(string? folder,bool force,CancellationToken ct)
    {
        RequireSession();
        if (!DriveConnected || cache == null) throw new CloudConnectionException("GOOGLE_SIGN_IN_REQUIRED");
        var id=folder??cache.Scope.RootId;
        ct.ThrowIfCancellationRequested();
        var result=await cache.RefreshAsync(id,force || !primed.ContainsKey(id)).WaitAsync(ct);
        primed[id]=0;
        return result.Entries;
    }
    public async Task<IReadOnlyList<DriveEntry>> SearchFolderAsync(string? folder,string query,CancellationToken ct){
        RequireSession();
        var current=cache??throw new CloudConnectionException("GOOGLE_SIGN_IN_REQUIRED");
        var id=folder??current.Scope.RootId;
        var result=await current.RefreshAsync(id,false,ct,async(scope,parent,token)=>
            new DriveListing(scope,parent,await drive.SearchFolderListingAsync(parent,query,token)));
        return result.Entries;
    }
    public Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder,CancellationToken ct) => List(folder,false,ct);
    public Task<IReadOnlyList<DriveEntry>> RefreshFilesAsync(string? folder,CancellationToken ct) => List(folder,true,ct);
    async Task Change(Func<Task> operation, string? item,string? destination)
    {
        RequireSession();
        var current=cache??throw new CloudConnectionException("GOOGLE_SIGN_IN_REQUIRED");
        var folders=current.ReadSnapshot().Where(f=>f.FolderId==(destination??current.Scope.RootId) || f.Entries.Any(e=>e.Id==item)).Select(f=>f.FolderId).ToArray();
        try { await operation(); }
        finally {
            foreach(var id in folders){
                primed.TryRemove(id,out _);
                try { current.Invalidate(id); }
                catch(DriveBoundaryException e) when(e.Code=="DRIVE_FOLDER_SCOPE"){ DiagnosticLog.Caught("files",e); }
                catch(ObjectDisposedException) when(cache==current && !DriveConnected){ /* Project was closed during transfer. */ }
            }
        }
    }
    public Task CreateFolderAsync(string? folder,string name,CancellationToken ct) =>
        Change(()=>drive.CreateFolderAsync(folder,name,ct),null,folder);
    public Task RenameAsync(string item,string name,CancellationToken ct) =>
        Change(()=>drive.RenameAsync(item,name,ct),item,null);
    public Task CopyAsync(string item,string? folder,CancellationToken ct) => Change(()=>drive.CopyAsync(item,folder,ct),item,folder);
    public Task MoveAsync(string item,string? folder,CancellationToken ct) =>
        Change(()=>drive.MoveAsync(item,folder,ct),item,folder);
    public Task TrashAsync(string item,CancellationToken ct) =>
        Change(()=>drive.TrashProjectAsync(item,display,ct),item,null);
    public Task UploadAsync(string? folder,string name,Stream input,IProgress<long>? progress,CancellationToken ct) =>
        Change(()=>drive.UploadAsync(folder,name,input,progress,ct),null,folder);
    public Task DownloadAsync(string file,Stream output,CancellationToken ct)
    { RequireSession(); return drive.DownloadDriveAsync(file,output,ct); }
    public void Dispose() { cache?.Dispose(); drive.Dispose(); boardDrive.Dispose(); }
}
