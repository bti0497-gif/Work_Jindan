using W = System.Windows.Controls;
using Jindan.Contracts;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;
using Jindan.Core;
namespace Jindan.Modules.Processes;
public sealed class ProcessSection(Action? manage=null) : IProjectSection
{
    public bool UsesProcessList => true;
    public System.Windows.FrameworkElement Create(IProjectWorkspace workspace,IReadOnlyList<WorkRecord> processes,DateOnly today)
    {
        var panel=new W.StackPanel();
        panel.Children.Add(Text("공정별 진행 상황",18));
        if(manage!=null)panel.Children.Add(Action("공정 관리","WorkspaceQuiet",(_,_)=>manage()));
        foreach(var process in processes)
        {
            var state=Schedule.Get(process.Fields,today);
            var complete=process.Fields.GetValueOrDefault("isCompleted")=="true";
            panel.Children.Add(Text($"{process.Fields["title"]}   ·   {(complete?"완료":state.Status)}   ·   {state.Progress}%"));
            panel.Children.Add(new W.ProgressBar {Value=state.Progress,Maximum=100,Height=5});
            panel.Children.Add(Text($"{process.Fields["startDate"]} – {process.Fields["endDate"]}",12));
        }
        if(processes.Count==0) panel.Children.Add(Text("등록된 공정이 없습니다."));
        return Card(panel);
    }
}
