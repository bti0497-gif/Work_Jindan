using System.IO;

namespace Jindan.Contracts;

// Only a test process tree inherits the witness path. Capture attempted writes at the
// destination, before rotation, retention or the first write, including swallowed failures.
public static class DiagnosticWriteBoundary
{
    public static void Check(string path)
    {
        var witness = Environment.GetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS");
        if (string.IsNullOrEmpty(witness)) return;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach (var suffix in new[] { @"Deojon\Jindan\diagnostics", @"ReportStudio\logs", @"Deojon\Jindan\Wpf\diagnostics" })
        {
            var root = Path.Combine(local,suffix);
            if (!full.Equals(root,StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) continue;
            File.WriteAllText(witness+"."+Environment.ProcessId,"diagnostic write");
            throw new IOException("An isolated test attempted to write operational diagnostics.");
        }
    }
}
