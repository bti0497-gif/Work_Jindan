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

internal static partial class ProjectWorkspaceChecks
{
    private class Fixture : IProjectWorkspace, IProjectDriveWrites, IProjectDriveEditing,IProjectTrash
    {
        public string WorkCacheDirectory {get;}=Directory.CreateTempSubdirectory("Jindan-Work-Test-").FullName;
        internal byte[] Image=[],Remote=Pdf();
        internal int Revision=1,WritesCount,Uploads;internal string? CopiedTo;internal string EditorMarker="";
        public IProjectDriveEditing Editing=>this;
        public IProjectTrash Trash=>this;
        public Task<IReadOnlyList<ProjectTrashItem>> ListAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<ProjectTrashItem>>([new(new("trash","이전 측정표.xlsx","application/octet-stream"),"시험 사용자",DateTimeOffset.Now)]);
        public Task<bool> RestoreAsync(string id,CancellationToken ct)=>Task.FromResult(false);
        public Task<IReadOnlyList<DriveVersion>> VersionsAsync(string id,CancellationToken ct)=>Task.FromResult<IReadOnlyList<DriveVersion>>([new(Revision.ToString(),DateTimeOffset.Parse("2026-11-28T11:00:00+09:00"),Remote.Length,"시험 작성자"),new("1",DateTimeOffset.Parse("2026-11-26T09:30:00+09:00"),410,"시험 검토자",true)]);
        public Task<DriveFileState> InspectAsync(string id,CancellationToken ct)=>Task.FromResult(new DriveFileState(Revision.ToString(),"",PhotoMode&&id=="image"?PhotoParent:"root","시험 사용자",EditorMarker,DateTimeOffset.UtcNow));
        public Task MarkAsync(string id,string marker,bool release,CancellationToken ct){
            if(EditorMarker=="" || EditorMarker==marker)EditorMarker=release?"":marker;
            return Task.CompletedTask;
        }
        public async Task<DriveFileState> UpdateContentAsync(string id,string expected,Stream input,CancellationToken ct){
            if(expected!=Revision.ToString())throw new InvalidOperationException("stale revision");
            using var buffer=new MemoryStream();await input.CopyToAsync(buffer,ct);Remote=buffer.ToArray();WritesCount++;Revision++;return await InspectAsync(id,ct);
        }
        public Task CopyAsync(string id,string? parent,CancellationToken ct){CopiedTo=parent;return Task.CompletedTask;}
        public Task DownloadSourceAsync(string id,Stream target,long remaining,CancellationToken ct){
            if(Remote.Length>remaining)throw new InvalidDataException();return target.WriteAsync(Remote,ct).AsTask();
        }
        internal readonly TaskCompletionSource Uploaded=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? MovedTo,NewFolder;
        internal string FolderName="현장 사진";
        public byte[] LastPhotoUpload=[];public string? UploadFolder;public bool PhotoMode;public string PhotoParent="photos";public string? DayFolderName;
        public IProjectDriveWrites Writes=>this;
        public Task CreateFolderAsync(string? parent,string name,CancellationToken ct){NewFolder=name;if(PhotoMode && parent=="photos")DayFolderName=name;return Task.CompletedTask;}
        public Task TrashAsync(string item,CancellationToken ct)=>throw new NotSupportedException();
        public Task RenameAsync(string item,string name,CancellationToken ct){FolderName=name;return Task.CompletedTask;}
        public Task MoveAsync(string item,string? parent,CancellationToken ct){MovedTo=parent;if(PhotoMode && item=="image")PhotoParent=parent!;return Task.CompletedTask;}
        public async Task UploadAsync(string? parent,string name,Stream input,IProgress<long>? progress,CancellationToken ct){
            if(PhotoMode){UploadFolder=parent;using var image=new MemoryStream();await input.CopyToAsync(image,ct);LastPhotoUpload=image.ToArray();}
            Uploads++;progress?.Report(input.Length/2);await Uploaded.Task.WaitAsync(ct);
        }
        internal static byte[] Pdf(){
            const string drawing="0.1 0.3 0.55 rg 10 95 140 12 re f 0.35 g 12 78 110 2 re f 12 65 130 2 re f 12 52 100 2 re f";
            string[] objects=["<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Count 1 /Kids [3 0 R] >>","<< /Type /Page /Parent 2 0 R /MediaBox [0 0 160 120] /Contents 4 0 R /Resources << >> >>",$"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream"];
            var text=new System.Text.StringBuilder("%PDF-1.4\n");var offsets=new List<int>();
            for(int i=0;i<objects.Length;i++){offsets.Add(text.Length);text.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");}
            var xref=text.Length;text.Append("xref\n0 5\n0000000000 65535 f \n");foreach(var offset in offsets)text.Append($"{offset:0000000000} 00000 n \n");
            text.Append($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");return System.Text.Encoding.ASCII.GetBytes(text.ToString());
        }
        internal string ManagedTitle="합성 하수처리장 기술진단";
        public WorkRecord Project => new("project","projects",null,"fixture",1,false,new(){["title"]=ManagedTitle,["startDate"]="2026-10-01",["endDate"]="2026-12-31"});
        public bool HasDriveRoot=>true;
        public bool DriveConnected=>true;
        public Task ConnectAsync(string id,string secret,CancellationToken ct)=>throw new Exception("fixture must not authenticate");
        public Task<int> PersonalTaskCountAsync(DateOnly day,CancellationToken ct)=>Task.FromResult(2);
        public Task<IReadOnlyList<WorkRecord>> ProcessesAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<WorkRecord>>(
            [new("p1","processes","project","fixture",1,false,new(){["title"]="전기설비 현장 진단",["startDate"]="2026-10-05",["endDate"]="2026-11-15",["isCompleted"]="true"})]);
        public virtual Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder,CancellationToken ct){
            if(PhotoMode && folder!=null){
                var entries=new List<DriveEntry>();
                if(folder==PhotoParent)entries.Add(new("image","설비 배치.png","image/png",Image.Length,DateTimeOffset.Parse("2026-11-28T10:00:00+09:00")));
                if(folder=="photos" && DayFolderName!=null)entries.Add(new("date-folder",DayFolderName,DriveEntry.FolderMime));
                return Task.FromResult<IReadOnlyList<DriveEntry>>(entries);
            }
            return Task.FromResult<IReadOnlyList<DriveEntry>>(folder==null?
            [new("photos",FolderName,DriveEntry.FolderMime),new("report","진단 일정.pdf","application/pdf",1024,DateTimeOffset.UnixEpoch){ModifiedBy="시험 작성자"}]:
            [new("image","설비 배치.png","image/png",Image.Length,DateTimeOffset.Parse("2026-11-28T12:00:00+09:00")){ModifiedBy="시험 작성자"}]);
        }
        public virtual Task DownloadAsync(string id,Stream output,CancellationToken ct)=>output.WriteAsync(id=="image"?Image:Remote,ct).AsTask();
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
        var originalContext=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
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
        var explorer=new ProjectExplorer(workspace,Path.GetFullPath("artifacts/report-studio-package"));window.Content=explorer;Layout();
        var list=All<ListView>(explorer).Single();
        check(list.Items.Count==2,"explorer lists the selected project root");
        list.SelectedIndex=1;Layout();
        check(All<TextBlock>(explorer).Any(t=>t.Text.Contains("시험 작성자")),"file inspector displays the modifying user");
        var root=(TreeViewItem)All<TreeView>(explorer).Single().Items[0];
        ((TreeViewItem)root.Items[0]).IsSelected=true;Layout();list.SelectedIndex=0;Layout();
        check(list.Items.Count==1 && All<Image>(explorer).Any(i=>i.Source!=null),"tree navigation updates the folder, selection and image preview");
        Capture(explorer,"project-files");ExerciseExplorer(explorer,list,workspace,root,Layout,check);explorer.Dispose();CheckCadPane(window,Layout,check);window.Close();SynchronizationContext.SetSynchronizationContext(originalContext);
    }
}
