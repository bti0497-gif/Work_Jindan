using Jindan.Contracts.Drive;
using SW=System.Windows;
using W=System.Windows.Controls;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    DriveEntry[] clipboardItems=[];
    internal Action<string,string> WriteClipboard=(format,value)=>SW.Clipboard.SetData(format,value);
    internal Func<SW.IDataObject?> ReadClipboard=SW.Clipboard.GetDataObject;
    W.TreeViewItem? cutFolder;
    bool cut;
    string clipboardTicket="";
    const string ProjectSelection="Jindan.ProjectFiles.Selection";
    void Remember(bool move){
        var items=Selected();if(items.Length==0)return;
        var ticket=Guid.NewGuid().ToString("N");
        WriteClipboard(ProjectSelection,ticket);cutFolder=move?current:null;
        clipboardTicket=ticket;clipboardItems=items;cut=move;
        notice.Text=$"{items.Length}개 항목 {(cut?"잘라내기":"복사")}";
    }
    Task Paste()=>PasteData(ReadClipboard());
    async Task PasteData(SW.IDataObject? data){
        if(data==null)return;
        if(data.GetData(ProjectSelection) is string ticket && ticket==clipboardTicket){
            var group=clipboardItems.ToArray();var folder=Folder;
            if(cut){
                try{
                    foreach(var item in group){await workspace.Writes.MoveAsync(item.Id,folder,lifetime.Token);clipboardItems=clipboardItems.Where(e=>e.Id!=item.Id).ToArray();}
                }finally{if(cutFolder!=null && current!=cutFolder)SyncTree(cutFolder,await workspace.RefreshFilesAsync(cutFolder.Tag as string,lifetime.Token));await Refresh();}
            }else await CopyItems(group,folder);
        }else if(data.GetData(SW.DataFormats.FileDrop) is string[] files)await Upload(files,Folder);
    }
    async Task CopyItems(DriveEntry[] group,string? folder){
        try{foreach(var item in group)await workspace.Writes.CopyAsync(item.Id,folder,lifetime.Token);}
        finally{
            if(Folder==folder)await Refresh();
            else if(FindNode(root,folder) is {} node)SyncTree(node,await workspace.RefreshFilesAsync(folder,lifetime.Token));
        }
    }
    SW.FrameworkElement? dragTarget;
    void DragHint(SW.FrameworkElement? node,int count,bool copy){
        if(dragTarget!=null)System.Windows.Documents.AdornerLayer.GetAdornerLayer(dragTarget)?.RemoveIfPresent(dragTarget);
        dragTarget=node;
        if(node==null)return;
        System.Windows.Documents.AdornerLayer.GetAdornerLayer(node)?.Add(new FolderDropOutline(node){IsHitTestVisible=false});
        notice.Text=$"{count}개 항목 {(copy?"복사":"이동")}";
    }
}
internal sealed class FolderDropOutline(SW.UIElement element):System.Windows.Documents.Adorner(element){
    protected override void OnRender(SW.Media.DrawingContext dc)=>dc.DrawRoundedRectangle(null,new SW.Media.Pen(SW.Media.Brushes.DodgerBlue,2),new SW.Rect(AdornedElement.RenderSize),3,3);
}
internal static class DropAdorners{
    public static void RemoveIfPresent(this System.Windows.Documents.AdornerLayer layer,SW.UIElement element){
        foreach(var a in layer.GetAdorners(element)?.OfType<FolderDropOutline>()??[])layer.Remove(a);
    }
}
