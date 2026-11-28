using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Jindan.Contracts;

internal static partial class ProjectWorkspaceChecks
{
    sealed class ProcessDatesFixture:IWorkManagement
    {
        public string CurrentProcessProject=>"p";
        public string DraftDirectory=>Path.GetTempPath();
        public Task<ManagementList> ReadAsync(CancellationToken ct){
            var project=new ManagedWork("p","","시험 프로젝트","2001-01-01","2001-02-01","","시험","","","v",false,true);
            return Task.FromResult(new ManagementList([project],[project with{Id="a",Parent="p"},project with{Id="b",Parent="p",Start="invalid",Completed=true}]));
        }
        public Task SaveAsync(IReadOnlyList<WorkChange> changes,CancellationToken ct)=>throw new NotSupportedException();
    }
    public static void ProcessStatuses(Action<bool,string> check)
    {
        var dateService=new ProcessDatesFixture();
        var processes=new Jindan.Modules.Processes.ProcessManagement(dateService);
        processes.Show();processes.Dispatcher.Invoke(()=>{}, DispatcherPriority.ApplicationIdle);processes.UpdateLayout();
        check(All<TextBlock>(processes).Any(t=>t.Text=="미완료") && All<TextBlock>(processes).Any(t=>t.Text=="판정보류"),"process management uses Electron overdue and invalid-date labels");
        processes.Close();
        var records=dateService.ReadAsync(default).Result.Processes.Select(p=>new WorkRecord(p.Id,"processes","p","",1,false,new(){
            ["title"]=p.Title,["startDate"]=p.Start,["endDate"]=p.End,["isCompleted"]=p.Completed?"true":"false"})).ToArray();
        using var workspace=new Fixture();
        var section=new Jindan.Modules.Processes.ProcessSection().Create(workspace,records,DateOnly.FromDateTime(DateTime.Today));
        check(All<TextBlock>(section).Any(t=>t.Text.Contains("미완료")) && All<TextBlock>(section).Any(t=>t.Text.Contains("판정보류")),"dashboard process labels match management");
    }
}
