using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Contracts.ProjectFiles;
using Jindan.Infrastructure.Cloud;
namespace Jindan.Startup.Server;

internal sealed class ProjectWorkspace(ProjectChoice choice, ProjectFile77 manifest, CloudReadService71 server, Func<bool> authorized) : IProjectWorkspace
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
    public Task ConnectAsync(string clientId,string clientSecret,CancellationToken ct)
    {
        RequireSession();
        if (!HasDriveRoot) throw new CloudConnectionException("DRIVE_ROOT_INVALID");
        return drive.ConnectDriveAsync(clientId,clientSecret,manifest.Drive.RootFolderId,ct);
    }
    public Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder,CancellationToken ct)
    { RequireSession(); return drive.ListDriveAsync(folder,ct); }
    public Task DownloadAsync(string file,Stream output,CancellationToken ct)
    { RequireSession(); return drive.DownloadDriveAsync(file,output,ct); }
    public void Dispose() => drive.Dispose();
}
