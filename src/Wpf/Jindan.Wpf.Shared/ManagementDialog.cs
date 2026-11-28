using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Jindan.Contracts;

namespace Jindan.Fluent.Shared;

public abstract class ManagementDialog : Window
{
    protected readonly IWorkManagement Service;
    protected readonly DockPanel Body=new(){Margin=new Thickness(16)};
    protected readonly WrapPanel Bar=new();
    protected readonly TextBlock Status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,8,2,2)};
    protected readonly DataGrid Grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionUnit=DataGridSelectionUnit.FullRow};
    protected ManagementList Snapshot=new([],[]);
    readonly CancellationTokenSource lifetime=new();
    readonly WorkKind kind;
    bool busy;
    protected CancellationToken Token=>lifetime.Token;
    public event Action? Saved;

    protected ManagementDialog(IWorkManagement service,WorkKind kind,string title){
        Service=service;this.kind=kind;Title=title;Width=900;Height=540;MinWidth=660;MinHeight=370;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ProjectPanels.Theme(this);Content=Body;
        DockPanel.SetDock(Bar,Dock.Top);Body.Children.Add(Bar);DockPanel.SetDock(Status,Dock.Bottom);Body.Children.Add(Status);
        Loaded+=async(_,_)=>await Run(Reload);Closing+=(_,e)=>{if(busy)e.Cancel=true;};Closed+=(_,_)=>lifetime.Cancel();
    }
    protected Button Command(string label,Func<Task> run){
        var button=ProjectPanels.Action(label,"WorkspaceAction",async(_,_)=>await Run(run));
        Bar.Children.Add(button);return button;
    }
    protected async Task Run(Func<Task> job){
        if(busy)return;busy=true;Bar.IsEnabled=false;
        try{await job();}
        catch(Exception e){DiagnosticLog.Caught(kind==WorkKind.Project?"projects":"processes",e);Status.Text=ErrorText(e);}
        finally{busy=false;Bar.IsEnabled=true;}
    }
    protected static string ErrorText(Exception ex)=>ex.Message switch{
        "WORK_PROJECT_SCOPE"=>"공정의 소속 프로젝트가 일치하지 않습니다. 목록을 새로 고쳐 주세요.",
        "WORK_PENDING"=>"먼저 미반영 작업에서 기존 요청을 재시도하거나 대기 요청을 해제하세요.",
        "WORK_CONFLICT"=>"다른 사용자가 변경했습니다. 새로 고침 후 최신 내용과 초안을 비교하세요.",
        "WORK_DATE_INVALID"=>"시작일과 종료일을 확인하세요.",
        "WORK_INPUT_INVALID"=>"이름과 입력 길이를 확인하세요.",
        "WORK_BATCH_LIMIT"=>"한 번에 500개까지 선택하세요.",
        "WORK_FORBIDDEN" or "FIREBASE_MEMBER_DISABLED"=>"이 작업을 수행할 권한이 없습니다.",
        "PROJECT_NOT_AVAILABLE"=>"삭제되었거나 열 수 없는 프로젝트입니다.",
        _=>"서버 요청을 마치지 못했습니다. 연결을 확인하고 다시 시도하세요."};
    protected async Task Reload(){
        try{Snapshot=await Service.ReadAsync(Token);Status.Text=Snapshot.FromCache?"오프라인 · 마지막으로 불러온 목록":"";
            Present();if(File.Exists(Pending))Status.Text+="  미반영 작업이 있습니다. 재시도로 확인하세요.";
        }catch(Exception e){DiagnosticLog.Caught(kind==WorkKind.Project?"projects":"processes",e);Status.Text=ErrorText(e);}
    }
    protected abstract void Present();
    protected void Column(string title,string property,double width)=>Grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),SortMemberPath=property,Width=new DataGridLength(width)});
    protected void StandardActions(){
        Command("새로 고침",Reload);Command("미반영 작업",Retry);
    }
    string Pending=>Path.Combine(Service.DraftDirectory,kind+"-pending.json");
    public static void Persist<T>(string path,T value){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);string tmp=path+"."+Guid.NewGuid().ToString("N");
        try{using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(output,value);output.Flush(true);}File.Move(tmp,path,true);}
        finally{File.Delete(tmp);}
    }
    async Task Retry(){
        if(!File.Exists(Pending)){Status.Text="미반영 작업이 없습니다.";return;}
        var changes=JsonSerializer.Deserialize<WorkChange[]>(File.ReadAllBytes(Pending))??throw new InvalidDataException();
        var decision=MessageBox.Show(this,$"미반영 작업 {changes.Length}건을 다시 저장할까요?\n아니요를 선택하면 대기 요청을 해제합니다. 입력 초안은 유지됩니다.",
            "미반영 작업",MessageBoxButton.YesNoCancel);
        if(decision==MessageBoxResult.Yes){
            await Apply(changes);
            foreach(var change in changes.Where(c=>c.Action is WorkAction.Create or WorkAction.Edit)){
                var path=WorkEntryDialog.DraftPath(Service,change);
                if(File.Exists(path) && JsonSerializer.Deserialize<WorkChange>(File.ReadAllBytes(path))==change)File.Delete(path);
            }
        }
        if(decision==MessageBoxResult.No){File.Delete(Pending);await Reload();}
    }
    protected async Task Apply(WorkChange[] changes){
        if(changes.Length==0)return;
        if(File.Exists(Pending)){
            var previous=JsonSerializer.Deserialize<WorkChange[]>(File.ReadAllBytes(Pending));
            if(previous==null||!previous.SequenceEqual(changes))throw new InvalidOperationException("WORK_PENDING");
        }
        Persist(Pending,changes);
        try{await Service.SaveAsync(changes,Token);}
        catch(Exception ex) when(ex.Message is "WORK_CONFLICT" or "WORK_FORBIDDEN" or "WORK_DATE_INVALID" or "WORK_INPUT_INVALID"){
            File.Delete(Pending);throw;
        }
        File.Delete(Pending);Saved?.Invoke();await Reload();
    }
    protected async Task Form(ManagedWork? row,string parent,WorkAction action){
        var change=new WorkChange(kind,action,row?.Id??Guid.NewGuid().ToString("N"),parent,row?.Version??"",row?.Title??"",
            row?.Start??DateTime.Today.ToString("yyyy-MM-dd"),row?.End??DateTime.Today.ToString("yyyy-MM-dd"),row?.Content??"");
        var form=new WorkEntryDialog(Service,change,async edit=>await Apply([edit]),ErrorText){Owner=this};
        form.ShowDialog();await Task.CompletedTask;
    }
    protected static WorkChange Change(WorkKind kind,WorkAction action,ManagedWork row)=>new(kind,action,row.Id,row.Parent,row.Version);
}
