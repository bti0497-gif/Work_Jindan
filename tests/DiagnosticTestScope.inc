using System.Runtime.CompilerServices;
using System.IO;
internal static class DiagnosticTestScope
{
    internal static Action Verify { get; private set; } = () => { };
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS") == null)
            Environment.SetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS", Directory.CreateTempSubdirectory("jindan-test-").FullName);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folders = new[] { Path.Combine(appData,"Deojon","Jindan","diagnostics"), Path.Combine(appData,"ReportStudio","logs"), Path.Combine(appData,"Deojon","Jindan","Wpf","diagnostics") };
        string[] Snapshot() => folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })).Order()
            .Select(p => p + ":" + new FileInfo(p).Length + ":" + File.GetLastWriteTimeUtc(p).Ticks).ToArray();
        var before = Snapshot();
        Verify = () => {
            if (!before.SequenceEqual(Snapshot())) {
                Console.Error.WriteLine("Operating diagnostic files changed during an isolated test.");
                throw new InvalidOperationException("Diagnostic test isolation failed.");
            }
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Verify(); } catch (InvalidOperationException) { Environment.ExitCode = 1; } };
    }
}
