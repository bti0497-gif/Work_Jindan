namespace Jindan.Contracts.Drive;

public sealed record DriveFileState(string Revision,string Md5,string Parent,string Editor,string Marker,DateTimeOffset? Since)
{
    public bool OtherEditor(string marker,DateTimeOffset now) =>
        Marker.Length>0 && Marker!=marker && Since is {} started && started>now.AddHours(-12);
}

public sealed record DriveVersion(string Revision,DateTimeOffset? Modified,long? Size,string? ModifiedBy=null,bool Kept=false);

public interface IProjectDriveEditing
{
    Task<IReadOnlyList<DriveVersion>> VersionsAsync(string id,CancellationToken ct);
    Task ReadRevisionAsync(string id,string revision,Stream target,CancellationToken ct)=>throw new NotSupportedException();
    Task KeepRevisionAsync(string id,string revision,CancellationToken ct)=>throw new NotSupportedException();
    Task RestoreRevisionAsync(string id,string revision,string expectedHead,CancellationToken ct)=>throw new NotSupportedException();
    Task<DriveFileState> InspectAsync(string id,CancellationToken ct);
    Task<DriveFileState> UpdateContentAsync(string id,string expectedRevision,Stream input,CancellationToken ct);
    Task MarkAsync(string id,string marker,bool release,CancellationToken ct);
}
