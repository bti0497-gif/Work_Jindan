using Jindan.Contracts;
using Jindan.Core;
using Jindan.Fluent.Shared;
using W=System.Windows.Controls;
using SW=System.Windows;
namespace Jindan.Modules.Processes;

public sealed class ProcessManagement : ManagementDialog
{
    readonly W.ComboBox projects=new(){Width=165,DisplayMemberPath="Title",ToolTip="프로젝트 선택"};
    readonly W.TextBox projectSearch=new(){Width=100,ToolTip="프로젝트명 검색"}, search=new(){Width=105,ToolTip="공정명 검색"};
    readonly W.TabControl tabs=new();readonly W.StackPanel timeline=new(){Margin=new SW.Thickness(12)};
    readonly W.Button edit,remove,add,complete;
    bool filling;
    sealed class Row(ManagedWork item,ScheduleState schedule){
        public ManagedWork Item=>item;public bool Checked{get;set;}=item.Completed; public bool CanCheck=>!item.Completed;
        public string Title=>item.Title;public string Start=>item.Start;public string End=>item.End;public string Author=>item.Author;
        public string State=>item.Completed?"완료":schedule.Status=="미완료"?"지연":schedule.Status;
        public int Progress=>schedule.Progress;
    }
    string SelectedProjectId=>projects.SelectedItem is ManagedWork p?(p.ProcessScope==""?p.Id:p.ProcessScope):"";
    Row[] Selected=>Grid.SelectedItems.OfType<Row>().ToArray();
    public ProcessManagement(IWorkManagement service):base(service,WorkKind.Process,"공정 관리"){
        Bar.Children.Add(ProjectPanels.Text("프로젝트 검색"));Bar.Children.Add(projectSearch);Bar.Children.Add(projects);Bar.Children.Add(ProjectPanels.Text("공정 검색"));Bar.Children.Add(search);
        add=Command("추가",()=>Form(null,SelectedProjectId,WorkAction.Create));
        edit=Command("수정",()=>Selected is [var row]?Form(row.Item,SelectedProjectId,WorkAction.Edit):Task.CompletedTask);
        complete=Command("체크 완료",()=>Batch(WorkAction.Complete));remove=Command("선택 삭제",()=>Batch(WorkAction.Delete));StandardActions();
        var factory=new SW.FrameworkElementFactory(typeof(W.CheckBox));
        factory.SetBinding(W.CheckBox.IsEnabledProperty,new SW.Data.Binding("CanCheck"));
        factory.SetBinding(W.CheckBox.IsCheckedProperty,new SW.Data.Binding("Checked"){Mode=SW.Data.BindingMode.TwoWay,UpdateSourceTrigger=SW.Data.UpdateSourceTrigger.PropertyChanged});
        Grid.Columns.Add(new W.DataGridTemplateColumn{Header="완료 대상",CellTemplate=new SW.DataTemplate{VisualTree=factory}});
        Column("공정 명칭","Title",210);Column("시작일","Start",95);Column("종료일","End",95);Column("상태","State",69);Column("진행률 (%)","Progress",108);Column("작성자","Author",95);
        tabs.Items.Add(new W.TabItem{Header="공정 목록",Content=Grid});
        tabs.Items.Add(new W.TabItem{Header="일정 막대",Content=new W.ScrollViewer{Content=timeline}});Body.Children.Add(tabs);
        projects.SelectionChanged+=(_,_)=>{if(!filling)Rows();};projectSearch.TextChanged+=(_,_)=>Present();search.TextChanged+=(_,_)=>Rows();Grid.SelectionChanged+=(_,_)=>Buttons();
        Buttons();
    }
    void Buttons(){edit.IsEnabled=Selected is [var row]&&row.Item.CanEdit;remove.IsEnabled=Selected.Length>0&&Selected.All(r=>r.Item.CanEdit);add.IsEnabled=complete.IsEnabled=SelectedProjectId!="";}
    async Task Batch(WorkAction action){
        var rows=action==WorkAction.Complete?Grid.Items.OfType<Row>().Where(r=>r.Checked&&!r.Item.Completed).ToArray():Selected;
        if(rows.Length==0){Status.Text="먼저 처리할 공정을 선택하세요.";return;}
        if(SW.MessageBox.Show(this,$"선택한 공정 {rows.Length}개를 {(action==WorkAction.Delete?"삭제":"완료 처리")}할까요?","공정 관리",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        await Apply(rows.Select(r=>Change(WorkKind.Process,action,r.Item)).ToArray());
    }
    protected override void Present(){
        string previous=(projects.SelectedItem as ManagedWork)?.Id??Service.CurrentProcessProject;
        var items=Snapshot.Projects.Where(p=>p.Title.Contains(projectSearch.Text,StringComparison.OrdinalIgnoreCase)).ToArray();
        filling=true;try{projects.ItemsSource=items;projects.SelectedItem=items.FirstOrDefault(p=>p.Id==previous)??items.FirstOrDefault();}finally{filling=false;}
        Rows();
    }
    void Rows(){
        var today=DateOnly.FromDateTime(DateTime.Today);
        var rows=Snapshot.Processes.Where(x=>x.Parent==SelectedProjectId&&x.Title.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>x.Start)
            .Select(x=>new Row(x,Schedule.Get(new Dictionary<string,string>{{"startDate",x.Start},{"endDate",x.End},{"isCompleted",x.Completed?"true":"false"}},today))).ToArray();
        Grid.ItemsSource=rows;Buttons();timeline.Children.Clear();
        var spans=rows.Where(r=>DateOnly.TryParse(r.Start,out _)&&DateOnly.TryParse(r.End,out _)).Select(r=>(row:r,a:DateOnly.Parse(r.Start),b:DateOnly.Parse(r.End))).Where(x=>x.b>=x.a).ToArray();
        if(spans.Length==0)return;
        int min=spans.Min(x=>x.a.DayNumber),days=spans.Max(x=>x.b.DayNumber)-min+1;
        timeline.Children.Add(ProjectPanels.Text($"{DateOnly.FromDayNumber(min):yyyy-MM-dd}    —    {DateOnly.FromDayNumber(min+days-1):yyyy-MM-dd}"));
        foreach(var (row,a,b) in spans){
            timeline.Children.Add(ProjectPanels.Text($"{row.Title}   {row.Start} – {row.End}   {row.State}"));
            var track=new W.Grid{Height=12,Background=SW.Media.Brushes.AliceBlue};
            foreach(int length in new[]{a.DayNumber-min,b.DayNumber-a.DayNumber+1,min+days-1-b.DayNumber})track.ColumnDefinitions.Add(new(){Width=new SW.GridLength(length,SW.GridUnitType.Star)});
            var bar=new W.Border{Background=row.Item.Completed?SW.Media.Brushes.SeaGreen:SW.Media.Brushes.SteelBlue};W.Grid.SetColumn(bar,1);track.Children.Add(bar);timeline.Children.Add(track);
        }
    }
}
