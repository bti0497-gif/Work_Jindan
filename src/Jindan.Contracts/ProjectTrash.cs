namespace Jindan.Contracts.Drive;

public sealed record ProjectTrashItem(DriveEntry Entry,string DeletedBy,DateTimeOffset? DeletedAt);
public interface IProjectTrash
{
    Task<IReadOnlyList<ProjectTrashItem>> ListAsync(CancellationToken ct);
    Task<bool> RestoreAsync(string id,CancellationToken ct);
}
