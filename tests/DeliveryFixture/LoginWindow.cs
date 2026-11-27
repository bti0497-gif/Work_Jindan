using System.IO;
using System.Windows;
using System.Windows.Threading;
using Jindan.Startup;
using Jindan.Fluent.Shared;

namespace Jindan.Fluent.Login;

// In the disposable install only. The real shell never receives credentials or an authenticated session.
public sealed class LoginModule : IStartupUiModule
{
#if BROKEN_MODULE_HEALTH
    public LoginModule() => throw new InvalidOperationException("Synthetic startup failure");
#endif
    public string Id => "login";
    public Window CreateWindow(IStartupServer server, StartupUiContext context)
    {
        var root = Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS") ?? throw new InvalidOperationException();
        var window = new FixtureDialog(context) { Width=160,Height=70,ShowInTaskbar=false,Title="배포 회귀 시험" };
        var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
        window.Loaded += (_,_) => {
            File.WriteAllText(Path.Combine(root,"fixture-open"), typeof(LoginModule).Assembly.GetName().Version!.ToString());
            timer.Start();
        };
        timer.Tick += (_,_) => { if (File.Exists(Path.Combine(root,"fixture-close"))) {timer.Stop();context.ExitRequested=true;window.Close();} };
        return window;
    }
}

internal sealed class FixtureDialog(StartupUiContext context) : StartupDialog(context) { }
