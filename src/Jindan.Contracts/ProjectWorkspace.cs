using Jindan.Contracts.Drive;

namespace Jindan.Contracts;

public interface IProjectWorkspace : IDisposable
{
    ITeamBoard Board => throw new NotSupportedException();
    ITeamMembers Members => throw new NotSupportedException();
    ITeamTasks TeamTasks => throw new NotSupportedException();
    IWorkManagement Management => throw new NotSupportedException();
    WorkRecord Project { get; }
    bool HasDriveRoot { get; }
    bool DriveConnected { get; }
    Task<IReadOnlyList<WorkRecord>> ProcessesAsync(CancellationToken ct);
    Task<int> PersonalTaskCountAsync(DateOnly day, CancellationToken ct);
    Task<bool> ConnectConfiguredAsync(bool interactive,CancellationToken ct)=>Task.FromResult(false);
    Task ConnectAsync(string clientId, string clientSecret, CancellationToken ct);
    Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder, CancellationToken ct);
    Task<IReadOnlyList<DriveEntry>> SearchFolderAsync(string? folder,string query,CancellationToken ct)=>FilesAsync(folder,ct);
    string? WorkCacheDirectory => null;
    Task DownloadSourceAsync(string id,Stream target,long remaining,CancellationToken ct) => throw new NotSupportedException();
    IProjectTrash Trash => throw new NotSupportedException();
    IProjectDriveEditing Editing => throw new NotSupportedException();
    IProjectDriveWrites Writes => throw new NotSupportedException();
    Task<IReadOnlyList<DriveEntry>> RefreshFilesAsync(string? folder,CancellationToken ct) => FilesAsync(folder,ct);
    Task DownloadAsync(string file, Stream output, CancellationToken ct);
}
