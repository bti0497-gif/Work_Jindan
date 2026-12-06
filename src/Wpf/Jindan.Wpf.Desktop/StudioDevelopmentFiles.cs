using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using ReportStudio.Contracts;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

internal sealed record StudioDevelopmentFiles(string Root, string Node, string Entry)
{
    internal string SessionsDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Deojon", "Jindan", "studio-development-sessions");

    internal static StudioDevelopmentFiles? Read(string? installation)
    {
        if (installation != null) return null;
        var metadata = typeof(StudioDevelopmentFiles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        var root = metadata.SingleOrDefault(item => item.Key == "StudioDevelopmentRoot")?.Value;
        if (string.IsNullOrEmpty(root)) return null;
        var node = metadata.SingleOrDefault(item => item.Key == "StudioDevelopmentNode")?.Value;
        var app = metadata.SingleOrDefault(item => item.Key == "StudioDevelopmentAppDirectory")?.Value;
        if (!Path.IsPathFullyQualified(root) || node == null || !Path.IsPathFullyQualified(node) ||
            app == null || !Path.IsPathFullyQualified(app))
            throw new InvalidDataException("The Studio Debug checkout, build directory and Node executable require absolute paths.");
        var entry = Path.Combine(app, "ReportStudio.App.dll");
        if (!File.Exists(entry) || !File.Exists(node) ||
            !File.Exists(Path.Combine(root, "src", "Jindan.Report.Worker", "worker.mjs")))
            throw new FileNotFoundException("The selected Studio Debug build or runtime is missing.");
        VerifySameBuild(typeof(StudioHost).Assembly.Location, app);
        VerifySameBuild(typeof(AiRequest).Assembly.Location, app);
        return new(root, node, entry);
    }

    private static void VerifySameBuild(string hostAssembly, string app)
    {
        using var host = File.OpenRead(hostAssembly);
        using var studio = File.OpenRead(Path.Combine(app, Path.GetFileName(hostAssembly)));
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(host), SHA256.HashData(studio)))
            throw new InvalidDataException("The Studio Debug connection assemblies have changed. Rebuild the diagnostic app.");
    }
}
