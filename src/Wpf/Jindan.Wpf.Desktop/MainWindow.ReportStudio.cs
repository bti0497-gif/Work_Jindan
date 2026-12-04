using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.IO;
using System.Windows;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

public partial class MainWindow
{
    ReportSourceBridge? sources;
    Jindan.Contracts.Drive.DriveEntry? startingSource;
    async void OpenReportSource(Jindan.Contracts.Drive.DriveEntry file){
        if(sources!=null && studioLaunch!=null){
            try{await sources.Stage([file],studioLaunch.Token);}
            catch(Exception error){DiagnosticLog.Caught("host",error);MessageBox.Show(this,"원본을 전달하지 못했습니다. 연결 상태와 512MB 제한을 확인하세요.","보고서 스튜디오");}
        }else if(studioLaunch==null && reportStudio==null){
            startingSource=file;try{OpenReportStudio(this,new RoutedEventArgs());}finally{startingSource=null;}
        }else MessageBox.Show(this,"스튜디오가 준비된 후 다시 선택하세요.","보고서 스튜디오");
    }
    private StudioHost? reportStudio;
    private TaskCompletionSource? studioClosed;
    private CancellationTokenSource? studioLaunch;
    private const string BasicMode = "구독을 연결하지 않으면 AI 에이전트는 사용할 수 없습니다. PDF 분석, 한글 재현, 수동 편집은 계속 사용할 수 있습니다.";

