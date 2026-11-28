using SW=System.Windows;
using W=System.Windows.Controls;
using I=System.Windows.Input;
using M=System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using Jindan.Contracts.Drive;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    Popup? rename;
    bool Editing=>rename?.IsOpen==true;
    SW.Point down;
    DriveEntry[] dragItems=[];
    bool blankDrag;
    SelectionBox? box;
    readonly string dragFormat="Jindan.ProjectFiles."+Guid.NewGuid().ToString("N");
    static T? Ancestor<T>(object? item) where T:SW.DependencyObject{
        for(var n=item as SW.DependencyObject;n!=null;n=n is M.Visual or System.Windows.Media.Media3D.Visual3D ? M.VisualTreeHelper.GetParent(n):SW.LogicalTreeHelper.GetParent(n))
            if(n is T match)return match;
        return null;
    }
    static W.ListViewItem? RowAt(object? source)=>Ancestor<W.ListViewItem>(source);
    void SetTiles(bool value){
        tiles=value;
        if(!value){list.ItemTemplate=null;list.ClearValue(W.ItemsControl.ItemsPanelProperty);list.View=columns;W.ScrollViewer.SetHorizontalScrollBarVisibility(list,W.ScrollBarVisibility.Auto);return;}
        list.View=null;
        const string ns=" xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
        list.ItemsPanel=(W.ItemsPanelTemplate)SW.Markup.XamlReader.Parse("<ItemsPanelTemplate"+ns+"><WrapPanel/></ItemsPanelTemplate>");
        list.ItemTemplate=ExplorerAppearance.FileTemplate(viewMode=="중간 아이콘"?38:viewMode=="목록"?18:66,true,viewMode!="목록");
        W.ScrollViewer.SetHorizontalScrollBarVisibility(list,W.ScrollBarVisibility.Disabled);
        ScheduleThumbnails();
    }
    bool thumbnailPass,thumbnailDirty;
    void ScheduleThumbnails(){
        if(!tiles || lifetime.IsCancellationRequested)return;
        thumbnailDirty=true;
        if(thumbnailPass)return;
        thumbnailPass=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new System.Action(async ()=>{
            try{
                do{
                    thumbnailDirty=false;
                    var bounds=new SW.Rect(list.RenderSize);
                    foreach(var file in list.Items.OfType<DriveEntry>().Where(CanPreview).ToArray()){
                        if(!tiles || lifetime.IsCancellationRequested || thumbnailDirty)break;
                        if(list.ItemContainerGenerator.ContainerFromItem(file) is not W.ListViewItem row ||
                           !bounds.IntersectsWith(new SW.Rect(row.TranslatePoint(new(),list),row.RenderSize)))continue;
                        var image=ChildImage(row);
                        if(image==null || image.Source!=null)continue;
                        await Safe(async()=>{var source=await ImageAsync(workspace,file,96,lifetime.Token);if(Equals(image.DataContext,file))image.Source=source;});
                    }
                }while(tiles && thumbnailDirty && !lifetime.IsCancellationRequested);
            }finally{thumbnailPass=false;}
        }));
    }
    static W.Image? ChildImage(SW.DependencyObject element){
        if(element is W.Image {Name:"Thumbnail"} i)return i;
        for(int n=0;n<M.VisualTreeHelper.GetChildrenCount(element);n++)
            if(ChildImage(M.VisualTreeHelper.GetChild(element,n)) is {} img)return img;
        return null;
    }
    void WireInput(){
        list.AddHandler(W.ScrollViewer.ScrollChangedEvent,new W.ScrollChangedEventHandler((_,_)=>ScheduleThumbnails()));
        list.ItemContainerGenerator.StatusChanged+=(_,_)=>ScheduleThumbnails();
        list.AddHandler(I.Keyboard.PreviewKeyDownEvent,new I.KeyEventHandler(async(_,e)=>{
            if(Editing)return;
            var key=e.Key==I.Key.System?e.SystemKey:e.Key;
            Func<Task>? shortcut=(I.Keyboard.Modifiers,key) switch{
                (I.ModifierKeys.Control,I.Key.C)=>()=>Done(()=>Remember(false)),(I.ModifierKeys.Control,I.Key.X)=>()=>Done(()=>Remember(true)),(I.ModifierKeys.Control,I.Key.V)=>Paste,
                (I.ModifierKeys.Control|I.ModifierKeys.Shift,I.Key.N)=>NewFolder,(I.ModifierKeys.Control,I.Key.F) or (I.ModifierKeys.None,I.Key.F3)=>()=>Done(()=>{search.Focus();search.SelectAll();}),
                (I.ModifierKeys.Alt,I.Key.Left)=>()=>Done(()=>History(-1)),(I.ModifierKeys.Alt,I.Key.Right)=>()=>Done(()=>History(1)),(I.ModifierKeys.Alt,I.Key.Up)=>()=>Done(Up),
                (I.ModifierKeys.Alt,I.Key.P)=>()=>Done(()=>SetPane("미리 보기 창")),(I.ModifierKeys.Alt|I.ModifierKeys.Shift,I.Key.P)=>()=>Done(()=>SetPane("세부 정보 창")),
                (I.ModifierKeys.None,I.Key.F5)=>Refresh,_=>null};
            if(shortcut!=null){e.Handled=true;await Safe(shortcut);return;}
            if(e.Key==I.Key.A && I.Keyboard.Modifiers==I.ModifierKeys.Control){list.SelectAll();e.Handled=true;return;}
            Func<Task>? act=e.Key switch{
                I.Key.Enter=>OpenSelected,I.Key.F2=>()=>Done(BeginRename),I.Key.Delete=>Trash,I.Key.Back=>()=>Done(Up),
                I.Key.Apps=>()=>Done(()=>Menu(null,true)),I.Key.F10 when I.Keyboard.Modifiers==I.ModifierKeys.Shift=>()=>Done(()=>Menu(null,true)),_=>null};
            if(act!=null){e.Handled=true;await Safe(act);}
        }));
        list.PreviewMouseRightButtonDown+=(_,e)=>{
            var row=RowAt(e.OriginalSource);
            if(row==null)list.UnselectAll();else if(!row.IsSelected){list.UnselectAll();row.IsSelected=true;}
            list.Focus();
        };
        list.ContextMenuOpening+=(_,e)=>{e.Handled=true;Menu(RowAt(e.OriginalSource),false);};
        list.ContextMenu=new W.ContextMenu();
        list.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(Ancestor<W.GridViewColumnHeader>(e.OriginalSource)!=null || Ancestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource)!=null){blankDrag=false;dragItems=[];return;}
            down=e.GetPosition(list);var row=RowAt(e.OriginalSource);
            blankDrag=row==null;
            if(blankDrag){e.Handled=true;list.Focus();list.UnselectAll();list.CaptureMouse();}
            dragItems=row?.Content is DriveEntry item?(row.IsSelected?Selected():[item]):[];
        };
        list.PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=I.MouseButtonState.Pressed)return;
            var pos=e.GetPosition(list);
            if(Math.Abs(pos.X-down.X)<SW.SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y-down.Y)<SW.SystemParameters.MinimumVerticalDragDistance && box==null)return;
            if(blankDrag){
                if(box==null){box=new SelectionBox(list){IsHitTestVisible=false};AdornerLayer.GetAdornerLayer(list)?.Add(box);list.CaptureMouse();}
                var area=new SW.Rect(down,pos);box.Area=area;box.InvalidateVisual();
                foreach(var item in list.Items)
                    if(list.ItemContainerGenerator.ContainerFromItem(item) is W.ListViewItem row)
                        row.IsSelected=area.IntersectsWith(new SW.Rect(row.TranslatePoint(new(),list),row.RenderSize));
            }else if(dragItems.Length>0){
                var items=dragItems;dragItems=[];
                SW.DragDrop.DoDragDrop(list,new SW.DataObject(dragFormat,items),SW.DragDropEffects.Move|SW.DragDropEffects.Copy);DragHint(null,0,false);
            }
        };
        list.PreviewMouseLeftButtonUp+=(_,_)=>EndDrag(); list.LostMouseCapture+=(_,_)=>EndDrag();
        foreach(var surface in new W.Control[]{list,tree}){
            surface.AllowDrop=true;
            surface.PreviewDragOver+=(_,e)=>{
                if(surface==tree && Ancestor<W.TreeViewItem>(e.OriginalSource)==trashNode){e.Effects=SW.DragDropEffects.None;e.Handled=true;return;}
                var over=RowAt(e.OriginalSource);var node=surface==tree?(SW.FrameworkElement?)Ancestor<W.TreeViewItem>(e.OriginalSource):over?.Content is DriveEntry{IsFolder:true}?over:null;
                bool target=node!=null || surface==list && e.Data.GetDataPresent(SW.DataFormats.FileDrop);
                bool copy=e.KeyStates.HasFlag(SW.DragDropKeyStates.ControlKey);
                if(e.Data.GetData(dragFormat) is DriveEntry[] items && dragTarget!=node)DragHint(node,items.Length,copy);
                e.Effects=!target?SW.DragDropEffects.None:e.Data.GetDataPresent(dragFormat)?(copy?SW.DragDropEffects.Copy:SW.DragDropEffects.Move):e.Data.GetDataPresent(SW.DataFormats.FileDrop)?SW.DragDropEffects.Copy:SW.DragDropEffects.None;e.Handled=true;
            };
            surface.DragLeave+=(_,_)=>DragHint(null,0,false);
            surface.Drop+=async(_,e)=>{
                e.Handled=true;DragHint(null,0,false);
                var target=surface==tree?Ancestor<W.TreeViewItem>(e.OriginalSource):null;
                if(surface==tree && (target==null || target==trashNode)){e.Effects=SW.DragDropEffects.None;e.Handled=true;return;}
                var over=RowAt(e.OriginalSource)?.Content as DriveEntry;
                var folder=surface==tree?target!.Tag as string:over is {IsFolder:true}?over.Id:Folder;
                if(e.Data.GetData(dragFormat) is DriveEntry[] group && (surface==tree || over is {IsFolder:true}))
                    await Safe(()=>e.KeyStates.HasFlag(SW.DragDropKeyStates.ControlKey)?CopyItems(group,folder):Move(group,folder));
                else if(e.Data.GetData(SW.DataFormats.FileDrop) is string[] paths)await Safe(()=>Upload(paths,folder));
            };
        }
    }
    void EndDrag(){
        blankDrag=false;dragItems=[];
        if(box!=null){AdornerLayer.GetAdornerLayer(list)?.Remove(box);box=null;}
        if(list.IsMouseCaptured)list.ReleaseMouseCapture();
    }
    sealed class SelectionBox(SW.UIElement target):Adorner(target){
        public SW.Rect Area;
        protected override void OnRender(M.DrawingContext dc)=>dc.DrawRectangle(new M.SolidColorBrush(M.Color.FromArgb(30,0,110,210)),new M.Pen(M.Brushes.SteelBlue,1),Area);
    }
    void Menu(W.ListViewItem? target,bool keyboard){
        var menu=new W.ContextMenu();
        void Item(string title,string icon,string shortcut,Func<Task> act,bool enabled=true){
            var item=new W.MenuItem{Header=title,Icon=Glyph(icon),InputGestureText=shortcut,IsEnabled=enabled};item.Click+=async(_,_)=>await Safe(act);menu.Items.Add(item);
        }
        var items=Selected();bool single=items.Length==1,file=single&&!items[0].IsFolder;
        if(items.Length==0){Item("새 폴더","\uE710","Ctrl+Shift+N",NewFolder);Item("파일 올리기","\uE898","",PickUpload);Item("붙여넣기","\uE77F","Ctrl+V",Paste);Item("동기화","\uE72C","F5",Refresh);}
        else{
            Item("열기","\uE8E5","Enter",OpenSelected,single);Item("내 PC에서 열기","\uE7F8","",()=>LocalOpen(items[0]),file);Item("웹에서 열기","\uE774","",WebOpen,file);
            if(single && ReportDrivePicker.Accepts(items[0]))Item("보고서 스튜디오에서 열기","\uE8A5","",()=>Done(()=>SendSource?.Invoke(items[0])),SendSource!=null);
            menu.Items.Add(new W.Separator());
            Item("잘라내기","\uE8C6","Ctrl+X",()=>Done(()=>Remember(true)));Item("복사","\uE8C8","Ctrl+C",()=>Done(()=>Remember(false)));Item("붙여넣기","\uE77F","Ctrl+V",Paste);
            Item("이름 바꾸기","\uE8AC","F2",()=>Done(BeginRename),single);Item("삭제 · 휴지통으로","\uE74D","Delete",Trash);
            menu.Items.Add(new W.Separator());Item("다운로드","\uE896","",PickDownload);menu.Items.Add(new W.Separator());
            Item("속성","\uE946","",()=>Done(()=>{if(pane!="세부 정보 창")SetPane("세부 정보 창");}));
        }
        list.ContextMenu=menu;menu.PlacementTarget=target??(SW.UIElement)list;
        menu.Placement=keyboard?PlacementMode.Center:PlacementMode.MousePoint;menu.IsOpen=true;
    }
    async Task OpenSelected(){
        if(Selected() is [var entry]){
            if(entry.IsFolder){var child=current?.Items.OfType<W.TreeViewItem>().FirstOrDefault(n=>Equals(n.Tag,entry.Id));if(child!=null)Select(child);}
            else await EditFile(entry);
        }
    }
    Task WebOpen(){
        if(Selected() is [var item] && !item.IsFolder)OpenWebItem(item);
        return Task.CompletedTask;
    }
    static void OpenWebItem(DriveEntry item){System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://drive.google.com/open?id="+Uri.EscapeDataString(item.Id)){UseShellExecute=true});
    }
    void BeginRename(){
        if(Selected() is not [var item] || list.ItemContainerGenerator.ContainerFromItem(item) is not W.ListViewItem row)return;
        EditName(row,item.Name,async name=>{await workspace.Writes.RenameAsync(item.Id,name,lifetime.Token);await Refresh();});
    }
    Task NewFolder(){
        var folder=Folder;
        EditName(list,"새 폴더",async name=>{await workspace.Writes.CreateFolderAsync(folder,name,lifetime.Token);await Refresh();});
        return Task.CompletedTask;
    }
    void EditName(SW.UIElement target,string initial,Func<string,Task> commit){
        if(Editing)rename!.IsOpen=false;
        var field=new W.TextBox{Text=initial,MinWidth=225,Padding=new SW.Thickness(4)};
        var popup=new Popup{PlacementTarget=target,Placement=PlacementMode.Relative,StaysOpen=false,Child=field,IsOpen=true};rename=popup;
        bool composing=false;
        I.TextCompositionManager.AddPreviewTextInputStartHandler(field,(_,_)=>composing=true);
        I.TextCompositionManager.AddPreviewTextInputHandler(field,(_,_)=>field.Dispatcher.BeginInvoke(()=>composing=false));
        field.PreviewKeyDown+=async(_,e)=>{
            if(e.Key==I.Key.Escape){popup.IsOpen=false;e.Handled=true;return;}
            if(e.Key!=I.Key.Enter || composing || !field.IsEnabled)return;
            e.Handled=true;
            try{ProjectFileNames.Validate(field.Text);field.IsEnabled=false;await commit(field.Text);popup.IsOpen=false;list.Focus();}
            catch(Exception error){Jindan.Contracts.DiagnosticLog.Caught("files",error);notice.Text=Message(error);field.IsEnabled=true;field.Focus();}
        };
        field.Focus();field.SelectAll();
    }
    async Task Trash(){
        var items=Selected();if(items.Length==0 || SW.MessageBox.Show(Owner,$"{items.Length}개 항목을 휴지통으로 이동할까요?","파일 관리",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        try{foreach(var item in items)await workspace.Writes.TrashAsync(item.Id,lifetime.Token);}
        finally{await Refresh();}
    }
    async Task Move(DriveEntry[] items,string? folder){
        var origin=Folder;
        try{foreach(var item in items)await workspace.Writes.MoveAsync(item.Id,folder,lifetime.Token);}
        finally{
            foreach(var id in new[]{origin,folder}.Distinct()){
                if(id==Folder)await Refresh();
                else if(FindNode(root,id) is {} node)SyncTree(node,await workspace.RefreshFilesAsync(id,lifetime.Token));
            }
        }
    }
    static W.TreeViewItem? FindNode(W.TreeViewItem n,string? id){
        if(Equals(n.Tag,id))return n;
        foreach(var child in n.Items.OfType<W.TreeViewItem>())if(FindNode(child,id) is {} result)return result;
        return null;
    }
}
