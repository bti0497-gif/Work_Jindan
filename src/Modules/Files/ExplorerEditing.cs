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
        var ct=lifetime.Token;
        var api=workspace.Editing;var head=await api.InspectAsync(file.Id,ct);
        var rows=new W.ListView{ItemsSource=await api.VersionsAsync(file.Id,ct)};var view=new W.GridView();
        foreach(var (title,key,format,width) in new[]{("버전","Revision","{0}",90),("수정한 날짜","Modified","{0:yyyy-MM-dd HH:mm}",165),("수정한 사람","ModifiedBy","{0}",125),("크기","Size","{0:N0} B",95)})
            view.Columns.Add(new W.GridViewColumn{Header=title,Width=width,DisplayMemberBinding=new SW.Data.Binding(key){StringFormat=format}});
        rows.View=view;var panel=new W.DockPanel{Margin=new(12),Background=SW.Media.Brushes.White};Theme(panel);var actions=new W.WrapPanel();var status=Text("");
        var dialog=new SW.Window{Owner=Owner,Title="버전 기록 · "+file.Name,Width=610,Height=380,Content=panel,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        W.DockPanel.SetDock(status,W.Dock.Bottom);panel.Children.Add(status);W.DockPanel.SetDock(actions,W.Dock.Bottom);panel.Children.Add(actions);panel.Children.Add(rows);
        void Command(string label,Func<DriveVersion,Task> run){
            actions.Children.Add(Action(label,"WorkspaceAction",async(_,_)=>{
                if(rows.SelectedItem is not DriveVersion version)return;
                actions.IsEnabled=false;
                try {await run(version);}
                catch(Exception error){DiagnosticLog.Caught("files",error);status.Text=Message(error);}
                finally{actions.IsEnabled=true;}
            }));
        }
        async Task SaveCopy(DriveVersion version,bool open){
            bool currentHead=!version.Kept && (await api.InspectAsync(file.Id,ct)).Revision==version.Revision;
            if(!version.Kept && !currentHead){status.Text="이전 버전을 내려받으려면 먼저 계속 보관하세요.";return;}
            string path;
            if(open){
                var dir=Directory.CreateDirectory(Path.Combine(workspace.WorkCacheDirectory!,"revisions",Guid.NewGuid().ToString("N")));
                path=Path.Combine(dir.FullName,DownloadName(file));
            }else{
                var picker=new Microsoft.Win32.SaveFileDialog{FileName=DownloadName(file)};
                if(picker.ShowDialog(dialog)!=true)return;path=picker.FileName;
            }
            var tmp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".part");
            try{
                await using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    if(currentHead){
                        await workspace.DownloadSourceAsync(file.Id,output,long.MaxValue,ct);
                        if((await api.InspectAsync(file.Id,ct)).Revision!=version.Revision)throw new InvalidOperationException("DRIVE_CONFLICT");
                    }else await api.ReadRevisionAsync(file.Id,version.Revision,output,ct);
                }
                await File.WriteAllTextAsync(tmp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",ct);
                File.Move(tmp,path,true);
            }finally{File.Delete(tmp);}
            if(open){File.SetAttributes(path,File.GetAttributes(path)|FileAttributes.ReadOnly);LaunchLocal(path);}
        }
        Command("이 버전 열기",v=>SaveCopy(v,true));Command("내려받기",v=>SaveCopy(v,false));
        Command("계속 보관",async v=>{
            if(v.Kept || SW.MessageBox.Show(dialog,"이 버전을 계속 보관할까요? Google Drive에서는 보관 해제를 지원하지 않습니다.","버전 보관",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
            await api.KeepRevisionAsync(file.Id,v.Revision,ct);
            var updated=await api.VersionsAsync(file.Id,ct);rows.ItemsSource=updated;rows.SelectedItem=updated.FirstOrDefault(r=>r.Revision==v.Revision);
        });
        Command("이 버전으로 되돌리기",async v=>{
            if(EditStatus(file)!="" || (await api.InspectAsync(file.Id,ct)).OtherEditor("",DateTimeOffset.UtcNow)){status.Text="편집을 마친 뒤 되돌릴 수 있습니다.";return;}
            if(v.Revision==head.Revision){status.Text="이미 현재 버전입니다.";return;}
            if(!v.Kept){status.Text="먼저 이 버전을 계속 보관하세요.";return;}
            if(SW.MessageBox.Show(dialog,"선택한 내용을 새 버전으로 올릴까요? 기존 버전 기록은 보존됩니다.","버전 되돌리기",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
            await api.RestoreRevisionAsync(file.Id,v.Revision,head.Revision,ct);dialog.Close();await Refresh();
        });
        var published=working?.PublishedRevisions(file.Id)??[];
        rows.SelectionChanged+=(_,_)=>{if(rows.SelectedItem is DriveVersion v)status.Text=(v.Kept?"계속 보관 중":"자동 정리 대상")+(published.Contains(v.Revision)?" · 이 PC에서 반영한 버전":"");};
        rows.SelectedIndex=0;dialog.ShowDialog();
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
