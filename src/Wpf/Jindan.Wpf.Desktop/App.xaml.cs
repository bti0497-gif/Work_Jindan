using System.IO;
using Jindan.Contracts;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Jindan.Infrastructure;
using Jindan.Infrastructure.Cloud;
using Jindan.Startup;
using Jindan.Startup.Server;
using Jindan.Fluent.Shared;

namespace Jindan.Fluent.Desktop;

public partial class App : Application
{
    internal static string? Installation
    {
        get
        {
            var host = new DirectoryInfo(AppContext.BaseDirectory);
            return host.Name == "host" && host.Parent?.Name == "modules" ? host.Parent.Parent?.FullName : null;
        }
    }
    private Jindan.Update.ApplicationLease? installationLease;
    IStartupServer? server;
    private readonly CancellationTokenSource uploads = new();
    protected override void OnStartup(StartupEventArgs e)
    {
        DiagnosticLog.Start();
        DispatcherUnhandledException += (_, args) =>
        {
            DiagnosticLog.Unhandled("Dispatcher", args.Exception, true);
            if (args.Exception is OutOfMemoryException || Dispatcher.HasShutdownStarted) return;
            args.Handled = true;
            MessageBox.Show("작업 중 오류가 발생하여 프로그램을 종료합니다. 진단 로그에서 원인을 확인할 수 있습니다.", "기술진단팀");
            Shutdown(2);
        };
        AppDomain.CurrentDomain.UnhandledException += (_,a) => {if(a.ExceptionObject is Exception ex) DiagnosticLog.Unhandled("AppDomain",ex,a.IsTerminating);};
        TaskScheduler.UnobservedTaskException += (_,a)=>DiagnosticLog.Unhandled("TaskScheduler",a.Exception,false);
        if (Installation is { } installed)
        {
            if (e.Args.SequenceEqual(new[] {"--release-health"}))
            {
                try { InstalledHealth.Check(installed); Shutdown(0); }
                catch (Exception error) { DiagnosticLog.Caught("host",error); Shutdown(2); }
                return;
            }
            try { installationLease = Jindan.Update.ApplicationLease.Acquire(installed); }
            catch(Exception error) { DiagnosticLog.Caught("host",error); Shutdown(2); return; }
        }
        base.OnStartup(e);
        Diagnostic71? diagnostic = null;
        try
        {
            server = StudioLocalDevelopmentLogin.Open(Installation, e.Args);
            var profile = server is IStudioLocalDevelopmentSignIn ? "Wpf-StudioDevelopment" : "Wpf";
            var data = DiagnosticLog.TestRoot is { } testRoot
                ? Path.Combine(testRoot, server is null ? "wpf-profile" : profile) :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deojon", "Jindan", profile);
            diagnostic = new Diagnostic71(Path.Combine(DiagnosticLog.TestRoot ?? data, "diagnostics"));
            diagnostic.Write("app.start", "start");
            if (server is null)
            {
                _ = Task.Run(()=>DiagnosticDriveUploader.RunAsync(Installation ?? AppContext.BaseDirectory,DiagnosticLog.DirectoryPath,uploads.Token));
                using var settingsStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("server-public.json")!;
                var settings = JsonSerializer.Deserialize<ServerSettings75>(settingsStream) ?? throw new InvalidDataException();
                server = new FirebaseStartupServer(new CloudReadService71(diagnostic), settings);
            }
            Branding.ApplyAccent();
            var context = new StartupUiContext(Path.Combine(data, "login-id.json"), (operation, phase, count) => diagnostic.Write(operation, phase, items: count));
            var shell = new MainWindow(server, context, new StartupModuleLoader(AppContext.BaseDirectory));
            MainWindow = shell; shell.Show();
        }
        catch (System.Exception caughtFailure)
        {
            DiagnosticLog.Caught("host", caughtFailure);
            diagnostic?.Write("app.failure", "failure");
            MessageBox.Show("시작 화면을 불러오지 못했습니다. 프로그램 파일과 진단 로그를 확인해 주세요.", "기술진단팀", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
        }
    }
    protected override void OnExit(ExitEventArgs e) { uploads.Cancel(); server?.Dispose(); installationLease?.Dispose(); DiagnosticLog.Close(); base.OnExit(e); }
}
