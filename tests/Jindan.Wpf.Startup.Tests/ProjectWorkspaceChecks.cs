using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using Jindan.Modules.Dashboard;
using Jindan.Modules.Tasks;
using Jindan.Modules.Processes;
using Jindan.Modules.Photos;
using Jindan.Modules.Files;

internal static class ProjectWorkspaceChecks
{
    private sealed class Fixture : IProjectWorkspace
    {
        internal byte[] Image=[];
        public WorkRecord Project => new("project","projects",null,"fixture",1,false,new(){["title"]="합성 하수처리장 기술진단",["startDate"]="2026-10-01",["endDate"]="2026-12-31"});
        public bool HasDriveRoot=>true;
        public bool DriveConnected=>true;
        public Task ConnectAsync(string id,string secret,CancellationToken ct)=>throw new Exception("fixture must not authenticate");
        public Task<int> PersonalTaskCountAsync(DateOnly day,CancellationToken ct)=>Task.FromResult(2);
        public Task<IReadOnlyList<WorkRecord>> ProcessesAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<WorkRecord>>(
            [new("p1","processes","project","fixture",1,false,new(){["title"]="전기설비 현장 진단",["startDate"]="2026-10-05",["endDate"]="2026-11-15",["isCompleted"]="true"})]);
        public Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder,CancellationToken ct)=>Task.FromResult<IReadOnlyList<DriveEntry>>(folder==null?
            [new("photos","현장 사진",DriveEntry.FolderMime),new("report","진단 일정.pdf","application/pdf",1024,DateTimeOffset.UnixEpoch){ModifiedBy="시험 작성자"}]:
            [new("image","설비 배치.png","image/png",Image.Length){ModifiedBy="시험 작성자"}]);
        public Task DownloadAsync(string id,Stream output,CancellationToken ct)=>id=="image"?output.WriteAsync(Image,ct).AsTask():throw new InvalidDataException();
        public void Dispose(){}
    }
    private static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var item in All<T>(VisualTreeHelper.GetChild(root,i)))yield return item;
    }
    public static void Run(Action<bool,string> check,string output)
    {
        using var workspace=new Fixture();
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            dc.DrawRectangle(Brushes.Azure,null,new Rect(0,0,180,100));
            for(int i=0;i<3;i++)dc.DrawRoundedRectangle(Brushes.SteelBlue,null,new Rect(10+i*56,24,40,54),6,6);
        }
        var bitmap=new RenderTargetBitmap(180,100,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using(var bytes=new MemoryStream()){png.Save(bytes);workspace.Image=bytes.ToArray();}
        var overview=new ProjectOverview(workspace,new PersonalTaskSection(),new ProcessSection(),new ProjectGallery());
        var window=new Window{Width=1100,Height=710,ShowActivated=false,ShowInTaskbar=false,Content=overview,Background=Brushes.White};
        void Layout(){window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);window.UpdateLayout();}
        void Capture(FrameworkElement view,string name)
        {
            foreach(var scale in new[]{1d,1.25}){
                var frame=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*scale),(int)Math.Ceiling(view.ActualHeight*scale),
                    96*scale,96*scale,PixelFormats.Pbgra32);
                frame.Render(view);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
                using var file=File.Create(Path.Combine(output,$"{name}-{scale*100:0}.png"));encoder.Save(file);
            }
        }
        window.Show();Layout();
        check(All<TextBlock>(overview).Any(t=>t.Text.Contains("전기설비")) && All<TextBlock>(overview).Any(t=>t.Text.Contains("오늘 내 할 일   2")) &&
            All<Image>(overview).Any(i=>i.Source!=null),"project dashboard composes process, private task and photo module views");
        Capture(overview,"project-dashboard");
        var explorer=new ProjectExplorer(workspace);window.Content=explorer;Layout();
        var list=All<ListView>(explorer).Single();
        check(list.Items.Count==2,"explorer lists the selected project root");
        list.SelectedIndex=1;Layout();
        check(All<TextBlock>(explorer).Any(t=>t.Text.Contains("시험 작성자")),"file inspector displays the modifying user");
        var root=(TreeViewItem)All<TreeView>(explorer).Single().Items[0];
        ((TreeViewItem)root.Items[0]).IsSelected=true;Layout();list.SelectedIndex=0;Layout();
        check(list.Items.Count==1 && All<Image>(explorer).Any(i=>i.Source!=null),"tree navigation updates the folder, selection and image preview");
        Capture(explorer,"project-files");window.Close();
    }
}
