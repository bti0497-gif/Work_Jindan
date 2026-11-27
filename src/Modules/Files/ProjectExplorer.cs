using W = System.Windows.Controls;
using SW = System.Windows;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed class ProjectExplorer : W.Grid
{
    readonly IProjectWorkspace workspace;
    readonly W.TreeView tree=new();
    readonly W.ListView list=new();
    readonly W.StackPanel details=new();
    readonly W.TextBlock notice=Text("");
    readonly W.ProgressBar progress=new(){IsIndeterminate=true,Height=3,Visibility=SW.Visibility.Collapsed};
    readonly CancellationTokenSource lifetime=new();
    CancellationTokenSource? listing,selection;
    readonly W.TreeViewItem root;
    public ProjectExplorer(IProjectWorkspace workspace)
    {
        this.workspace=workspace;
        ProjectPanels.Theme(this);
        Background=System.Windows.Media.Brushes.White;
        Margin=new SW.Thickness(20);
        RowDefinitions.Add(new(){Height=SW.GridLength.Auto});RowDefinitions.Add(new());RowDefinitions.Add(new(){Height=SW.GridLength.Auto});
        foreach(var width in new[]{new SW.GridLength(220),new SW.GridLength(1,SW.GridUnitType.Star),new SW.GridLength(300)})
            ColumnDefinitions.Add(new(){Width=width});
        var header=new W.DockPanel();
        var connect=Action("드라이브 연결","WorkspacePrimary",async(s,e)=>{
            var button=(W.Button)s;button.IsEnabled=false;
            try { if(await ConnectAsync(workspace,SW.Window.GetWindow(this),lifetime.Token)){button.Visibility=SW.Visibility.Collapsed;await LoadFolder(root!);} }
            catch(OperationCanceledException cancelled) when(lifetime.IsCancellationRequested) { DiagnosticLog.Caught("files",cancelled); }
            catch(Exception error){DiagnosticLog.Caught("files",error);notice.Text="드라이브 연결과 프로젝트 폴더 접근 권한을 확인해 주세요.";}
            finally{button.IsEnabled=true;}
        });
        W.DockPanel.SetDock(connect,W.Dock.Right);header.Children.Add(connect);header.Children.Add(Text("프로젝트 파일",23));
        Children.Add(header);SetColumnSpan(header,3);
        root=new(){Header=workspace.Project.Fields.GetValueOrDefault("title","프로젝트"),IsExpanded=true};
        tree.Items.Add(root);tree.SelectedItemChanged+=async(_,e)=>{if(e.NewValue is W.TreeViewItem folder && workspace.DriveConnected) await LoadFolder(folder);};
        var columns=new W.GridView();list.View=columns;
        columns.Columns.Add(new(){Header="이름",DisplayMemberBinding=new System.Windows.Data.Binding("Name"),Width=270});
        columns.Columns.Add(new(){Header="수정일",DisplayMemberBinding=new System.Windows.Data.Binding("ModifiedTime"){StringFormat="yyyy-MM-dd"},Width=110});
        list.SelectionChanged+=async(_,_)=>await ShowDetails();
        list.MouseDoubleClick+=(_,_)=>{if(list.SelectedItem is DriveEntry {IsFolder:true} folder && (tree.SelectedItem as W.TreeViewItem??root) is {} parent)
            foreach(var child in parent.Items.OfType<W.TreeViewItem>())if(child.Tag as string==folder.Id){child.IsSelected=true;child.BringIntoView();break;} };
        details.Margin=new SW.Thickness(16,0,0,0);
        AddAt(tree,0);AddAt(list,1);AddAt(new W.ScrollViewer {Content=details,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto},2);
        var footer=new W.StackPanel();footer.Children.Add(progress);footer.Children.Add(notice);SetRow(footer,2);SetColumnSpan(footer,3);Children.Add(footer);
        Loaded+=(_,_)=>{
            connect.Visibility=workspace.HasDriveRoot&&!workspace.DriveConnected?SW.Visibility.Visible:SW.Visibility.Collapsed;
            notice.Text=workspace.DriveConnected?"":workspace.HasDriveRoot?"드라이브 읽기 연결이 필요합니다.":"프로젝트에 드라이브 폴더가 지정되지 않았습니다.";
            root.IsSelected=true;
        };
        Unloaded+=(_,_)=>lifetime.Cancel();
    }
    void AddAt(SW.UIElement element,int column){SetRow(element,1);SetColumn(element,column);Children.Add(element);}
    async Task LoadFolder(W.TreeViewItem folder)
    {
        listing?.Cancel();using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);listing=op;
        list.ItemsSource=null;details.Children.Clear();progress.Visibility=SW.Visibility.Visible;notice.Text="폴더를 읽는 중…";
        DiagnosticLog.Write("files","drive.list","start");
        try
        {
            var rows=await workspace.FilesAsync(folder.Tag as string,op.Token);op.Token.ThrowIfCancellationRequested();
            folder.Items.Clear();
            foreach(var child in rows.Where(r=>r.IsFolder)) folder.Items.Add(new W.TreeViewItem{Header=child.Name,Tag=child.Id});
            folder.IsExpanded=true;list.ItemsSource=rows;notice.Text=$"{folder.Header}   ·   {rows.Count}개";
            DiagnosticLog.Write("files","drive.list","success");
        }
        catch(OperationCanceledException cancelled) when(op.IsCancellationRequested) { DiagnosticLog.Caught("files",cancelled); }
        catch(Exception error){DiagnosticLog.Caught("files",error);notice.Text="폴더를 읽지 못했습니다. 드라이브 연결을 확인해 주세요.";}
        finally {if(listing==op){listing=null;progress.Visibility=SW.Visibility.Collapsed;}}
    }
    async Task ShowDetails()
    {
        selection?.Cancel();details.Children.Clear();
        if(list.SelectedItem is not DriveEntry file)return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);selection=op;
        details.Children.Add(Text(file.Name,19));
        details.Children.Add(Text(file.IsFolder?"폴더":file.MimeType));
        if(!file.IsFolder)details.Children.Add(Text($"크기   {file.Size:N0} 바이트"));
        details.Children.Add(Text($"수정일   {file.ModifiedTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"정보 없음"}"));
        details.Children.Add(Text($"수정한 사람   {file.ModifiedBy??"정보 없음"}"));
        if(!file.IsFolder && !file.MimeType.StartsWith("application/vnd.google-apps.",StringComparison.Ordinal))
            details.Children.Add(Action("내 PC에 저장…","WorkspaceAction",async(_,_)=>await Download(file)));
        try
        {
            if(CanPreview(file))
            {
                var image=await ImageAsync(workspace,file,520,op.Token);op.Token.ThrowIfCancellationRequested();
                details.Children.Add(new W.Image{Source=image,MaxHeight=300});
            }
        }
        catch(OperationCanceledException cancelled) when(op.IsCancellationRequested) { DiagnosticLog.Caught("files",cancelled); }
        catch(Exception error){DiagnosticLog.Caught("files",error);details.Children.Add(Text("미리보기를 열 수 없습니다."));}
        finally {if(selection==op)selection=null;}
    }
    async Task Download(DriveEntry file)
    {
        var pick=new Microsoft.Win32.SaveFileDialog {FileName=Path.GetFileName(file.Name),OverwritePrompt=true};
        if(pick.ShowDialog(SW.Window.GetWindow(this))!=true)return;
        var temp=Path.Combine(Path.GetDirectoryName(pick.FileName)!,Guid.NewGuid().ToString("N")+".tmp");
        DiagnosticLog.Write("files","drive.download","start");
        try
        {
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await workspace.DownloadAsync(file.Id,stream,lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            File.Move(temp,pick.FileName,true);
            DiagnosticLog.Write("files","drive.download","success");
            var previous=notice.Text;
            notice.Text="파일을 저장했습니다.";
            await Task.Delay(TimeSpan.FromSeconds(3),lifetime.Token);
            if(notice.Text=="파일을 저장했습니다.")notice.Text=previous;
        }
        catch(OperationCanceledException cancelled) when(lifetime.IsCancellationRequested) { DiagnosticLog.Caught("files",cancelled); }
        catch(Exception error){DiagnosticLog.Caught("files",error);notice.Text="파일을 저장하지 못했습니다.";}
        finally{try{File.Delete(temp);}catch(IOException error){DiagnosticLog.Caught("files",error);}}
    }
}
