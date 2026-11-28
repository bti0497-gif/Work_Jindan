using W = System.Windows.Controls;
using Jindan.Contracts;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;
using Jindan.Core;
namespace Jindan.Modules.Dashboard;
public sealed class ProjectOverview : W.ScrollViewer
{
    public ProjectOverview(IProjectWorkspace workspace,params IProjectSection[] sections)
    {
        ProjectPanels.Theme(this);
        Background=System.Windows.Media.Brushes.WhiteSmoke;
        var body=new W.StackPanel {Margin=new System.Windows.Thickness(24),MaxWidth=1200};
        Content=body; VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto;
        var project=workspace.Project;var title=Text(project.Fields["title"],26);
        body.Children.Add(title);
        var dates=Text($"{project.Fields["startDate"]} – {project.Fields["endDate"]}");body.Children.Add(dates);
        var status=Text("공정 조회 중…");body.Children.Add(status);
        var progress=new W.ProgressBar {Height=6,IsIndeterminate=true};body.Children.Add(progress);
        var lifetime=new CancellationTokenSource();
        Unloaded+=(_,_)=>lifetime.Cancel();
        Loaded+=async(_,_)=>{
            var today=DateOnly.FromDateTime(DateTime.Today);
            DiagnosticLog.Write("dashboard","module.open","start");
            try
            {
                var rows=await workspace.ProcessesAsync(lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                var percent=Schedule.ProjectProgress(project,rows,today);
                status.Text=$"{Schedule.ProjectStatus(Schedule.Get(project.Fields,today),rows.Select(r=>r.Fields.GetValueOrDefault("isCompleted")=="true"))}   ·   일정 진행률 {percent}%   ·   완료 공정 {rows.Count(r=>r.Fields.GetValueOrDefault("isCompleted")=="true")} / {rows.Count}";
                progress.IsIndeterminate=false;progress.Value=percent;
                foreach(var section in sections)body.Children.Add(section.Create(workspace,rows,today));
                DiagnosticLog.Write("dashboard","module.open","success");
            }
            catch(OperationCanceledException cancelled) when(lifetime.IsCancellationRequested) { DiagnosticLog.Caught("dashboard",cancelled); }
            catch(Exception error)
            {
                DiagnosticLog.Caught("dashboard",error); progress.Visibility=System.Windows.Visibility.Collapsed;
                status.Text="공정 정보를 읽지 못했습니다. 프로젝트 대시보드를 다시 열어 주세요.";
                // Keep independent sections available on a process-service failure.
                foreach(var section in sections.Where(s=>s is not null && s.UsesProcessList==false))
                    body.Children.Add(section.Create(workspace,[],today));
            }
        };
    }
}
