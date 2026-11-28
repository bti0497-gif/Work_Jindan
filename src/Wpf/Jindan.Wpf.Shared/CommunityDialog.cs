using System.Windows;
using System.Windows.Controls;
using Jindan.Contracts;

namespace Jindan.Fluent.Shared;

public class CommunityDialog : Window
{
    protected readonly DockPanel Body=new(){Margin=new(16)};
    protected readonly WrapPanel Actions=new();
    protected readonly TextBlock Notice=ProjectPanels.Text("");
    protected readonly CancellationTokenSource Lifetime=new();
    readonly string module;
    protected bool Busy {get;private set;}
    protected CommunityDialog(string title,string module,double width,double height){
        Title=title;this.module=module;Width=width;Height=height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ProjectPanels.Theme(this);Content=Body;
        DockPanel.SetDock(Actions,Dock.Top);Body.Children.Add(Actions);
        DockPanel.SetDock(Notice,Dock.Bottom);Body.Children.Add(Notice);
        Closing+=(_,e)=>{if(Busy)e.Cancel=true;};Closed+=(_,_)=>Lifetime.Cancel();
    }
    protected Button Button(string label,Func<Task> action){
        var b=ProjectPanels.Action(label,"WorkspaceAction",async(_,_)=>await Run(action));Actions.Children.Add(b);return b;
    }
    protected async Task<bool> Run(Func<Task> work){
        if(Busy)return false;Busy=true;Body.IsEnabled=false;
        try{Notice.Text="";await work();return true;}
        catch(Exception e){DiagnosticLog.Caught(module,e);Notice.Text=Message(e);return false;}
        finally{Busy=false;Body.IsEnabled=true;}
    }
    public static string Message(Exception e)=>e.Message switch{
        "WORK_CONFLICT"=>"다른 변경이 있습니다. 최신 내용을 확인한 뒤 보관한 입력과 비교하세요.",
        "WORK_FORBIDDEN" or "CLOUD_ACCESS_DENIED" or "PROJECT_FILE_ACCESS_DENIED"=>"작업 권한이 없습니다.",
        "WORK_INPUT_INVALID"=>"입력한 값과 길이를 확인하세요.",
        "BOARD_ROOT_MISSING"=>"공용 첨부 폴더 설정(board-drive-root.id)을 확인하세요.",
        "DRIVE_FOLDER_SCOPE" or "BOARD_SELECTION_REQUIRED"=>"해당 글과 공용 첨부 폴더에서 파일을 확인할 수 없습니다.",
        "CLOUD_REQUEST_REJECTED"=>"요청이 거부되었습니다. 입력한 아이디·비밀번호와 계정 상태를 확인하세요.",
        _=>"요청을 마치지 못했습니다. 연결과 설치 설정을 확인하고 다시 시도하세요."};
    protected static DataGrid Grid()=>new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single};
    protected static void Column(DataGrid grid,string label,string field,double width)=>grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(field),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
}
