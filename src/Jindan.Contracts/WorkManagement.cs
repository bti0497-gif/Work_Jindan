namespace Jindan.Contracts;

public enum WorkKind { Project, Process }
public enum WorkAction { Create, Edit, Complete, Delete }

public sealed record ManagedWork(string Id,string Parent,string Title,string Start,string End,string Content,
    string Author,string Created,string Updated,string Version,bool Completed,bool CanEdit,string ProcessScope="");
public sealed record ManagementList(IReadOnlyList<ManagedWork> Projects,IReadOnlyList<ManagedWork> Processes,bool FromCache=false);
public sealed record WorkChange(WorkKind Kind,WorkAction Action,string Id,string Parent,string Version,string Title="",
    string Start="",string End="",string Content="");

public interface IWorkManagement
{
    string CurrentProcessProject { get; }
    string DraftDirectory { get; }
    Task<ManagementList> ReadAsync(CancellationToken ct);
    Task SaveAsync(IReadOnlyList<WorkChange> changes,CancellationToken ct);
}
