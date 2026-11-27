using W = System.Windows.Controls;
using Jindan.Contracts;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;
using Jindan.Core;
namespace Jindan.Modules.Tasks;
public sealed class PersonalTaskSection : IProjectSection
{
    public System.Windows.FrameworkElement Create(IProjectWorkspace workspace,IReadOnlyList<WorkRecord> processes,DateOnly today)
    {
        var label=Text("오늘 내 할 일 조회 중…");
        var lifetime=new CancellationTokenSource();
        label.Unloaded+=(_,_)=>lifetime.Cancel();
        label.Loaded+=async(_,_)=>{
            try { var count=await workspace.PersonalTaskCountAsync(today,lifetime.Token); if(!lifetime.IsCancellationRequested) label.Text=$"오늘 내 할 일   {count}건"; }
            catch(OperationCanceledException cancelled) when(lifetime.IsCancellationRequested) { DiagnosticLog.Caught("tasks",cancelled); }
            catch(Exception error) { DiagnosticLog.Caught("tasks",error); label.Text="오늘 내 할 일을 조회하지 못했습니다."; }
        };
        return label;
    }
}
