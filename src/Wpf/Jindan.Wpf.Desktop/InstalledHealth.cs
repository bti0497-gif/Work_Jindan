using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Jindan.Fluent.Desktop;

internal static class InstalledHealth
{
    internal static void Check(string installation)
    {
        var loader = new StartupModuleLoader(AppContext.BaseDirectory);
        loader.Get("login");
        loader.Get("projects");
        var modules = Path.Combine(installation,"modules");
        AssemblyName.GetAssemblyName(Path.Combine(modules,"report-studio","ReportStudio.App.dll"));
        var worker = Path.Combine(modules,"engine-worker");
        if (!File.Exists(Path.Combine(worker,"src","Jindan.Report.Worker","worker.mjs"))) throw new InvalidDataException();
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(worker,"runtime","node.exe")) {
            UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=worker,
            ArgumentList = { "--input-type=module", "-e",
                "await Promise.all([import('@rhwp/core'),import('@napi-rs/canvas'),import('pdfjs-dist/legacy/build/pdf.mjs'),import('@tesseract.js-data/kor')]);" }
        }) ?? throw new IOException();
        if (!process.WaitForExit(15000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(); }
        if (process.ExitCode != 0) throw new InvalidDataException();
    }
}
