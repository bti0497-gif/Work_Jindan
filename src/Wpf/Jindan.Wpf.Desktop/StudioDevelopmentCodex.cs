using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Jindan.Fluent.Desktop;

internal sealed record StudioDevelopmentCodex(string Executable)
{
    // Official @openai/codex 0.173.0 Windows x64 binary, tested with the embedded model and policy.
    internal const string Version = "codex-cli 0.173.0";
    private const string ExecutableSha256 = "CA2AD541683B3743E62BC3FB8B4D226BB4B88B555314E902A9851B45DD5FCAF7";

    internal static StudioDevelopmentCodex? Read(string? installation)
    {
        if (installation != null) return null;
        var value = typeof(StudioDevelopmentCodex).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(item => item.Key == "StudioDevelopmentCodexExe")?.Value;
        return Path.IsPathFullyQualified(value ?? "") ? new(value!) : null;
    }

    internal async Task<bool> IsVerifiedAsync(CancellationToken ct)
    {
        if (!File.Exists(Executable)) return false;
        await using var binary = new FileStream(Executable, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(binary, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash) == ExecutableSha256;
    }

    internal string[] ExecutionPolicy(string workingDirectory)
    {
        using var policy = Resource("CodexDevelopmentPolicy.json");
        var options = JsonSerializer.Deserialize<string[]>(policy)!;
        var catalog = Path.Combine(workingDirectory, "model-catalog.json");
        using (var contents = Resource("CodexDevelopmentCatalog.json"))
        using (var output = File.Create(catalog))
            contents.CopyTo(output);
        return [..CodexRunner.Policy, ..options, "-c", "model_catalog_json=" + JsonSerializer.Serialize(catalog.Replace('\\', '/'))];
    }

    private static Stream Resource(string name) => typeof(StudioDevelopmentCodex).Assembly.GetManifestResourceStream(name)!;
}
