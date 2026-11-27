namespace Jindan.Contracts.Drive;

public sealed record DriveFileState(string Revision,string Md5,string Parent,string Editor,string Marker,DateTimeOffset? Since)
{
    public bool OtherEditor(string marker,DateTimeOffset now) =>
        Marker.Length>0 && Marker!=marker && Since is {} started && started>now.AddHours(-12);
}

public interface IProjectDriveEditing
{
    Task<DriveFileState> InspectAsync(string id,CancellationToken ct);
    Task<DriveFileState> UpdateContentAsync(string id,string expectedRevision,Stream input,CancellationToken ct);
    Task MarkAsync(string id,string marker,bool release,CancellationToken ct);
}
