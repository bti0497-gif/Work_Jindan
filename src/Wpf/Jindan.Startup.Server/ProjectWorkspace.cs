using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Contracts.ProjectFiles;
using Jindan.Infrastructure.Cloud;
using Jindan.Infrastructure.Drive;
namespace Jindan.Startup.Server;

internal sealed class ProjectWorkspace(ProjectChoice choice, ProjectFile77 manifest, CloudReadService71 server, string user, Func<bool> authorized) : IProjectWorkspace, IProjectDriveWrites, IDriveListingProvider
{
    // Each selected project has a separate root, token and reachable-file set.
    private readonly CloudReadService71 drive = new();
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
    public Task<int> PersonalTaskCountAsync(DateOnly day,CancellationToken ct)
    { RequireSession(); return server.PersonalTaskCountAsync(day,ct); }
    public async Task ConnectAsync(string clientId,string clientSecret,CancellationToken ct)
    {
        RequireSession();
        if (!HasDriveRoot) throw new CloudConnectionException("DRIVE_ROOT_INVALID");
        await drive.ConnectDriveAsync(clientId,clientSecret,manifest.Drive.RootFolderId,ct);
        cache?.Dispose();
        cache = new DriveListingCache(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan","drive-cache"),new DriveScope(user,choice.Id,manifest.Drive.RootFolderId),this);
        primed.Clear();
    }

    DriveListingCache? cache;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> primed = new();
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
        Change(()=>drive.TrashAsync(item,ct),item,null);
    public Task UploadAsync(string? folder,string name,Stream input,IProgress<long>? progress,CancellationToken ct) =>
        Change(()=>drive.UploadAsync(folder,name,input,progress,ct),null,folder);
    public Task DownloadAsync(string file,Stream output,CancellationToken ct)
    { RequireSession(); return drive.DownloadDriveAsync(file,output,ct); }
    public void Dispose() { cache?.Dispose(); drive.Dispose(); }
}
