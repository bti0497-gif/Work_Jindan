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
        var witness = Environment.GetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS");
        if (string.IsNullOrEmpty(witness))
        {
            witness = Path.Combine(Directory.CreateTempSubdirectory("jindan-write-audit-").FullName,"attempt");
            Environment.SetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS",witness);
        }
        Verify = () => {
            if (Directory.EnumerateFiles(Path.GetDirectoryName(witness)!,Path.GetFileName(witness)+".*").Any())
                throw new InvalidOperationException("The test process tree attempted to write operational diagnostics.");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Verify(); } catch (InvalidOperationException) { Environment.ExitCode = 1; } };
    }
}
