using Jindan.Contracts;
using Jindan.Core;
using Jindan.Fluent.Shared;
using W=System.Windows.Controls;
using SW=System.Windows;
namespace Jindan.Modules.Projects;

public sealed class ProjectManagement : ManagementDialog
{
    readonly W.TextBox search=new(){Width=140,ToolTip="프로젝트명 또는 작성자"};
    readonly W.CheckBox active=new(){Content="진행 중만",VerticalAlignment=SW.VerticalAlignment.Center,Margin=new(6)};
    readonly W.StackPanel detail=new(){Margin=new(0,10,0,0)};
    readonly W.Button edit,remove;
    sealed record Row(ManagedWork Item,int Progress,string State){public string Title=>Item.Title;public string Start=>Item.Start;public string End=>Item.End;public string Author=>Item.Author;}
    Row? Selected=>Grid.SelectedItem as Row;
    public ProjectManagement(IWorkManagement service,Func<string,bool>? canDelete=null):base(service,WorkKind.Project,"프로젝트 관리"){
        Grid.SelectionMode=W.DataGridSelectionMode.Single;Bar.Children.Add(ProjectPanels.Text("검색"));Bar.Children.Add(search);Bar.Children.Add(active);
        Command("추가",()=>Form(null,"",WorkAction.Create));edit=Command("수정",Edit);
        remove=Command("삭제",async()=>{if(Selected is {} target && canDelete?.Invoke(target.Item.Id)==false){Status.Text="현재 프로젝트에서 열린 보고서와 파일 작업을 먼저 마쳐 주세요.";return;}if(Selected is {} row && SW.MessageBox.Show(this,"선택한 프로젝트를 삭제할까요?","프로젝트 삭제",SW.MessageBoxButton.YesNo)==SW.MessageBoxResult.Yes)await Apply([Change(WorkKind.Project,WorkAction.Delete,row.Item)]);});
        StandardActions();Column("프로젝트 명","Title",235);Column("시작일","Start",100);Column("종료일","End",100);Column("상태","State",85);Column("진행률 (%)","Progress",110);Column("작성자","Author",100);
        W.DockPanel.SetDock(detail,W.Dock.Bottom);Body.Children.Add(detail);Body.Children.Add(Grid);
        search.TextChanged+=(_,_)=>Present();active.Click+=(_,_)=>Present();Grid.SelectionChanged+=(_,_)=>Details();
        Grid.MouseDoubleClick+=async(_,_)=>{if(Selected?.Item.CanEdit==true)await Run(Edit);};Details();
    }
    Task Edit()=>Selected is {} row?Form(row.Item,"",WorkAction.Edit):Task.CompletedTask;
    protected override void Present(){
        var id=Selected?.Item.Id;var today=DateOnly.FromDateTime(DateTime.Today);
        var children=Snapshot.Processes.ToLookup(p=>p.Parent);
        Row Map(ManagedWork item){
            ScheduleState State(ManagedWork r)=>Schedule.Get(new Dictionary<string,string>{{"startDate",r.Start},{"endDate",r.End},{"isCompleted",r.Completed?"true":"false"}},today);
            string scope=item.ProcessScope==""?item.Id:item.ProcessScope;
            var state=State(item);var states=children[scope].Select(State).Where(s=>s.IsValid).ToArray();
            int percent=children.Contains(scope)?Schedule.Average(states):state.Progress;
            return new(item,percent,Schedule.ProjectStatus(state,children[scope].Select(x=>x.Completed)));
        }
        var rows=Snapshot.Projects.Where(r=>r.Title.Contains(search.Text,StringComparison.OrdinalIgnoreCase)||r.Author.Contains(search.Text,StringComparison.OrdinalIgnoreCase))
            .Select(Map).Where(r=>active.IsChecked!=true||r.State=="진행 중").ToArray();
        Grid.ItemsSource=rows;Grid.SelectedItem=rows.FirstOrDefault(r=>r.Item.Id==id)??rows.FirstOrDefault();Details();
    }
    void Details(){
        var item=Selected?.Item;edit.IsEnabled=remove.IsEnabled=item?.CanEdit==true;
        detail.Children.Clear();if(item==null)return;
        detail.Children.Add(ProjectPanels.Text(item.Title,18));detail.Children.Add(ProjectPanels.Text($"작성자 {item.Author}    등록 {item.Created}    최종 수정 {item.Updated}"));
        detail.Children.Add(WorkEntryDialog.Preview(item.Content));
    }
}
