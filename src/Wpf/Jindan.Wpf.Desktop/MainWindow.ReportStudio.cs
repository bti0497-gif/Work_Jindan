using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.IO;
using System.Windows;
using ReportStudio.Launch;
using Jindan.Startup;
using Jindan.Contracts.Drive;

namespace Jindan.Fluent.Desktop;

public partial class MainWindow
{
    ReportSourceBridge? sources;
    async void OpenReportSource(DriveEntry file){
        if(sources!=null && studioSessions.Current is {} session){
            try{await sources.Stage([file],session.Token);}
            catch(Exception error){DiagnosticLog.Caught("host",error);MessageBox.Show(this,"원본을 전달하지 못했습니다. 연결 상태와 512MB 제한을 확인하세요.","보고서 스튜디오");}
        }else if(studioSessions.Current==null){
            await OpenReportStudioAsync(file);
        }else MessageBox.Show(this,"스튜디오가 준비된 후 다시 선택하세요.","보고서 스튜디오");
    }
    private readonly ReportStudioSessions studioSessions = new();
    private StudioHost? reportStudio => studioSessions.Current?.Host;
    private bool studioSignIn;
    private const string BasicMode = "구독을 연결하지 않으면 AI 에이전트는 사용할 수 없습니다. PDF 분석, 한글 재현, 수동 편집은 계속 사용할 수 있습니다.";

