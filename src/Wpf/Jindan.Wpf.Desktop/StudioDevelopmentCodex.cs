using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Jindan.Contracts;

namespace Jindan.Fluent.Desktop;

internal sealed record StudioDevelopmentCodex(string Executable, string? Profile = null)
{
    // Official @openai/codex 0.173.0 Windows x64 binary, tested with the embedded model and policy.
    internal const string Version = "codex-cli 0.173.0";
    private const string ExecutableSha256 = "CA2AD541683B3743E62BC3FB8B4D226BB4B88B555314E902A9851B45DD5FCAF7";
    private static readonly SemaphoreSlim VerificationGate = new(1);
    private static BinaryStamp? verified;
    private sealed record BinaryStamp(string Path, long Length, long LastWrite, long Change, long Creation);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimes { public long Creation, Access, Write, Change; public uint Attributes; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileTimes times, uint size);

    internal static StudioDevelopmentCodex? Read(string? installation, bool localSession = false)
    {
        if (installation != null) return null;
        var metadata = typeof(StudioDevelopmentCodex).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        var executable = metadata.SingleOrDefault(item => item.Key == "StudioDevelopmentCodexExe")?.Value;
        if (!Path.IsPathFullyQualified(executable ?? "")) return null;
        var profile = localSession ? metadata.SingleOrDefault(item => item.Key == "StudioDevelopmentCodexHome")?.Value : null;
        if (profile != null && (!Path.IsPathFullyQualified(profile) ||
            profile.StartsWith(@"\\", StringComparison.Ordinal) || profile.StartsWith("//", StringComparison.Ordinal)))
            throw new InvalidDataException("The development Codex profile must use an absolute local path.");
        return new(executable!, profile);
    }

    internal async Task<bool> IsVerifiedAsync(Func<CancellationToken, Task<bool>> checkVersion, CancellationToken ct)
    {
        await VerificationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = Path.GetFullPath(Executable);
            if (!File.Exists(path)) return false;
            await using var binary = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            BinaryStamp? stamp = null;
            if (GetFileInformationByHandleEx(binary.SafeFileHandle, 0, out var times, (uint)Marshal.SizeOf<FileTimes>()))
                stamp = new(path, binary.Length, times.Write, times.Change, times.Creation);
            if (stamp != null && stamp == verified) return true;

            var retry = true;
            for (;;)
            {
                var stage = "cli.hash";
                var elapsed = Stopwatch.StartNew();
                try
                {
                    using var hashLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    hashLimit.CancelAfter(TimeSpan.FromSeconds(35));
                    binary.Position = 0;
                    var hash = await SHA256.HashDataAsync(binary, hashLimit.Token).ConfigureAwait(false);
                    if (Convert.ToHexString(hash) != ExecutableSha256) return false;
                    DiagnosticLog.Write("host", "ai.connect", "info", ctx:new() { ["stage"] = stage }, elapsedMs:elapsed.ElapsedMilliseconds);
                    stage = "cli.version";
                    elapsed.Restart();
                    using var versionLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    versionLimit.CancelAfter(TimeSpan.FromSeconds(15));
                    if (!await checkVersion(versionLimit.Token).ConfigureAwait(false)) return false;
                    DiagnosticLog.Write("host", "ai.connect", "info", ctx:new() { ["stage"] = stage }, elapsedMs:elapsed.ElapsedMilliseconds);
                    verified = stamp;
                    return true;
                }
                catch (OperationCanceledException timeout) when (retry && !ct.IsCancellationRequested)
                {
                    retry = false;
                    DiagnosticLog.Write("host", "ai.connect", "info", "AI_CHECK_TIMEOUT", timeout, new() { ["stage"] = stage },
                        elapsedMs:elapsed.ElapsedMilliseconds);
                }
            }
        }
        finally { VerificationGate.Release(); }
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
