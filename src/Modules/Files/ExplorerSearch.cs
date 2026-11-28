using Jindan.Contracts;
using Jindan.Contracts.Drive;
using static Jindan.Fluent.Shared.ProjectPanels;
using W=System.Windows.Controls;
using SW=System.Windows;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    async Task ShowProjectSearch(){
        if(!workspace.DriveConnected)return;
        var panel=new W.DockPanel{Margin=new(14),Background=SW.Media.Brushes.White};Theme(panel);
        var filters=new W.WrapPanel();W.DockPanel.SetDock(filters,W.Dock.Top);panel.Children.Add(filters);
        var term=new W.TextBox{Text=search.Text,MinWidth=140};var type=new W.ComboBox{ItemsSource=new[]{"전체","PDF","한글","엑셀","이미지","CAD","폴더"},SelectedIndex=0};
        var from=new W.DatePicker{Width=125};var through=new W.DatePicker{Width=125};var editor=new W.TextBox{MinWidth=95};
        foreach(var (label,control) in new (string,SW.FrameworkElement)[]{("파일 이름",term),("종류",type),("수정 시작",from),("수정 종료",through),("수정한 사람",editor)}){
            var box=new W.StackPanel{Margin=new(2,0,6,8)};box.Children.Add(Text(label));box.Children.Add(control);filters.Children.Add(box);
        }
        var foot=new W.StackPanel{Orientation=W.Orientation.Horizontal};W.DockPanel.SetDock(foot,W.Dock.Bottom);panel.Children.Add(foot);
        var dialog=new SW.Window{Owner=Owner,Title="프로젝트 전체 검색",Content=panel,Width=785,Height=440,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        var view=new W.GridView();foreach(var (name,field,width) in new[]{("이름","File.Name",225),("위치","Location",275),("수정한 사람","File.ModifiedBy",130)})
            view.Columns.Add(new W.GridViewColumn{Header=name,Width=width,DisplayMemberBinding=new SW.Data.Binding(field)});
        var results=new W.ListView{View=view};panel.Children.Add(results);
        ProjectSearchHit? selected=null;bool open=false;
        void Accept(bool launch){if(results.SelectedItem is ProjectSearchHit hit){selected=hit;open=launch;dialog.Close();}}
        foot.Children.Add(Action("위치 열기","WorkspaceAction",(_,_)=>Accept(false)));foot.Children.Add(Action("열기","WorkspaceAction",(_,_)=>Accept(true)));
        var status=Text("");foot.Children.Add(status);results.MouseDoubleClick+=(_,_)=>Accept(true);
        CancellationTokenSource? pending=null;
        async void Schedule(object? sender,EventArgs args){
            pending?.Cancel();
            using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);pending=request;
            results.ItemsSource=null;status.Text="검색 중…";
            try{
                await Task.Delay(320,request.Token);
                var hits=await ProjectFileSearch.Find(workspace,new(term.Text,(string)type.SelectedItem,from.SelectedDate,through.SelectedDate,editor.Text),request.Token);
                request.Token.ThrowIfCancellationRequested();results.ItemsSource=hits;status.Text=$"{hits.Count}개 항목";
            }catch(OperationCanceledException) when(request.IsCancellationRequested){}
            catch(Exception e){DiagnosticLog.Caught("files",e);if(!request.IsCancellationRequested)status.Text=Message(e);}
            finally{if(pending==request)pending=null;}
        }
        term.TextChanged+=Schedule;type.SelectionChanged+=Schedule;editor.TextChanged+=Schedule;from.SelectedDateChanged+=Schedule;through.SelectedDateChanged+=Schedule;
        dialog.Loaded+=Schedule;dialog.Closed+=(_,_)=>pending?.Cancel();dialog.ShowDialog();
        if(selected==null)return;
        var node=root;
        foreach(var id in selected.ParentIds){
            SyncTree(node,await workspace.FilesAsync(node.Tag as string,lifetime.Token));
            node=node.Items.OfType<W.TreeViewItem>().Single(child=>Equals(child.Tag,id));
        }
        search.Clear();Select(node);await LoadFolder(node);list.SelectedItem=list.Items.OfType<DriveEntry>().FirstOrDefault(item=>item.Id==selected.File.Id);
        if(list.SelectedItem!=null){list.ScrollIntoView(list.SelectedItem);if(open)await OpenSelected();}
    }
}
