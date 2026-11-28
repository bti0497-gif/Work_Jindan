using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Jindan.Contracts.Drive;
using Jindan.Modules.Files;

internal static partial class ProjectWorkspaceChecks
{
    sealed class CadFixture : Fixture
    {
        static readonly byte[] Drawing=Encoding.ASCII.GetBytes(string.Join('\n',
            "0 SECTION 2 HEADER 9 $ACADVER 1 AC1015 0 ENDSEC 0 SECTION 2 ENTITIES 0 LINE 8 0 10 0 20 0 30 0 11 120 21 0 31 0 0 LINE 8 0 10 120 20 0 11 120 21 54 0 LINE 8 0 10 120 20 54 11 0 21 54 0 LINE 8 0 10 0 20 54 11 0 21 0 0 LINE 8 0 10 60 20 0 11 60 21 54 0 CIRCLE 8 0 10 90 20 27 40 17 0 CIRCLE 8 0 10 30 20 30 30 0 40 18 0 TEXT 8 0 10 5 20 62 30 0 40 6 1 PLAN-A 0 ENDSEC 0 EOF".Split(' '))+"\n");
        public readonly TaskCompletionSource Started=new(),Cancelled=new();
        public int GoodReads;
        public override Task<IReadOnlyList<DriveEntry>> FilesAsync(string? folder,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<DriveEntry>>([
                new("good","배치도.DXF","application/octet-stream",Drawing.Length,new DateTimeOffset(2026,11,29,9,0,0,TimeSpan.FromHours(9))),
                new("slow","기계 도면.dxf","application/octet-stream",Drawing.Length),
                new("bad","손상된 도면.dwg","application/octet-stream",8),
                new("large","대형 도면.dxf","application/octet-stream",65L*1024*1024)]);
        public override async Task DownloadAsync(string id,Stream output,CancellationToken ct)
        {
            if(id=="slow"){
                Started.TrySetResult();try{await Task.Delay(Timeout.Infinite,ct);}finally{if(ct.IsCancellationRequested)Cancelled.TrySetResult();}
            }
            if(id=="large")throw new Exception("oversize download started");
            if(id=="good")Interlocked.Increment(ref GoodReads);
            await output.WriteAsync(id=="bad"?"INVALID!"u8.ToArray():Drawing,ct);
        }
    }

    static void CheckCadPane(Window window,Action layout,Action<bool,string> check)
    {
        using var workspace=new CadFixture();
        using var view=new ProjectExplorer(workspace,Path.GetFullPath("artifacts/report-studio-package"));
        window.Content=view;layout();var list=All<ListView>(view).Single();
        void Pick(string id)=>list.SelectedItem=list.Items.OfType<DriveEntry>().Single(r=>r.Id==id);
        void Wait(Func<bool> condition,string name){
            var watch=System.Diagnostics.Stopwatch.StartNew();while(!condition()&&watch.Elapsed.TotalSeconds<20){layout();Thread.Sleep(10);}
            check(condition(),name);
        }
        BitmapSource? Image()=>All<Image>(view).Select(i=>i.Source).OfType<BitmapSource>().FirstOrDefault(i=>i.PixelWidth>200);
        bool Unavailable()=>All<TextBlock>(view).Any(t=>t.Text=="미리보기 없음");
        Pick("slow");Wait(()=>workspace.Started.Task.IsCompleted,"selected CAD starts bounded worker download");
        Pick("good");Wait(()=>workspace.Cancelled.Task.IsCompleted,"switching CAD cancels previous download");
        Wait(()=>Image()!=null,"details pane renders synthetic DXF");
        // Same action as View > Preview pane.
        typeof(ProjectExplorer).GetMethod("SetPane",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(view,["미리 보기 창"]);
        Wait(()=>Image()!=null&&workspace.GoodReads==1,"preview pane reuses the selected revision");
        layout();
        var rendered=All<Image>(view).Single(i=>i.Source==Image());
        check(rendered.ActualHeight>35&&rendered.ActualWidth>100&&rendered.IsVisible,"CAD drawing is arranged in the visible right pane");
        var frame=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();var bounds=new Rect(view.RenderSize);
        using(var dc=drawing.RenderOpen()){dc.DrawRectangle(Brushes.White,null,bounds);dc.DrawRectangle(new VisualBrush(view),null,bounds);}
        frame.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
        using(var file=File.Create(Path.Combine(Directory.CreateDirectory("artifacts/cad-preview-1129").FullName,"cad-pane-100.png")))png.Save(file);
        Pick("bad");Wait(()=>Unavailable()&&Image()==null,"malformed CAD clears old drawing and shows fallback");
        Pick("large");Wait(Unavailable,"oversized CAD shows no preview");
    }
}
