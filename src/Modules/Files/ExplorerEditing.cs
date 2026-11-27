using Jindan.Contracts;
using Jindan.Contracts.Drive;
using SW=System.Windows;
using W=System.Windows.Controls;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    DriveWorkingCopies? working;
    readonly SW.Threading.DispatcherTimer editTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    bool scanning,recovered;
    W.Button? conflictButton;
    public bool HasEditingFiles=>working?.HasOpen==true;
    void SetupEditing(){
        if(workspace.WorkCacheDirectory==null)return;
        working=new(workspace,(id,state)=>{notice.Text=state;Tag=(Tag as int? ?? 0)+1;
            if(conflictButton?.Tag as string==id)conflictButton!.Visibility=state=="충돌"?SW.Visibility.Visible:SW.Visibility.Collapsed;},ChooseConflict,LaunchLocal);
        editTimer.Tick+=async(_,_)=>{
            if(scanning || lifetime.IsCancellationRequested || !workspace.DriveConnected)return;
            scanning=true;
            try{await Safe(async()=>{
                if(!recovered){await working.Recover(file=>SW.MessageBox.Show(Owner,$"이전에 저장한 ‘{file.Name}’ 수정본을 드라이브에 반영할까요?","파일 복구",SW.MessageBoxButton.YesNo)==SW.MessageBoxResult.Yes,lifetime.Token);recovered=true;await working.Clean(lifetime.Token);}
                await working.Flush(false,true,lifetime.Token);
            });}finally{scanning=false;}
        };
        editTimer.Start();
    }
    ConflictChoice ChooseConflict(DriveEntry entry,DriveFileState remote){
        ConflictChoice result=ConflictChoice.Later;
        var panel=new W.StackPanel{Margin=new(16)};
        var dialog=new SW.Window{Owner=Owner,Title="파일 버전 충돌",Content=panel,SizeToContent=SW.SizeToContent.WidthAndHeight,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        panel.Children.Add(Text($"‘{entry.Name}’의 드라이브 버전이 변경되었습니다."));
        foreach(var (title,choice) in new[]{("내 수정본을 별도 파일로 올리기",ConflictChoice.Separate),("드라이브 최신본으로 다시 열기",ConflictChoice.Latest),("내 수정본으로 덮어쓰기",ConflictChoice.Overwrite),("나중에 결정",ConflictChoice.Later)})
            panel.Children.Add(Action(title,"WorkspaceAction",(_,_)=>{result=choice;dialog.Close();}));
        dialog.ShowDialog();return result;
    }
    async Task EditFile(DriveEntry entry){
        if(entry.MimeType.StartsWith("application/vnd.google-apps.",StringComparison.Ordinal)){OpenWebItem(entry);return;}
        if(working==null){await OpenTemporary(entry);return;}
        var path=await working.Open(entry,DownloadName(entry),name=>SW.MessageBox.Show(Owner,$"{name}님이 편집 중입니다.","파일 관리"),lifetime.Token);
        LaunchLocal(path);await ShowDetails();
    }
    string EditStatus(DriveEntry entry)=>working?.Status(entry.Id)??"";
    public async Task<bool> FinishEditingAsync(){
        if(working==null || !working.HasOpen)return true;
        editTimer.Stop();
        try{
            notice.Text="열린 파일의 저장 내용을 확인하고 있습니다.";
            if(await working.Close(lifetime.Token))return true;
        }catch(Exception error){DiagnosticLog.Caught("files",error);}
        editTimer.Start();SW.MessageBox.Show(Owner,"미반영 수정본이 있습니다. 편집 프로그램에서 저장을 마치고 파일 상태를 확인하세요.","파일 관리");return false;
    }
    async Task ShowVersions(DriveEntry file){
        var versions=await workspace.Editing.VersionsAsync(file.Id,lifetime.Token);
        var rows=new W.ListView{ItemsSource=versions,Margin=new(10)};var view=new W.GridView();
        foreach(var (title,key,format,width) in new[]{("버전","Revision","{0}",110),("수정한 날짜","Modified","{0:yyyy-MM-dd HH:mm}",190),("크기","Size","{0:N0} B",110)})
            view.Columns.Add(new W.GridViewColumn{Header=title,Width=width,DisplayMemberBinding=new SW.Data.Binding(key){StringFormat=format}});
        rows.View=view;new SW.Window{Owner=Owner,Title="파일 버전 · "+file.Name,Width=490,Height=360,Content=rows,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner}.ShowDialog();
    }
    async Task ManageCache(){
        if(working==null)return;
        if(SW.MessageBox.Show(Owner,$"작업 캐시 {working.CacheBytes():N0} 바이트\n14일 이상 지난 반영 완료 파일을 정리할까요?","작업 캐시",SW.MessageBoxButton.YesNo)==SW.MessageBoxResult.Yes)
            await working.Clean(lifetime.Token);
    }
    internal sealed class StatusConverter:SW.Data.IMultiValueConverter{
        public object Convert(object[] values,Type t,object parameter,System.Globalization.CultureInfo c)=>
            values.Length>=2 && values[0] is DriveEntry file && values[1] is ProjectExplorer view?view.EditStatus(file):"";
        public object[] ConvertBack(object value,Type[] types,object p,System.Globalization.CultureInfo c)=>throw new NotSupportedException();
    }
}
