using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.ComponentModel;
using System.Windows;
using Jindan.Startup;
using Jindan.Fluent.Shared;

namespace Jindan.Fluent.Desktop;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    readonly IStartupServer server;
    readonly StartupUiContext context;
    readonly StartupModuleLoader modules;
    bool starting;
    public ProjectChoice? CurrentProject => context.SelectedProject;
    void SetWorkspaceTitle(ProjectChoice? project = null)
    {
        var app = server is IStudioLocalDevelopmentSignIn ? "개발 로그인 모드" : "더죤환경기술";
        AppTitle.Title = Title = project is null
            ? (server is IStudioLocalDevelopmentSignIn ? app : "더죤환경기술(주) · 기술진단팀")
            : $"{app} · {project.Name}";
    }
    public MainWindow(IStartupServer server, StartupUiContext context, StartupModuleLoader modules)
    {
        this.server = server; this.context = context; this.modules = modules;
        InitializeComponent(); Icon = Branding.Icon;
        Loaded += MaximizeOnFirstLoad;
        ContentRendered += StartOnce;
        if (App.Installation is { } root)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) => UpdateNotice.Visibility = System.IO.File.Exists(System.IO.Path.Combine(root,".delivery","pending.json")) ? Visibility.Visible : Visibility.Collapsed;
            timer.Start();
            Closed += (_, _) => timer.Stop();
        }
    }
    void MaximizeOnFirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= MaximizeOnFirstLoad;
        // Apply after the native window/chrome exists; subsequent restore/resize
        // is user controlled and must not trigger a forced maximize loop.
        WindowState = WindowState.Maximized;
    }
    void StartOnce(object? sender, EventArgs e) { ContentRendered -= StartOnce; RunStartup(); }
    void RunStartup(bool projectOnly = false)
    {
        if (starting) return;
        CloseReportStudio();
        starting = true; MainMenu.IsEnabled = false; ClearWorkspace(); context.SelectedProject = null; context.ProjectFile = null;
        SetWorkspaceTitle();
        try
        {
            while (!context.ExitRequested)
            {
                if (!projectOnly || !server.IsAuthenticated || context.LoginRequired)
                {
                    server.Disconnect(); context.LoginRequired = false;
                    var login = modules.Get("login").CreateWindow(server, context); login.Owner = this; context.Trace("login.window", "success");
                    if (login.ShowDialog() != true || !server.IsAuthenticated) { context.ExitRequested = true; break; }
                }
                var picker = modules.Get("projects").CreateWindow(server, context); picker.Owner = this; context.Trace("project.window", "success");
                if (picker.ShowDialog() != true) { context.ExitRequested = true; break; }
                if (context.LoginRequired) { server.ForgetDriveGrant(); projectOnly = false; continue; }
                if (context.SelectedProject is null || !server.IsAuthenticated) { projectOnly = false; continue; }
                MainMenu.IsEnabled = true;
                SetWorkspaceTitle(context.SelectedProject);
                OpenProjectWorkspace();
                return;
            }
            Close();
        }
        catch (System.Exception caughtFailure)
        {
            DiagnosticLog.Caught("host", caughtFailure);
            context.Trace("app.failure", "failure"); server.Disconnect();
            MessageBox.Show(this, "로그인·프로젝트 화면을 불러오지 못했습니다. 프로그램 파일을 확인해 주세요.", "시작 오류", MessageBoxButton.OK, MessageBoxImage.Error);
            context.ExitRequested = true; Close();
        }
        finally { starting = false; }
    }
    async void ChooseProject(object sender, RoutedEventArgs e)
    {
        if (starting) return;
        if (!server.IsAuthenticated || context.SelectedProject is null) { RunStartup(); return; }
        // Keep the current workspace until the user successfully opens another project.
        var selection = new StartupUiContext(context.PreferencesPath, context.Trace)
        {
            CanCancelProjectSelection = true, SelectedProject = context.SelectedProject, ProjectFile = context.ProjectFile,
            ConfirmExit = context.ConfirmExit
        };
        bool loginRequired = false;
        starting = true;
        try
        {
            var picker = modules.Get("projects").CreateWindow(server, selection); picker.Owner = this;
            context.Trace("project.window", "success");
            var accepted = picker.ShowDialog() == true;
            loginRequired = selection.LoginRequired || !server.IsAuthenticated;
            if (accepted && !loginRequired && selection.SelectedProject is { } project &&
                (project.Id == context.SelectedProject?.Id || ConfirmCloseReportStudio("다른 프로젝트를 열려면")))
            {
                if(explorer!=null && !await explorer.FinishEditingAsync())return;
                if (project.Id != context.SelectedProject?.Id) CloseReportStudio();
                context.SelectedProject = project; context.ProjectFile = selection.ProjectFile; OpenProjectWorkspace();
                SetWorkspaceTitle(project);
            }
        }
        catch (System.Exception caughtFailure)
        {
            DiagnosticLog.Caught("host", caughtFailure);
            context.Trace("app.failure", "failure");
            MessageBox.Show(this, "프로젝트 열기 창을 열지 못했습니다. 현재 프로젝트는 유지됩니다.", "프로젝트 열기", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { starting = false; }
        if (loginRequired) RunStartup();
    }
    async void Logout(object sender, RoutedEventArgs e) { if (ConfirmCloseReportStudio("로그아웃하려면") && (explorer==null || await explorer.FinishEditingAsync())) { server.ForgetDriveGrant(); RunStartup(); } }
    bool awaitingStudioExit,checkingFileEdits,fileEditsFinished;
    async Task FinishFileEdits(){
        await System.Windows.Threading.Dispatcher.Yield();
        try{fileEditsFinished=explorer==null || await explorer.FinishEditingAsync();}
        finally{checkingFileEdits=false;}
        if(fileEditsFinished)Close();
    }
    async Task FinishCloseAsync(Task studioExit)
    {
        try { await studioExit.WaitAsync(TimeSpan.FromSeconds(12)); }
        catch (TimeoutException error) { DiagnosticLog.Caught("host",error); }
        awaitingStudioExit=false;
        Close();
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        // One question is enough: the studio warning already asks whether to exit.
        if (awaitingStudioExit || checkingFileEdits) { e.Cancel=true; base.OnClosing(e); return; }
        var transferring=explorer?.HasPendingTransfers==true;
        if (!fileEditsFinished && transferring && MessageBox.Show(this,"진행 중인 파일 전송을 취소하고 종료할까요?","파일 관리",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) { e.Cancel=true; base.OnClosing(e); return; }
        if (!fileEditsFinished && !context.ExitRequested && !(reportStudio != null ? ConfirmCloseReportStudio("본앱을 종료하려면") : transferring || context.ConfirmExit(this))) e.Cancel = true;
        if(!e.Cancel && !fileEditsFinished && explorer?.HasEditingFiles==true){e.Cancel=true;checkingFileEdits=true;_=FinishFileEdits();}
        if (!e.Cancel)
        {
            var pending = context.ExitRequested ? null : studioSessions.Current?.Closed;
            context.ExitRequested = true;
            CloseReportStudio();
            if (pending is { IsCompleted:false })
            {
                awaitingStudioExit=true; e.Cancel=true;
                _=FinishCloseAsync(pending);
            }
            else { ClearWorkspace(); server.Disconnect(); }
        }
        base.OnClosing(e);
    }
}
