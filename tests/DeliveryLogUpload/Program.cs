using Jindan.Infrastructure;
using System.Security.Cryptography;

if (args.Length != 2 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS")))
    return 1;
var spool = new DiagnosticTransfer(args[0]);
if (spool.Closed().Count != 1) return 2;
var output = new LocalUploader(args[1]);
await spool.SendClosedAsync(output, CancellationToken.None);
return output.Uploaded ? 0 : 3;

sealed class LocalUploader(string root) : IDiagnosticUploader
{
    public bool Uploaded { get; private set; }
    public async Task UploadAsync(DateOnly date, string name, byte[] data, string digest, CancellationToken token)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(data)) != digest) throw new InvalidDataException();
        var folder = Directory.CreateDirectory(Path.Combine(root, "진단앱로그", date.ToString("yyyy"), date.ToString("MM")));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, name), data, token);
        Uploaded = true;
    }
}
