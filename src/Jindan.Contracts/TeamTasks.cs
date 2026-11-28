namespace Jindan.Contracts;

public sealed record TeamTask(string Id, DateOnly Date, string Content, bool IsPublic, string Author,
    bool CanEdit, string Version);
public sealed record TaskEdit(string Id, DateOnly Date, string Content, bool IsPublic, string Version, bool Delete = false);

public interface ITeamTasks
{
    string DraftDirectory { get; }
    Task<IReadOnlyList<TeamTask>> ReadTasksAsync(CancellationToken ct);
    Task SaveTaskAsync(TaskEdit edit, CancellationToken ct);
}
