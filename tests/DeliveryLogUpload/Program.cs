using Jindan.Infrastructure;

if (args.Length != 3 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS")))
    return 1;
var spool = new DiagnosticTransfer(args[0]);
if (spool.Closed().Count != 1) return 2;
using var uploader = DiagnosticDriveUploader.Open(args[1]);
await spool.SendClosedAsync(uploader, CancellationToken.None);
bool sent = Directory.GetFiles(args[0], "*.jsonl.sent").Length == 1;
return sent == (args[2] == "sent") ? 0 : 3;