    private CancellationTokenSource? subscriptionDialog;
    private async void ConnectAiSubscription(object sender, RoutedEventArgs e)
    {
        if (subscriptionDialog != null || !server.IsAuthenticated || server.Member is not { } member) return;
        using var operation = new CancellationTokenSource();
        subscriptionDialog = operation;
        try
        {
            await SubscriptionWindow.ConnectAsync(this, ReportAgent(member), operation.Token, showConnected: true);
        }
        catch (OperationCanceledException caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); }
        catch (Exception caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); MessageBox.Show(this, "구독 연결을 확인하지 못했습니다. " + BasicMode, "내 AI 구독"); }
        finally { if (subscriptionDialog == operation) subscriptionDialog = null; }
    }

    private async void OpenReportStudio(object sender, RoutedEventArgs e) => await OpenReportStudioAsync();

    private CodexReportEditAgent ReportAgent(StartupMember member) =>
        new(member.Id, StudioDevelopmentCodex.Read(App.Installation, server is IStudioLocalDevelopmentSignIn));

    private async Task OpenReportStudioAsync(DriveEntry? first = null)
    {
        DiagnosticLog.Write("host", "studio.open", "start");
        if (starting || studioSignIn || studioSessions.Current != null || context.ExitRequested)
        {
            DiagnosticLog.Write("host", "studio.open", "cancelled", "CANCELLED");
            return;
        }
        bool reopen = false;
        try
        {
            if (!server.IsAuthenticated)
            {
                DiagnosticLog.Write("host", "studio.open", "failure", "CLOUD_SIGN_IN_REQUIRED");
                studioSignIn = true;
                try
                {
                    if (MessageBox.Show(this, "본앱 로그인 세션이 만료되었습니다. 보고서 스튜디오를 열려면 다시 로그인해 주세요.",
                        "보고서 스튜디오", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK ||
                        explorer != null && !await explorer.FinishEditingAsync()) return;
                    RunStartup();
                    if (first != null && !context.ExitRequested)
                    {
                        MessageBox.Show(this, "?? ???????. ?????? ??? ?? ??? ?? ??? ???.", "??? ????");
                        return;
                    }
                }
                finally { studioSignIn = false; }
            }
            if (context.ExitRequested || !server.IsAuthenticated || server.Member is not { } member) return;
            if (context.SelectedProject is not { } project)
            {
                DiagnosticLog.Write("host", "studio.open", "failure", "PROJECT_NOT_AVAILABLE");
                return;
            }
            ReportStudioMenu.IsEnabled = false;
            await studioSessions.RunAsync(async session => reopen = await RunReportStudioAsync(session, member, project, first));
        }
        catch (OperationCanceledException caughtFailure)
        {
            DiagnosticLog.Write("host", "studio.open", "cancelled", "CANCELLED", caughtFailure);
        }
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
            ReportStudioMenu.IsEnabled = true;
        }
        if (reopen && !context.ExitRequested) await OpenReportStudioAsync();
    }
    private async Task<bool> RunReportStudioAsync(ReportStudioSessions.Session session, StartupMember member,
        ProjectChoice project, DriveEntry? first)
    {
        var token = session.Token;
        string? revocationCode = null;
        // Recheck server-visible projects before granting a new local studio session.
        var projects = await server.ListProjectsAsync(token);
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
        bool Authorized()
        {
            var code = token.IsCancellationRequested || context.ExitRequested ? "CANCELLED" :
                !server.IsAuthenticated ? "CLOUD_SIGN_IN_REQUIRED" :
                !ReferenceEquals(server.Member, member) || context.SelectedProject?.Id != project.Id ? "PROJECT_NOT_AVAILABLE" : null;
            if (code == null) return true;
            Interlocked.CompareExchange(ref revocationCode, code, null);
            return false;
        }
        var agent = ReportAgent(member);
        if (!Authorized()) throw new OperationCanceledException();
        var bridge=workspace==null?null:new ReportSourceBridge(data,workspace,Authorized);
        bridge?.Prepare();
        if(first!=null && bridge!=null)await bridge.Stage([first],token);
        var owned = await StartReportWithFilesAsync(runtime, entry,
            new StudioContext(member.Id, project.Id, project.Name, package, node, data), Authorized, token);
        session.Host = owned;
        sources = bridge;
        // The studio runs beside the main window; the host stays usable while it is open.
        context.Trace("studio.open", "success");
        var aiLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var warmup = development == null ? Task.CompletedTask : Task.Run(() => agent.WarmDevelopmentCliAsync(aiLifetime.Token));
        var agentService = ReportAiBridge.ServeAsync(owned.ProcessId, Authorized, agent, aiLifetime.Token);
        var aiV2 = StudioAiHost.ServeAsync(owned.ProcessId, Authorized, new CodexRunner(agent), aiLifetime.Token);
        var importService=bridge?.Serve(owned.ProcessId,token=>Jindan.Modules.Files.ReportDrivePicker.Pick(this,workspace!,token),aiLifetime.Token)??Task.CompletedTask;
        try { await owned.WaitForExitAsync(); }
        finally
        {
            sources = null;
            await ReportStudioSessions.StopServicesAsync(aiLifetime, agentService, aiV2, importService, warmup);
        }
        var reason = owned.ExitCode switch
        {
            0 => "userClosedWindow", 22 => "hostRequested", 20 => "parentPipeClosed", 21 => "sessionCancelled", 2 => "unhandledException", _ => "processTerminated"
        };
        var unexpected = reason is not ("userClosedWindow" or "hostRequested");
        DiagnosticLog.Write("report-studio","process.exit",unexpected?"failure":"info",
            code: reason == "hostRequested" ? revocationCode : null, ctx:new(){
            ["kind"]="Studio",["processExitCode"]=owned.ExitCode,["reason"]=reason,["initiator"]=reason switch { "userClosedWindow"=>"user", "hostRequested"=>"host", "unhandledException"=>"studio", _=>"unknown" },["memoryBytes"]=Environment.WorkingSet});
        return unexpected && Authorized() && MessageBox.Show(this, "보고서 스튜디오가 예기치 않게 닫혔습니다. 다시 여시겠습니까?",
                "보고서 스튜디오",MessageBoxButton.YesNo,MessageBoxImage.Warning) == MessageBoxResult.Yes;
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
    private void CloseReportStudio() { subscriptionDialog?.Cancel(); studioSessions.Current?.Cancel(); }
}