    private CancellationTokenSource? subscriptionDialog;
    private async void ConnectAiSubscription(object sender, RoutedEventArgs e)
    {
        if (subscriptionDialog != null || !server.IsAuthenticated || server.Member is not { } member) return;
        using var operation = new CancellationTokenSource();
        subscriptionDialog = operation;
        try
        {
            await SubscriptionWindow.ConnectAsync(this,new CodexReportEditAgent(member.Id, StudioDevelopmentCodex.Read(App.Installation)),operation.Token,showConnected:true);
        }
        catch (OperationCanceledException caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); }
        catch (Exception caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); MessageBox.Show(this, "구독 연결을 확인하지 못했습니다. " + BasicMode, "내 AI 구독"); }
        finally { if (subscriptionDialog == operation) subscriptionDialog = null; }
    }

    private async void OpenReportStudio(object sender, RoutedEventArgs e)
    {
        if (starting || studioLaunch != null || reportStudio != null || !server.IsAuthenticated ||
            server.Member is not { } member || context.SelectedProject is not { } project) return;
        var first=startingSource;
        using var launch = new CancellationTokenSource(); studioLaunch = launch; ReportStudioMenu.IsEnabled = false;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        studioClosed = closed;
        StudioHost? owned = null;
        bool reopen = false;
        try
        {
            // Recheck server-visible projects before granting a new local studio session.
            var projects = await server.ListProjectsAsync(launch.Token);
            if (!projects.Any(item => item.Id == project.Id)) throw new UnauthorizedAccessException("Project access is no longer available.");
            var installed = App.Installation;
            var development = StudioDevelopmentFiles.Read(installed);
            var root = installed ?? FindReportRepository();
            var runtime = installed == null ? Path.Combine(root,".tools","dotnet","dotnet.exe") :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet","dotnet.exe");
            var package = development?.Root ?? (installed == null ? Path.Combine(AppContext.BaseDirectory,"report-studio") : Path.Combine(installed,"modules","engine-worker"));
            var node = development?.Node ?? Path.Combine(package,"runtime","node.exe");
            var userWork = development?.SessionsDirectory ?? (installed == null ? Path.Combine(root,"artifacts","report-studio") :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan","studio-sessions"));
            var data = Path.Combine(userWork, "run-"+DiagnosticLog.RunId.ToString("N"), Guid.NewGuid().ToString("N"));
            var entry = development?.Entry ?? (installed == null ? Path.Combine(package,"app","ReportStudio.App.dll") :
                Path.Combine(installed,"modules","report-studio","ReportStudio.App.dll"));
            bool Authorized() => !launch.IsCancellationRequested && !context.ExitRequested && server.IsAuthenticated &&
                server.Member?.Id == member.Id && context.SelectedProject?.Id == project.Id;
            var agent = new CodexReportEditAgent(member.Id, StudioDevelopmentCodex.Read(installed));
            if (!Authorized()) return;
            var bridge=workspace==null?null:new ReportSourceBridge(data,workspace,Authorized);
            bridge?.Prepare();
            if(first!=null && bridge!=null)await bridge.Stage([first],launch.Token);
            owned = await StartReportWithFilesAsync(runtime, entry,
                new StudioContext(member.Id, project.Id, project.Name, package, node, data), Authorized, launch.Token);
            reportStudio = owned;sources=bridge;
            if (!Authorized()) { owned.Dispose(); return; }
            // The studio runs beside the main window; the host stays usable while it is open.
            context.Trace("studio.open", "success");
            using var aiLifetime = CancellationTokenSource.CreateLinkedTokenSource(launch.Token);
            var agentService = ReportAiBridge.ServeAsync(owned.ProcessId, Authorized, agent, aiLifetime.Token);
            var aiV2 = StudioAiHost.ServeAsync(owned.ProcessId, Authorized, new CodexRunner(agent), aiLifetime.Token);
            var importService=bridge?.Serve(owned.ProcessId,token=>Jindan.Modules.Files.ReportDrivePicker.Pick(this,workspace!,token),aiLifetime.Token)??Task.CompletedTask;
            try { await owned.WaitForExitAsync(); }
            finally { await aiLifetime.CancelAsync(); await Task.WhenAll(agentService,aiV2,importService); }
            var reason = launch.IsCancellationRequested || context.ExitRequested ? "hostRequested" : owned.ExitCode switch
            {
                0 => "userClosedWindow", 22 => "hostRequested", 20 => "parentPipeClosed", 21 => "sessionCancelled", 2 => "unhandledException", _ => "processTerminated"
            };
            var unexpected = reason is not ("userClosedWindow" or "hostRequested");
            Jindan.Contracts.DiagnosticLog.Write("report-studio","process.exit",unexpected?"failure":"info",ctx:new(){
                ["kind"]="Studio",["processExitCode"]=owned.ExitCode,["reason"]=reason,["initiator"]=reason switch { "userClosedWindow"=>"user", "hostRequested"=>"host", "unhandledException"=>"studio", _=>"unknown" },["memoryBytes"]=Environment.WorkingSet});
            if (unexpected && Authorized())
                reopen = MessageBox.Show(this, "보고서 스튜디오가 예기치 않게 닫혔습니다. 다시 여시겠습니까?",
                    "보고서 스튜디오",MessageBoxButton.YesNo,MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }
        catch (OperationCanceledException caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); }
        catch (Exception caughtFailure) when (launch.IsCancellationRequested) { DiagnosticLog.Caught("host", caughtFailure); }
        catch (System.Exception caughtFailure)
        {
            DiagnosticLog.Caught("host", caughtFailure);
            context.Trace("studio.open", "failure");
            if (!context.ExitRequested)
            {
                Show();
                MessageBox.Show(this, "보고서 스튜디오를 열지 못했습니다. 개발 빌드와 문서 엔진 실행 환경을 확인해 주세요.", "보고서 스튜디오", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            sources=null;owned?.Dispose(); if (ReferenceEquals(reportStudio, owned)) reportStudio = null;
            if (ReferenceEquals(studioLaunch, launch)) studioLaunch = null;
            if (ReferenceEquals(studioClosed,closed)) studioClosed=null;
            closed.TrySetResult();
            ReportStudioMenu.IsEnabled = true;
            if (!context.ExitRequested) Show();
        }
        if (reopen && !context.ExitRequested) OpenReportStudio(sender,e);
    }
    // Ask before an action in the main window would end an open studio session.
    private bool ConfirmCloseReportStudio(string action) => reportStudio == null ||
        MessageBox.Show(this, $"보고서 스튜디오가 열려 있습니다. {action} 스튜디오를 닫아야 합니다.\n\n" +
            "스튜디오에서 저장하지 않은 편집은 마지막 자동 복구 지점까지만 남습니다. 계속하시겠습니까?",
            "보고서 스튜디오", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    private static string FindReportRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Jindan.Wpf.slnx")) &&
                File.Exists(Path.Combine(directory.FullName, "global.json"))) return directory.FullName;
        throw new DirectoryNotFoundException("Report engine development checkout is missing.");
    }
    // Revocation is sent by the owning heartbeat. The launch continuation records
    // the child's exit code before it disposes the process handle.
    private void CloseReportStudio() { subscriptionDialog?.Cancel(); studioLaunch?.Cancel(); }
}
