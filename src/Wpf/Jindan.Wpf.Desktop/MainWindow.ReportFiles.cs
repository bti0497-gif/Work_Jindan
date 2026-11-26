using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Jindan.Startup;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

public partial class MainWindow
{
    private string ReportFolderPreference(string actor, string project)
    {
        var serverId = (server as IProjectFileServer)?.CurrentServerId ?? "";
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serverId + "\0" + actor + "\0" + project)));
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(context.PreferencesPath))!, "report-folders", key + ".txt");
    }

    private async void ChooseReportFolder(object sender, RoutedEventArgs e)
    {
        if (!server.IsAuthenticated || server.Member is not { } member || context.SelectedProject is not { } project) return;
        var dialog = new OpenFolderDialog { Title = $"{project.Name} · 완료 보고서를 받을 폴더 (로컬 또는 동기화된 드라이브)" };
        if (dialog.ShowDialog(this) != true) return;
        var file = ReportFolderPreference(member.Id, project.Id);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(temp, dialog.FolderName);
            File.Move(temp, file, overwrite: true);
            MessageBox.Show(this, "프로젝트 완료본을 받을 폴더를 지정했습니다.", "파일관리");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { DiagnosticLog.Caught("host", ex); MessageBox.Show(this, "프로젝트 폴더 설정을 저장할 수 없습니다.", "파일관리"); }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DiagnosticLog.Caught("host", ex); }
        }
    }

    private void OpenReportFolder(object sender, RoutedEventArgs e)
    {
        if (!server.IsAuthenticated || server.Member is not { } member || context.SelectedProject is not { } project) return;
        try
        {
            var file = ReportFolderPreference(member.Id, project.Id);
            var path = File.Exists(file) ? File.ReadAllText(file) : "";
            if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { path } })?.Dispose();
            else MessageBox.Show(this, "먼저 이 프로젝트의 보고서 저장 폴더를 지정하세요.", "파일관리");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { DiagnosticLog.Caught("host", ex); MessageBox.Show(this, "보고서 저장 폴더를 열지 못했습니다.", "파일관리"); }
    }

    private Task<StudioHost> StartReportWithFilesAsync(string runtime, string entry, StudioContext session, Func<bool> authorized, CancellationToken ct)
    {
        var preference = ReportFolderPreference(session.UserId, session.ProjectId);
        // Previously installed launch libraries continue to open the studio in local-save mode.
        var method = typeof(StudioHost).Assembly.GetType("ReportStudio.Launch.StudioProjectFiles")?.GetMethod("StartAsync");
        if (!File.Exists(preference) || method == null) return StudioHost.StartAsync(runtime, entry, session, authorized, ct);
        async Task<string> Resolve(CancellationToken request)
        {
            if (!authorized() || !(await server.ListProjectsAsync(request)).Any(p => p.Id == session.ProjectId) || !authorized())
                throw new UnauthorizedAccessException();
            return await File.ReadAllTextAsync(preference, request);
        }
        var start = method.CreateDelegate<Func<string, string, StudioContext, Func<bool>, Func<CancellationToken, Task<string>>, CancellationToken, Task<StudioHost>>>();
        return start(runtime, entry, session, authorized, Resolve, ct);
    }
}
