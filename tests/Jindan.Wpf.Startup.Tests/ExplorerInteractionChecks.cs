using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Jindan.Contracts.Drive;
using Jindan.Modules.Files;

internal static partial class ProjectWorkspaceChecks
{
    static void ExerciseExplorer(ProjectExplorer explorer,ListView list,Fixture fixture,TreeViewItem root,Action layout,Action<bool,string> check)
    {
        var path=Directory.CreateDirectory(Path.GetFullPath("artifacts/project-files-1128")).FullName;
        void Until(Func<bool> ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while(!ready() && timer.Elapsed.TotalSeconds<25){layout();Thread.Sleep(12);}
            layout();
        }
        void SendKey(UIElement element,Key key){
            element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(element),0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
            layout();
        }
        void Click(string text)=>All<Button>(explorer).First(b=>Equals(b.Content,text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Capture(string name,FrameworkElement? overlay=null){
            layout();
            RenderTargetBitmap Frame(FrameworkElement e){
                var b=new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth),(int)Math.Ceiling(e.ActualHeight),96,96,PixelFormats.Pbgra32);var content=new DrawingVisual();using(var dc=content.RenderOpen())dc.DrawRectangle(new VisualBrush(e),null,new Rect(e.RenderSize));b.Render(content);return b;
            }
            var baseImage=Frame(explorer);var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen()){
                dc.DrawImage(baseImage,new Rect(0,0,baseImage.Width,baseImage.Height));
                if(overlay!=null){
                    var pos=explorer.PointFromScreen(overlay.PointToScreen(new Point()));
                    dc.DrawImage(Frame(overlay),new Rect(pos,overlay.RenderSize));
                }
            }
            var pixels=new RenderTargetBitmap(baseImage.PixelWidth,baseImage.PixelHeight,96,96,PixelFormats.Pbgra32);pixels.Render(visual);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(pixels));using var file=File.Create(Path.Combine(path,name+".png"));png.Save(file);
        }
        root.IsSelected=true;layout();list.SelectedIndex=1;
        Until(()=>All<Image>(explorer).Any(i=>i.Source!=null));
        check(All<Image>(explorer).Any(i=>i.Source is BitmapSource),"PDF first page rendered by bundled PDF.js from synthetic bytes");
        Capture("01-list-pdf");
        list.SelectAll();layout();check(All<TextBlock>(explorer).Any(t=>t.Text=="2개 선택됨"),"multi-selection updates properties");
        Capture("02-multi");
        list.SelectedIndex=0;list.UnselectAll();list.SelectedIndex=0;
        SendKey(list,Key.Apps);var menu=list.ContextMenu;check(menu.IsOpen && menu.Items.OfType<MenuItem>().Any(i=>Equals(i.Header,"삭제 · 휴지통으로")),"keyboard opens item context menu");Capture("03-menu",menu);menu.IsOpen=false;
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        SendKey(list,Key.F2);var popup=(Popup)typeof(ProjectExplorer).GetField("rename",flags)!.GetValue(explorer)!;
        var field=(TextBox)popup.Child;check(popup.IsOpen && field.Text=="현장 사진","F2 opens inline rename");Capture("04-rename",field);SendKey(field,Key.Escape);check(!popup.IsOpen,"Esc cancels rename");
        SendKey(list,Key.Enter);Until(()=>list.Items.Count==1);check(list.Items.Cast<DriveEntry>().Single().Id=="image","Enter navigates into folder");Click("보기 전환");layout();check(list.View==null && list.ItemTemplate!=null,"view toggle switches to tiles");
        Until(()=>All<Image>(list).Any(i=>i.Source!=null));check(All<Image>(list).Any(i=>i.Source!=null),"large icons show image thumbnails");Capture("05-thumbnails");
        SendKey(list,Key.Back);layout();Click("보기 전환");layout();
        var source=(DriveEntry)list.Items[1];
        var dragFormat=(string)typeof(ProjectExplorer).GetField("dragFormat",flags)!.GetValue(explorer)!;
        void Drop(UIElement target,DataObject data,DragDropEffects effect){
            var ctor=typeof(DragEventArgs).GetConstructors(flags).Single(c=>c.GetParameters().Length==5);
            var args=(DragEventArgs)ctor.Invoke([data,DragDropKeyStates.None,effect,target,new Point()]);
            args.RoutedEvent=DragDrop.DropEvent;target.RaiseEvent(args);layout();
        }
        Drop((TreeViewItem)root.Items[0],new DataObject(dragFormat,new[]{source}),DragDropEffects.Move);
        check(fixture.MovedTo=="photos","dropping item on tree folder dispatches move");
        var sample=Path.Combine(path,"synthetic-upload.bin");File.WriteAllBytes(sample,new byte[4096]);
        Drop(list,new DataObject(DataFormats.FileDrop,new[]{sample}),DragDropEffects.Copy);
        Until(()=>All<TextBlock>(explorer).Any(t=>t.Text.Contains("2,048")));
        check(explorer.HasPendingTransfers && All<TextBlock>(explorer).Any(t=>t.Text.Contains("2,048")),"Windows file drop queues upload and reports acknowledged bytes");
        Capture("06-upload");((TreeViewItem)root.Items[0]).IsSelected=true;layout();check(explorer.HasPendingTransfers,"navigation retains pending upload");
        fixture.Uploaded.SetResult();Until(()=>!explorer.HasPendingTransfers);
        root.IsSelected=true;layout();
        var zip=Path.Combine(path,"synthetic.zip");
        var save=(Task)typeof(ProjectExplorer).GetMethod("DownloadTo",flags)!.Invoke(explorer,[list.Items.Cast<DriveEntry>().ToArray(),zip,CancellationToken.None])!;
        Until(()=>save.IsCompleted);save.GetAwaiter().GetResult();
        using var archive=ZipFile.OpenRead(zip);
        check(archive.GetEntry("현장 사진/설비 배치.png")?.Length==fixture.Image.Length && archive.GetEntry("진단 일정.pdf")!=null,"multi-download ZIP preserves folder structure and original file bytes");
        list.UnselectAll();SendKey(list,Key.Apps);
        check(list.ContextMenu.Items.OfType<MenuItem>().Select(m=>m.Header).SequenceEqual(new[]{"새 폴더","파일 올리기","동기화"}),"blank-area menu offers create, upload and sync");
        list.ContextMenu.IsOpen=false;
        list.SelectedIndex=0;SendKey(list,Key.F2);
        popup=(Popup)typeof(ProjectExplorer).GetField("rename",flags)!.GetValue(explorer)!;
        field=(TextBox)popup.Child;field.Text="a/b";SendKey(field,Key.Enter);
        check(popup.IsOpen && fixture.FolderName=="현장 사진","invalid inline name is rejected before mutation");
        field.Text="현장 기록";SendKey(field,Key.Enter);
        check(fixture.FolderName=="현장 기록" && Equals(((TreeViewItem)root.Items[0]).Header,"현장 기록"),"Enter commits rename and updates tree");
        Click("새 폴더");popup=(Popup)typeof(ProjectExplorer).GetField("rename",flags)!.GetValue(explorer)!;
        field=(TextBox)popup.Child;field.Text="새 작업";SendKey(field,Key.Enter);
        check(fixture.NewFolder=="새 작업","create-folder command uses current workspace");
        var search=All<TextBox>(explorer).Single(t=>Equals(t.ToolTip,"현재 폴더에서 이름 검색"));
        search.Text="일정";layout();check(list.Items.Cast<DriveEntry>().Single().Id=="report","current-folder name search");
        search.Clear();layout();
    }
}
