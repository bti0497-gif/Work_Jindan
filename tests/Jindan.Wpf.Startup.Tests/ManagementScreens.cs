using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jindan.Contracts;
using Jindan.Fluent.Shared;
using Jindan.Modules.Projects;
using Jindan.Modules.Processes;
using Jindan.Modules.Dashboard;

internal static partial class ProjectWorkspaceChecks
{
    sealed class ManagementFixture : IWorkManagement
    {
        public string CurrentProcessProject=>"project";
        public string DraftDirectory{get;}=Directory.CreateTempSubdirectory("JindanManagement").FullName;
        public ManagedWork Project=new("project","","합성 하수처리장 기술진단","2026-10-01","2026-12-31","<b>설비 점검</b> 및 운영 현황 검토","시험 작성자","2026-10-01","2026-11-15","v1",false,true);
        public Task<ManagementList> ReadAsync(CancellationToken ct)=>Task.FromResult(new ManagementList([Project,Project with{Id="2",Title="합성 정수장",Start="2001-01-01",End="2001-01-31",CanEdit=false}],
            [Project with{Parent="project",Id="a",Title="현장 조사",End="2026-11-01",Completed=true},Project with{Parent="project",Id="b",Title="계측 자료 분석",Start="2026-11-02"}]));
        public Task SaveAsync(IReadOnlyList<WorkChange> changes,CancellationToken ct){
            var edit=changes.Single();
            if(edit.Kind!=WorkKind.Project||edit.Action!=WorkAction.Edit||edit.Id!=Project.Id||edit.Version!=Project.Version)throw new InvalidOperationException("WORK_CONFLICT");
            Project=Project with{Title=edit.Title,Version="v2"};return Task.CompletedTask;
        }
    }
    public static void ManagementScreens(Action<bool,string> check){
        var output=Path.GetFullPath("artifacts/project-process-management-1128");Directory.CreateDirectory(output);
        var service=new ManagementFixture();
        static void Layout(Window w){w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();}
        void Capture(Window w,string name){
            Layout(w);var v=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth),(int)Math.Ceiling(v.ActualHeight),96,96,PixelFormats.Pbgra32);
            var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.DrawRectangle(Brushes.White,null,new Rect(v.RenderSize));dc.DrawRectangle(new VisualBrush(v),null,new Rect(v.RenderSize));}
            bmp.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using var file=File.Create(Path.Combine(output,name+".png"));png.Save(file);
        }
        var projects=new ProjectManagement(service);projects.Show();Layout(projects);
        var grid=All<DataGrid>(projects).Single();check(grid.Items.Count==2,"project rows loaded into WPF");
        Capture(projects,"01-project-list");grid.SelectedIndex=1;check(!All<Button>(projects).Single(b=>Equals(b.Content,"수정")).IsEnabled,"project editor denies non-owner");
        var filter=All<CheckBox>(projects).Single(b=>Equals(b.Content,"진행 중만"));
        filter.IsChecked=true;filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        check(!grid.Items.Cast<object>().Any(item=>item.ToString()!.Contains("합성 정수장")),"active filter excludes overdue projects");
        check(!All<Button>(projects).Any(b=>Equals(b.Content,"완료")||Equals(b.Content,"완료 취소")),"no project completion command");
        All<TextBox>(projects).First().Text="없는 시설";check(grid.Items.Count==0,"project title search");projects.Close();
        var p=service.Project;
        var initial=new WorkChange(WorkKind.Project,WorkAction.Edit,p.Id,"",p.Version,p.Title,p.Start,p.End,p.Content);
        int attempts=0;var editor=new WorkEntryDialog(service,initial,_=>++attempts==1?Task.FromException(new IOException()):Task.CompletedTask,_=>"오프라인 · 다시 시도하세요");
        editor.Show();Layout(editor);Capture(editor,"02-project-edit");
        All<TextBox>(editor).First().Text="수정한 합성 프로젝트";
        var save=All<Button>(editor).Single(b=>Equals(b.Content,"저장"));
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(editor);
        check(editor.IsVisible&&Directory.EnumerateFiles(service.DraftDirectory,"*.draft.json").Any()&&All<TextBox>(editor).First().Text=="수정한 합성 프로젝트","failed form keeps input and disk draft");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));check(!editor.IsVisible&&!Directory.EnumerateFiles(service.DraftDirectory,"*.draft.json").Any(),"retry closes saved form and clears disk draft");
        var proc=new ProcessManagement(service);proc.Show();Layout(proc);check(All<DataGrid>(proc).Single().Items.Count==2,"selected project has two process rows");Capture(proc,"03-process-list");
        All<TabControl>(proc).Single().SelectedIndex=1;Capture(proc,"05-schedule");check(All<TextBlock>(proc).Any(t=>t.Text.Contains("계측 자료 분석")),"timeline shows process periods");proc.Close();
        var create=new WorkEntryDialog(service,new(WorkKind.Process,WorkAction.Create,"new","project","","","2026-11-28","2026-12-15"),_=>Task.CompletedTask,_=>"실패");
        create.Show();Capture(create,"04-process-add");create.Close();
        using var ws=new Fixture();
        var manage=new ProjectManagement(service);
        manage.Saved+=()=>ws.ManagedTitle=service.Project.Title;
        manage.Show();Layout(manage);
        manage.Dispatcher.BeginInvoke(new Action(()=>{
            var dialog=manage.OwnedWindows.OfType<WorkEntryDialog>().Single();Layout(dialog);
            All<TextBox>(dialog).First().Text="수정한 합성 프로젝트";
            All<Button>(dialog).Single(b=>Equals(b.Content,"저장")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }),DispatcherPriority.ApplicationIdle);
        All<Button>(manage).Single(b=>Equals(b.Content,"수정")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(manage);check(ws.ManagedTitle=="수정한 합성 프로젝트","management commits the selected row and publishes the dashboard change");manage.Close();
        var overview=new ProjectOverview(ws,new ProcessSection(()=>{}));
        var dashboard=new Window{Content=overview,Width=950,Height=520};dashboard.Show();Layout(dashboard);Capture(dashboard,"06-dashboard-updated");
        check(All<TextBlock>(overview).Any(t=>t.Text==ws.ManagedTitle)&&All<TextBlock>(overview).Any(t=>t.Text.Contains("완료 공정 1 / 1")),"dashboard renders changed title, completion count and schedule");dashboard.Close();
        Directory.Delete(service.DraftDirectory,true);
    }
}
