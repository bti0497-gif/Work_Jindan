using Jindan.Contracts;
using Jindan.Fluent.Shared;
using System.Globalization;
using System.IO;
using System.Text.Json;
using SW = System.Windows;
using W = System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Binding = System.Windows.Data.Binding;

namespace Jindan.Modules.Tasks;

public sealed class TeamTaskWindow : SW.Window
{
    readonly ITeamTasks service;
    readonly W.Calendar calendar = new() { SelectedDate = DateTime.Today, Width = 260, Margin = new(0,0,12,0) };
    readonly W.DataGrid list = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
        SelectionMode = W.DataGridSelectionMode.Single };
    readonly W.TextBlock summary = ProjectPanels.Text("");
    readonly W.TextBlock notice = ProjectPanels.Text("");
    readonly W.Button change, remove;
    readonly W.DockPanel panel = new() { Margin = new(16) };
    readonly CancellationTokenSource lifetime = new();
    IReadOnlyList<TeamTask> tasks = [];
    bool busy;
    public event Action? Saved;
    TeamTask? Selected => list.SelectedItem as TeamTask;

    public TeamTaskWindow(ITeamTasks service)
    {
        this.service = service;
        Title = "할일관리"; Width = 845; Height = 510; MinWidth = 650; MinHeight = 350;
        WindowStartupLocation = SW.WindowStartupLocation.CenterOwner;
        ProjectPanels.Theme(this); Content = panel;
        var toolbar = new W.WrapPanel();
        W.DockPanel.SetDock(toolbar,W.Dock.Top); panel.Children.Add(toolbar);
        void Add(W.Button b) => toolbar.Children.Add(b);
        Add(ProjectPanels.Action("추가","WorkspaceAction",(_,_)=>Edit(null)));
        change = ProjectPanels.Action("수정","WorkspaceAction",(_,_)=>Edit(Selected)); Add(change);
        remove = ProjectPanels.Action("삭제","WorkspaceQuiet",async(_,_)=>await Delete()); Add(remove);
        Add(ProjectPanels.Action("새로 고침","WorkspaceQuiet",async(_,_)=>await Reload()));
        toolbar.Children.Add(summary);
        W.DockPanel.SetDock(notice,W.Dock.Bottom);panel.Children.Add(notice);
        W.DockPanel.SetDock(calendar,W.Dock.Left);calendar.VerticalAlignment=SW.VerticalAlignment.Top;panel.Children.Add(calendar);
        foreach(var (label,path,width) in new[]{("할 일","Content",3),("공개 범위","IsPublic",1),("작성자","Author",1)})
            list.Columns.Add(new W.DataGridTextColumn{Header=label,Binding=new Binding(path){Converter=path=="IsPublic"?new VisibilityLabel():null},
                Width=new W.DataGridLength(width,W.DataGridLengthUnitType.Star)});
        panel.Children.Add(list);
        calendar.SelectedDatesChanged+=(_,_)=>Display();
        list.SelectionChanged+=(_,_)=>Buttons();
        list.MouseDoubleClick+=(_,_)=>{if(Selected?.CanEdit==true)Edit(Selected);};
        Loaded+=async(_,_)=>await Reload();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};Closed+=(_,_)=>lifetime.Cancel();
        Buttons();
    }
    sealed class VisibilityLabel:IValueConverter
    {
        public object Convert(object value,Type t,object parameter,CultureInfo culture)=>Equals(value,true)?"전체 공개":"나만 보기";
        public object ConvertBack(object value,Type t,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }
    sealed class HasTasks(HashSet<DateOnly> dates):IValueConverter
    {
        public object Convert(object value,Type t,object parameter,CultureInfo culture)=>value is DateTime d && dates.Contains(DateOnly.FromDateTime(d));
        public object ConvertBack(object value,Type t,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }
    void Buttons()
    {
        change.IsEnabled = remove.IsEnabled = Selected?.CanEdit==true;
        if(Selected!=null)notice.Text=Selected.CanEdit?"":"다른 팀원의 공개 할 일은 읽기만 할 수 있습니다.";
    }
    void Display()
    {
        if(calendar.SelectedDate is not {} day)return;
        var rows=tasks.Where(t=>t.Date==DateOnly.FromDateTime(day)).ToArray();
        list.ItemsSource=rows;summary.Text=$"{day:M월 d일} · {rows.Length}건";notice.Text="";Buttons();
    }
    async Task Reload()
    {
        if(busy)return;
        busy=true;panel.IsEnabled=false;
        try{
            tasks=await service.ReadTasksAsync(lifetime.Token);
            var style=new SW.Style(typeof(CalendarDayButton), calendar.TryFindResource(typeof(CalendarDayButton)) as SW.Style);
            var marker=new SW.DataTrigger{Binding=new Binding{Converter=new HasTasks(tasks.Select(t=>t.Date).ToHashSet())},Value=true};
            marker.Setters.Add(new SW.Setter(W.Control.FontWeightProperty,SW.FontWeights.Bold));
            marker.Setters.Add(new SW.Setter(W.Control.ToolTipProperty,"등록된 할 일 있음"));style.Triggers.Add(marker);
            calendar.CalendarDayButtonStyle=style;Display();
        }catch(Exception e){notice.Text=Failure(e);}
        finally{busy=false;panel.IsEnabled=true;}
    }
    internal static string Failure(Exception e){
        DiagnosticLog.Caught("tasks",e);
        return e.Message switch{
            "WORK_CONFLICT"=>"다른 변경이 있습니다. 목록을 새로 고친 뒤 최신 내용과 초안을 비교하세요.",
            "WORK_FORBIDDEN" or "PROJECT_FILE_ACCESS_DENIED" or "FIREBASE_MEMBER_DISABLED"=>"이 할 일을 변경할 권한이 없습니다.",
            "WORK_INPUT_INVALID"=>"할 일은 1자에서 20,000자까지 입력하세요.",
            _=>"요청을 마치지 못했습니다. 연결을 확인한 뒤 다시 시도하세요."};
    }
    async void Edit(TeamTask? item){
        if(busy || item is { CanEdit:false } || calendar.SelectedDate is not {} day)return;
        var initial=new TaskEdit(item?.Id??Guid.NewGuid().ToString("N"),DateOnly.FromDateTime(day),item?.Content??"",item?.IsPublic??false,item?.Version??"");
        var editor=new TaskEntryWindow(service,initial){Owner=this};
        if(editor.ShowDialog()==true){Saved?.Invoke();await Reload();}
    }
    async Task Delete(){
        if(busy || Selected is not {CanEdit:true} item || SW.MessageBox.Show(this,"선택한 할 일을 삭제할까요?","할일관리",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        busy=true;panel.IsEnabled=false;
        try{await service.SaveTaskAsync(new(item.Id,item.Date,item.Content,item.IsPublic,item.Version,true),lifetime.Token);}
        catch(Exception e){notice.Text=Failure(e);return;}
        finally{busy=false;panel.IsEnabled=true;}
        Saved?.Invoke();await Reload();
    }
}

public sealed class TaskEntryWindow : SW.Window
{
    public TaskEntryWindow(ITeamTasks service,TaskEdit initial)
    {
        Title=initial.Version==""?"할 일 추가":"할 일 수정"; Width=485;SizeToContent=SW.SizeToContent.Height;
        WindowStartupLocation=SW.WindowStartupLocation.CenterOwner;ProjectPanels.Theme(this);
        var panel=new W.StackPanel{Margin=new(18)};Content=panel;
        var status=ProjectPanels.Text("");
        string key=initial.Version==""?"new-"+initial.Date.ToString("yyyyMMdd"):Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(initial.Id)));
        string path=Path.Combine(service.DraftDirectory,"task-"+key+".json");
        var edit=initial;
        if(File.Exists(path)){
            var draft=JsonSerializer.Deserialize<TaskEdit>(File.ReadAllBytes(path));
            if(draft!=null && draft.Version==initial.Version){edit=draft;status.Text="이전에 보관한 입력을 불러왔습니다.";}
            else if(draft!=null && SW.MessageBox.Show("최신 내용\n"+initial.Content+"\n\n보관한 입력\n"+draft.Content+"\n\n보관한 입력으로 편집할까요?","변경 내용 비교",SW.MessageBoxButton.YesNo)==SW.MessageBoxResult.Yes)
                edit=draft with{Version=initial.Version};
        }
        panel.Children.Add(ProjectPanels.Text(edit.Date.ToString("yyyy년 M월 d일")));
        var text=new W.TextBox{Text=edit.Content,AcceptsReturn=true,TextWrapping=SW.TextWrapping.Wrap,Height=125,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto};
        panel.Children.Add(text);
        var shared=new W.CheckBox{Content="전체 공개",IsChecked=edit.IsPublic,Margin=new(0,8,0,8)};
        panel.Children.Add(shared);panel.Children.Add(status);
        TaskEdit Input()=>edit with{Content=text.Text.Trim(),IsPublic=shared.IsChecked==true};
        bool saving=false,saved=false;
        panel.Children.Add(ProjectPanels.Action("저장","WorkspaceAction",async(_,_)=>{
            var change=Input();
            if(string.IsNullOrWhiteSpace(change.Content)){status.Text="할 일 내용을 입력하세요.";return;}
            saving=true;panel.IsEnabled=false;
            try{ManagementDialog.Persist(path,change);await service.SaveTaskAsync(change,CancellationToken.None);
                File.Delete(path);saved=true;}
            catch(Exception e){status.Text=TeamTaskWindow.Failure(e);}
            finally{saving=false;panel.IsEnabled=true;}
            if(saved)DialogResult=true;
        }));
        Closing+=(_,e)=>{
            if(saving){e.Cancel=true;return;}
            if(!saved && Input()!=initial){
                var choice=SW.MessageBox.Show(this,"현재 입력을 초안으로 보관할까요?","할 일",SW.MessageBoxButton.YesNoCancel);
                if(choice==SW.MessageBoxResult.Cancel)e.Cancel=true;
                else if(choice==SW.MessageBoxResult.Yes)ManagementDialog.Persist(path,Input());else File.Delete(path);
            }
        };
    }
}
