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
        var path=Directory.CreateDirectory(Path.GetFullPath("artifacts/explorer-library-1128")).FullName;
        void Until(Func<bool> ready,int seconds=25){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while(!ready() && timer.Elapsed.TotalSeconds<seconds){layout();Thread.Sleep(12);}
            layout();
        }
        void SendKey(UIElement element,Key key){
            element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(element),0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
            layout();
        }
        void Click(string text)=>All<Button>(explorer).First(b=>Equals(b.Content,text) || System.Windows.Automation.AutomationProperties.GetName(b)==text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
                    var popupImage=Frame(overlay);
                    dc.DrawImage(popupImage,new Rect(Math.Round(pos.X),Math.Round(pos.Y),popupImage.PixelWidth,popupImage.PixelHeight));
                }
            }
            var pixels=new RenderTargetBitmap(baseImage.PixelWidth,baseImage.PixelHeight,96,96,PixelFormats.Pbgra32);pixels.Render(visual);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(pixels));using var file=File.Create(Path.Combine(path,name+".png"));png.Save(file);
        }
        void CaptureDialog(string name,Window window){
            var content=(FrameworkElement)window.Content;content.UpdateLayout();
            const int inset=12;
            var image=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth)+2*inset,(int)Math.Ceiling(content.ActualHeight)+2*inset,96,96,PixelFormats.Pbgra32);
            var surface=new DrawingVisual();
            using(var draw=surface.RenderOpen()){
                draw.DrawRectangle(Brushes.White,null,new Rect(0,0,image.PixelWidth,image.PixelHeight));
                draw.DrawRectangle(new VisualBrush(content),null,new Rect(new Point(inset,inset),content.RenderSize));
            }
            image.Render(surface);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
            using var file=File.Create(Path.Combine(path,name+".png"));png.Save(file);
        }
        root.IsSelected=true;layout();
        list.SelectedItem=list.Items.Cast<DriveEntry>().Single(entry=>entry.Id=="report");
        BitmapSource? PdfPage()=>All<Image>(explorer).Select(image=>image.Source).OfType<BitmapSource>()
            .FirstOrDefault(image=>image.PixelWidth>100);
        bool PreviewFailed()=>All<TextBlock>(explorer).Any(text=>text.Text=="미리보기 없음");
        // The PDF worker allows 45 seconds after process start. Allow time for startup and UI dispatch as well.
        Until(()=>PdfPage()!=null || PreviewFailed(),55);
        var sourceImage=PdfPage()??throw new InvalidOperationException(PreviewFailed()
            ? "The bundled PDF worker reported a preview failure for the synthetic document."
            : "The explorer did not show the synthetic PDF preview before the test deadline.");
        check(true,"PDF first page rendered by bundled PDF.js from synthetic bytes");
        var bgra=new FormatConvertedBitmap(sourceImage,PixelFormats.Bgra32,null,0);
        byte[] Pixel(double x,double y){var pixel=new byte[4];bgra.CopyPixels(new Int32Rect((int)(bgra.PixelWidth*x),(int)(bgra.PixelHeight*y),1,1),pixel,4,0);return pixel;}
        check(Pixel(.5,.8).All(b=>b==255) && Pixel(.5,.16)[0]>Pixel(.5,.16)[2],"PDF thumbnail retains opaque white paper and coloured header");
        Capture("01-list-pdf");
        list.SelectAll();layout();check(All<TextBlock>(explorer).Any(t=>t.Text=="2개 선택됨"),"multi-selection updates properties");
        Capture("02-multi");
        list.SelectedIndex=0;list.UnselectAll();list.SelectedIndex=0;
        SendKey(list,Key.Apps);var menu=list.ContextMenu;check(menu.IsOpen && menu.Items.OfType<MenuItem>().Any(i=>Equals(i.Header,"삭제 · 휴지통으로")),"keyboard opens item context menu");Capture("03-menu",menu);menu.IsOpen=false;
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        SendKey(list,Key.F2);var popup=(Popup)typeof(ProjectExplorer).GetField("rename",flags)!.GetValue(explorer)!;
        var field=(TextBox)popup.Child;check(popup.IsOpen && field.Text=="현장 사진","F2 opens inline rename");Capture("04-rename",field);SendKey(field,Key.Escape);check(!popup.IsOpen,"Esc cancels rename");
        SendKey(list,Key.Enter);Until(()=>list.Items.Count==1);check(list.Items.Cast<DriveEntry>().Single().Id=="image","Enter navigates into folder");Click("큰 아이콘");layout();check(list.View==null && list.ItemTemplate!=null,"view toggle switches to tiles");
        Until(()=>All<Image>(list).Any(i=>i.Source!=null));check(All<Image>(list).Any(i=>i.Source!=null),"large icons show image thumbnails");Capture("05-thumbnails");
        SendKey(list,Key.Back);layout();Click("자세히");layout();
        var source=(DriveEntry)list.Items[1];
        var dragFormat=(string)typeof(ProjectExplorer).GetField("dragFormat",flags)!.GetValue(explorer)!;
        void Drop(UIElement target,DataObject data,DragDropEffects effect,DragDropKeyStates keys=DragDropKeyStates.None){
            var ctor=typeof(DragEventArgs).GetConstructors(flags).Single(c=>c.GetParameters().Length==5);
            var args=(DragEventArgs)ctor.Invoke([data,keys,effect,target,new Point()]);
            args.RoutedEvent=DragDrop.DropEvent;target.RaiseEvent(args);layout();
        }
        Drop((TreeViewItem)root.Items[0],new DataObject(dragFormat,new[]{source}),DragDropEffects.Move);
        check(fixture.MovedTo=="photos","dropping item on tree folder dispatches move");
        Drop((TreeViewItem)root.Items[0],new DataObject(dragFormat,new[]{source}),DragDropEffects.Copy,DragDropKeyStates.ControlKey);
        check(fixture.CopiedTo=="photos","Ctrl drop copies into project tree folder");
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
        check(list.ContextMenu.Items.OfType<MenuItem>().Select(m=>m.Header).SequenceEqual(new[]{"새 폴더","파일 올리기","붙여넣기","동기화"}),"blank-area menu offers create, upload and sync");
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
        list.SelectedItem=list.Items.Cast<DriveEntry>().Single(e=>e.Id=="report");layout();
        var report=(DriveEntry)list.SelectedItem;
        var clip=new DataObject();explorer.WriteClipboard=(format,value)=>clip.SetData(format,value);explorer.ReadClipboard=()=>clip;
        Click("복사");((TreeViewItem)root.Items[0]).IsSelected=true;layout();fixture.CopiedTo=null;
        Click("붙여넣기");Until(()=>fixture.CopiedTo=="photos");check(fixture.CopiedTo=="photos","clipboard transfer copies original selection to current folder");
        root.IsSelected=true;layout();list.SelectedItem=report;Click("잘라내기");((TreeViewItem)root.Items[0]).IsSelected=true;layout();fixture.MovedTo=null;
        Click("붙여넣기");Until(()=>fixture.MovedTo=="photos");check(fixture.MovedTo=="photos","cut and paste moves the selected file");
        var uploadedBefore=fixture.Uploads;clip=new DataObject(DataFormats.FileDrop,new[]{sample});Click("붙여넣기");
        Until(()=>fixture.Uploads>uploadedBefore && !explorer.HasPendingTransfers);check(fixture.Uploads>uploadedBefore,"paste Windows file-drop data queues an upload");
        root.IsSelected=true;layout();list.SelectedItem=report;layout();
        var work=(DriveWorkingCopies)typeof(ProjectExplorer).GetField("working",flags)!.GetValue(explorer)!;
        var timer=(System.Windows.Threading.DispatcherTimer)typeof(ProjectExplorer).GetField("editTimer",flags)!.GetValue(explorer)!;timer.Stop();
        string file="";
        void Wait(Task task){Until(()=>task.IsCompleted);task.GetAwaiter().GetResult();}
        Wait(OpenFile());async Task OpenFile(){file=await work.Open(report,report.Name,_=>{},default);}
        Capture("07-editing");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!,"~lock.tmp"),"temp");
        Wait(work.Flush(true,false,default));check(fixture.WritesCount==0,"lock file and unmodified source never trigger a version upload");
        File.WriteAllText(file,"first");File.WriteAllText(file,"latest");Thread.Sleep(150);Wait(work.Flush(false,false,default));
        check(fixture.WritesCount==0,"consecutive file saves are debounced");Thread.Sleep(1000);
        using(var office=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete))Wait(work.Flush(false,false,default));
        check(fixture.WritesCount==1 && System.Text.Encoding.UTF8.GetString(fixture.Remote)=="latest" && work.Status(report.Id)=="반영됨","watcher publishes latest bytes once to the same item");Capture("08-synced");
        fixture.Revision++;File.WriteAllText(file,"pending");Wait(work.Flush(true,false,default));
        check(work.Status(report.Id)=="충돌" && fixture.WritesCount==1,"remote version change preserves local bytes and blocks upload");Capture("09-conflict");
        DriveEntry? sent=null;explorer.SendSource+=entry=>sent=entry;SendKey(list,Key.Apps);
        var studio=list.ContextMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"보고서 스튜디오에서 열기"));
        Capture("10-send-source",list.ContextMenu);studio.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));list.ContextMenu.IsOpen=false;
        check(sent==report,"studio command passes selected source to host");
        work.Dispose();using var restart=new DriveWorkingCopies(fixture,(_,_)=>{},(_,_)=>ConflictChoice.Overwrite);
        void Age(){
            var journal=Directory.GetFiles(fixture.WorkCacheDirectory,"journal.json",SearchOption.AllDirectories).Single();
            var data=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(journal))!;
            data["LastUsed"]=DateTimeOffset.UtcNow.AddDays(-20);File.WriteAllText(journal,data.ToJsonString());
        }
        Age();int prompts=0;Wait(restart.Recover(_=>{prompts++;return false;},default));Wait(restart.Clean(default));
        check(prompts==1 && File.ReadAllText(file)=="pending","declined recovery and cleanup preserve unpublished changes");
        Wait(restart.Recover(_=>true,default));check(fixture.WritesCount==2 && System.Text.Encoding.UTF8.GetString(fixture.Remote)=="pending","approved recovery after restart publishes pending version");
        Wait(restart.Close(default));check(fixture.EditorMarker=="","recovery releases the crashed editor's own advisory marker");restart.Dispose();Age();Wait(restart.Clean(default));check(!File.Exists(file),"aged clean payload removed only after hash verification");
        fixture.Remote=Fixture.Pdf();
        var session=Directory.CreateTempSubdirectory("Jindan-Source-Test-").FullName;
        var bridge=new Jindan.Fluent.Desktop.ReportSourceBridge(session,fixture,()=>true);bridge.Prepare();
        Wait(bridge.Stage([report],default));
        var inbox=Path.Combine(session,"drive-inbox");
        check(Directory.GetFiles(inbox,"*.ready").Length==1 && Directory.GetFiles(inbox,"*.pdf",SearchOption.AllDirectories).Select(File.ReadAllBytes).Single().SequenceEqual(fixture.Remote),"host passes only immutable source bytes and an empty ready marker");
        try{Wait(bridge.Stage([report with{Size=512L*1024*1024+1}],default));throw new Exception("accepted oversized source");}
        catch(InvalidDataException){check(Directory.GetFiles(inbox,"*.ready").Length==1,"over-limit source refused before publishing any delivery");}
        bool sawTrash=false;
        explorer.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>{
            var dialog=Window.GetWindow(explorer).OwnedWindows.Cast<Window>().Single(w=>w.Title=="프로젝트 휴지통");
            sawTrash=All<ListView>(dialog).Single().Items.OfType<ProjectTrashItem>().Any(t=>t.DeletedBy=="시험 사용자");
            Capture("11-project-trash",(FrameworkElement)dialog.Content);dialog.Close();
        }));
        SendKey(All<TreeViewItem>(explorer).Single(item=>Equals(item.Header,"휴지통")),Key.Enter);check(sawTrash,"trash dialog lists only workspace results and deletion metadata");
        void Dialog(string title,System.Action<Window> inspect,System.Action show){
            Exception? failed=null;bool seen=false;
            var observer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(700)};
            observer.Tick+=(_,_)=>{
                var window=Window.GetWindow(explorer).OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.Title.StartsWith(title));
                if(window==null)return;observer.Stop();
                try{inspect(window);seen=true;}catch(Exception error){failed=error;}finally{if(window.IsVisible)window.Close();}
            };
            observer.Start();try{show();}finally{observer.Stop();}
            if(failed!=null)throw failed;check(seen,title+" opens from explorer");
        }
        root.IsSelected=true;layout();list.SelectedItem=report;layout();
        Dialog("버전 기록",w=>{check(All<ListView>(w).Single().Items.Count>0,"revision details available");CaptureDialog("12-versions",w);},()=>Click("버전 기록"));
        var scope=All<ComboBox>(explorer).Single(c=>c.Items.Contains("프로젝트 전체"));
        Dialog("프로젝트 전체 검색",w=>{var results=All<ListView>(w).Single();
            check(results.Items.OfType<ProjectSearchHit>().Any(h=>h.File.Id=="image"&&h.Location.EndsWith(fixture.FolderName)),"search displays nested file location");CaptureDialog("13-search",w);},()=>scope.SelectedIndex=1);
        var filtered=ProjectFileSearch.Find(fixture,new ProjectSearchFilter("설 비배치","이미지",new DateTime(2026,11,27),new DateTime(2026,11,29),"시험작성자"),default);
        Wait(filtered);check(filtered.Result.Count==1,"whitespace, file type, date and editor filters");
        var cancelled=ProjectFileSearch.Find(fixture,new(""),new CancellationToken(true));try{Wait(cancelled);throw new Exception("search cancellation ignored");}catch(OperationCanceledException){check(true,"previous search can be cancelled");}
        fixture.PhotoMode=true;var photoNode=(TreeViewItem)root.Items[0];photoNode.IsSelected=true;layout();
        Wait((Task)typeof(ProjectExplorer).GetMethod("SetPhotoFolder",flags)!.Invoke(explorer,null)!);
        Dialog("사진 정리 계획",w=>{check(All<ListView>(w).Single().Items.OfType<PhotoOrganization.PlanRow>().Any(r=>r.Basis=="수정일 대체"),"existing image fallback visible in plan");CaptureDialog("14-photo-plan",w);All<Button>(w).First(b=>Equals(b.Content,"확인 후 이동")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));},
            ()=>Wait((Task)typeof(ProjectExplorer).GetMethod("OrganizePhotos",flags)!.Invoke(explorer,null)!));
        check(fixture.PhotoParent=="date-folder" && fixture.DayFolderName=="2026-11-28","confirmed photo plan creates one dated folder and moves the original");
        var moves=System.Text.Json.JsonSerializer.Deserialize<List<ProjectExplorer.PhotoMove>>(File.ReadAllBytes(Path.Combine(fixture.WorkCacheDirectory,"photo-settings","moves.json")))!;
        Wait(explorer.UndoPhotoJournal(moves,default));check(moves.Count==0 && fixture.PhotoParent=="photos","undo moves the same image back to its original folder");
        var jpeg=Path.Combine(path,"synthetic-exif.jpg");
        var meta=new BitmapMetadata("jpg");meta.SetQuery("/app1/ifd/exif/{ushort=36867}","2025:03:04 12:34:56");
        using(var bytes=new MemoryStream(fixture.Image)){
            var bitmap=BitmapDecoder.Create(bytes,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
            var encoder=new JpegBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap,null,meta,null));using var output=File.Create(jpeg);encoder.Save(output);
        }
        check(PhotoOrganization.LocalDate(jpeg)==(new DateOnly(2025,3,4),false),"JPEG DateTimeOriginal takes priority over file modification time");
        // Reuse the independent WIC encoder's TIFF metadata in HEIF file/item-data and PNG eXIf containers.
        var jpgBytes=File.ReadAllBytes(jpeg);var exifAt=jpgBytes.AsSpan().IndexOf("Exif"u8);
        var tiff=jpgBytes[(exifAt+6)..(exifAt-2+System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(jpgBytes.AsSpan(exifAt-2)))];
        static byte[] Be(int value)=>[(byte)(value>>24),(byte)(value>>16),(byte)(value>>8),(byte)value];
        static byte[] Box(string type,byte[] content)=>[..Be(8+content.Length),..System.Text.Encoding.ASCII.GetBytes(type),..content];
        var entry=Box("infe",[2,0,0,0,0,1,0,0,.."Exif"u8,0]);
        var info=Box("iinf",[0,0,0,0,0,1,..entry]);
        byte[] payload=[0,0,0,0,..tiff];
        var loc=Box("iloc",[1,0,0,0,0x44,0,0,1,0,1,0,1,0,0,0,1,..Be(0),..Be(payload.Length)]);
        using(var heic=new MemoryStream([..Box("ftyp",[.."heic"u8,0,0,0,0,.."mif1"u8]),..Box("meta",[0,0,0,0,..info,..loc,..Box("idat",payload)])]))
            check(PhotoOrganization.ReadOriginalDate(heic)==new DateOnly(2025,3,4),"HEIC item metadata reads DateTimeOriginal without an installed decoder");
        using(var pngExif=new MemoryStream([137,80,78,71,13,10,26,10,..Be(tiff.Length),.."eXIf"u8,..tiff,0,0,0,0]))
            check(PhotoOrganization.ReadOriginalDate(pngExif)==new DateOnly(2025,3,4),"PNG eXIf metadata reads DateTimeOriginal");
        var pngPath=Path.Combine(path,"synthetic-fallback.png");File.WriteAllBytes(pngPath,fixture.Image);File.SetLastWriteTime(pngPath,new DateTime(2026,10,12,12,0,0));
        check(PhotoOrganization.LocalDate(pngPath)==(new DateOnly(2026,10,12),true),"PNG without EXIF uses file modification date");
        void UploadPhoto()=>Wait((Task)typeof(ProjectExplorer).GetMethod("Upload",flags)!.Invoke(explorer,[new[]{pngPath},"photos"])!);
        void AcceptUpload(Window w)=>All<Button>(w).Single(b=>Equals(b.Content,"올리기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dialog("사진 올리기",w=>{AcceptUpload(w);},UploadPhoto);
        check(fixture.UploadFolder=="date-folder" && fixture.DayFolderName=="2026-10-12" && fixture.LastPhotoUpload.SequenceEqual(fixture.Image),"date-organized upload uses unmodified PNG bytes");
        Dialog("사진 올리기",w=>{All<RadioButton>(w).Single(b=>Equals(b.Content,"그대로 올리기")).IsChecked=true;AcceptUpload(w);},UploadPhoto);
        check(fixture.UploadFolder=="photos","as-is upload stays in original folder");
        Dialog("사진 올리기",w=>check(All<RadioButton>(w).Single(b=>Equals(b.Content,"그대로 올리기")).IsChecked==true,"upload layout choice persists"),UploadPhoto);
    }
}
