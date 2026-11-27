using Jindan.Contracts.Drive;
using W=System.Windows.Controls;
using SW=System.Windows;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    async Task OpenTrash(){
        var entries=await workspace.Trash.ListAsync(lifetime.Token);
        var panel=new W.DockPanel{Margin=new(12)};
        var dialog=new SW.Window{Title="프로젝트 휴지통",Owner=Owner,Width=670,Height=420,Content=panel,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        var footer=new W.StackPanel{Orientation=W.Orientation.Horizontal};
        W.DockPanel.SetDock(footer,W.Dock.Bottom);panel.Children.Add(footer);
        var status=Text("");
        var files=new W.ListView{SelectionMode=W.SelectionMode.Extended,ItemsSource=entries};
        var view=new W.GridView();
        foreach(var (title,field,width) in new[]{("이름","Entry.Name",290),("삭제한 사람","DeletedBy",130),("삭제일","DeletedAt",175)}){
            var binding=new SW.Data.Binding(field);if(field=="DeletedAt")binding.StringFormat="yyyy-MM-dd HH:mm";
            view.Columns.Add(new W.GridViewColumn{Header=title,Width=width,DisplayMemberBinding=binding});
        }
        files.View=view;panel.Children.Add(files);
        W.Button? restore=null;
        restore=Action("선택 항목 복원","WorkspaceAction",async(_,_)=>{
            var selected=files.SelectedItems.OfType<ProjectTrashItem>().ToArray();
            restore!.IsEnabled=false;files.IsEnabled=false;
            try{
                int moved=0;foreach(var item in selected)if(await workspace.Trash.RestoreAsync(item.Entry.Id,lifetime.Token))moved++;
                status.Text=moved>0?$"원래 폴더가 없어 {moved}개를 프로젝트 루트에 복원했습니다.":$"{selected.Length}개를 복원했습니다.";
            }catch(Exception error){Jindan.Contracts.DiagnosticLog.Caught("files",error);status.Text=Message(error);}
            finally{await Safe(async()=>{files.ItemsSource=await workspace.Trash.ListAsync(lifetime.Token);});files.IsEnabled=true;restore.IsEnabled=files.SelectedItems.Count>0;}
        });
        restore.IsEnabled=false;files.SelectionChanged+=(_,_)=>restore.IsEnabled=files.IsEnabled && files.SelectedItems.Count>0;
        footer.Children.Add(restore);footer.Children.Add(status);dialog.ShowDialog();await Refresh();
    }
}
