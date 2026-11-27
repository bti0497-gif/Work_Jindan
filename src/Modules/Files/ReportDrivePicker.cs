using Jindan.Contracts;
using Jindan.Contracts.Drive;
using SW=System.Windows;
using W=System.Windows.Controls;

namespace Jindan.Modules.Files;

public static class ReportDrivePicker
{
    public static bool Accepts(DriveEntry e)=>!e.IsFolder && (Path.GetExtension(e.Name).ToLowerInvariant() is ".pdf" or ".hwpx");
    public static IReadOnlyList<DriveEntry> Pick(SW.Window owner,IProjectWorkspace space,CancellationToken ct){
        var panel=new W.DockPanel{Margin=new(12)};
        var dialog=new SW.Window{Owner=owner,Title="드라이브에서 가져오기",Width=540,Height=430,Content=panel,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var path=new Stack<DriveEntry>();var status=new W.TextBlock();
        var bar=new W.StackPanel{Orientation=W.Orientation.Horizontal};
        var up=new W.Button{Content="위로"};var apply=new W.Button{Content="선택한 원본 가져오기",IsEnabled=false};
        apply.ToolTip="한 번에 512MB까지 가져옵니다. 스튜디오 분석은 파일당 160MB까지 지원합니다.";
        var list=new W.ListBox{SelectionMode=W.SelectionMode.Extended,DisplayMemberPath="Name"};
        W.DockPanel.SetDock(bar,W.Dock.Top);bar.Children.Add(up);bar.Children.Add(apply);panel.Children.Add(bar);
        W.DockPanel.SetDock(status,W.Dock.Bottom);panel.Children.Add(status);panel.Children.Add(list);
        IReadOnlyList<DriveEntry> result=[];
        async Task Load(){
            list.IsEnabled=up.IsEnabled=apply.IsEnabled=false;
            try{var rows=await space.FilesAsync(path.TryPeek(out var parent)?parent.Id:null,stop.Token);
                list.ItemsSource=rows.Where(e=>e.IsFolder || Accepts(e)).OrderByDescending(e=>e.IsFolder).ThenBy(e=>e.Name).ToArray();
                status.Text=(path.Count==0?"프로젝트":string.Join(" › ",path.Reverse().Select(e=>e.Name)))+"  ·  가져오기 합계 512MB / 분석 파일당 160MB";}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            catch(Exception ex){DiagnosticLog.Caught("files",ex);list.ItemsSource=null;status.Text="프로젝트 폴더를 열지 못했습니다.";}
            finally{list.IsEnabled=true;up.IsEnabled=path.Count>0;}
        }
        up.Click+=async(_,_)=>{if(path.TryPop(out _))await Load();};
        list.MouseDoubleClick+=async(_,_)=>{if(list.SelectedItem is DriveEntry {IsFolder:true} folder){path.Push(folder);await Load();}};
        list.SelectionChanged+=(_,_)=>apply.IsEnabled=list.SelectedItems.Count>0 && list.SelectedItems.Cast<DriveEntry>().All(Accepts);
        apply.Click+=(_,_)=>{var chosen=list.SelectedItems.Cast<DriveEntry>().ToArray();
            if(chosen.Sum(e=>e.Size)>512L*1024*1024){status.Text="한 번에 512MB까지 가져올 수 있습니다.";return;}
            result=chosen;dialog.DialogResult=true;};
        dialog.Loaded+=async(_,_)=>await Load();dialog.Closed+=(_,_)=>stop.Cancel();
        using var registration=ct.Register(()=>dialog.Dispatcher.BeginInvoke(new Action(()=>{if(dialog.IsVisible)dialog.Close();})));
        dialog.ShowDialog();return result;
    }
}
