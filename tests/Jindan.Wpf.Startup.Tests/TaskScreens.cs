using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jindan.Contracts;
using Jindan.Modules.Tasks;

internal static partial class ProjectWorkspaceChecks
{
    sealed class TaskFixture : ITeamTasks
    {
        public string DraftDirectory {get;} = Directory.CreateTempSubdirectory("team-task-screen").FullName;
        internal DateOnly Day=DateOnly.FromDateTime(DateTime.Today);
        internal bool Fail=true;
        internal TeamTask Mine=>new("a",Day,"현장 점검 일정 확인",false,"시험 작성자",true,"v1");
        public Task<IReadOnlyList<TeamTask>> ReadTasksAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<TeamTask>>(
            [Mine,new("b",Day,"팀 회의 준비",true,"다른 팀원",false,"v1")]);
        public Task SaveTaskAsync(TaskEdit edit,CancellationToken ct)=>Fail?Task.FromException(new IOException()):Task.CompletedTask;
    }
    public static void TaskScreens(Action<bool,string> check)
    {
        var service=new TaskFixture();
        var folder=Path.GetFullPath("artifacts/team-management-1128");Directory.CreateDirectory(folder);
        static void Layout(Window w){w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();}
        void Capture(Window w,string file){
            Layout(w);var content=(FrameworkElement)w.Content;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen()){dc.DrawRectangle(Brushes.White,null,new Rect(content.RenderSize));dc.DrawRectangle(new VisualBrush(content),null,new Rect(content.RenderSize));}
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(folder,file));encoder.Save(stream);
        }
        var window=new TeamTaskWindow(service);window.Show();Layout(window);
        var list=All<DataGrid>(window).Single();check(list.Items.Count==2 && list.ActualWidth>300,"calendar and populated daily list both fit in window");
        Capture(window,"tasks-list.png");
        list.SelectedIndex=1;
        check(!All<Button>(window).Single(b=>Equals(b.Content,"수정")).IsEnabled && !All<Button>(window).Single(b=>Equals(b.Content,"삭제")).IsEnabled,"foreign public task is read-only");
        Capture(window,"tasks-readonly.png");
        var calendar=All<Calendar>(window).Single();calendar.SelectedDate=DateTime.Today.AddDays(1);
        check(list.Items.Count==0,"calendar changes the daily list");
        calendar.SelectedDate=DateTime.Today;list.SelectedIndex=0;
        bool saved=false;window.Saved+=()=>saved=true;
        window.Dispatcher.BeginInvoke(new Action(()=>{
            var editor=window.OwnedWindows.OfType<TaskEntryWindow>().Single();Capture(editor,"tasks-edit.png");
            All<TextBox>(editor).Single().Text="합성 수정 내용";
            var save=All<Button>(editor).Single(b=>Equals(b.Content,"저장"));save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(editor.IsVisible && Directory.EnumerateFiles(service.DraftDirectory,"task-*.json").Any(),"offline task save retains draft");
            service.Fail=false;save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }),DispatcherPriority.ApplicationIdle);
        All<Button>(window).Single(b=>Equals(b.Content,"수정")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(saved&&!Directory.EnumerateFiles(service.DraftDirectory,"task-*.json").Any(),"retry publishes dashboard refresh after saving");
        window.Close();Directory.Delete(service.DraftDirectory,true);
    }
}
