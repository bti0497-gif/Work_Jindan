using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Infrastructure;
internal static class DiagnosticTests
{
    internal static async Task RunAsync(string folder,Action<bool,string> check)
    {
        // Use a separate nested witness so the negative probe cannot poison the rest of the suite.
        var outer = Environment.GetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS");
        var audit = Path.Combine(folder,"guard-probe");
        Directory.CreateDirectory(folder);
        try
        {
            Environment.SetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS",audit);
            DiagnosticWriteBoundary.Check(Path.Combine(folder,"unrelated.jsonl"));
            var safeWritePassed = !Directory.EnumerateFiles(Path.GetDirectoryName(audit)!,Path.GetFileName(audit)+".*").Any();
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(typeof(DiagnosticTests).Assembly.Location);
            start.ArgumentList.Add("--test-diagnostic-write-boundary");
            using var child = System.Diagnostics.Process.Start(start)!;
            if (!child.WaitForExit(15000)) throw new TimeoutException("Diagnostic boundary probe did not exit.");
            check(safeWritePassed && child.ExitCode != 0 && File.Exists(audit+"."+child.Id),
                "a swallowed diagnostic write by a test child fails its inherited audit");
            DiagnosticTestScope.Verify(); // This parent has a different witness, like a concurrently running application.
            var flagged = false;
            // Check is a pure destination guard. This probe never opens the operational path.
            try { DiagnosticWriteBoundary.Check(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Deojon","Jindan","diagnostics","synthetic-probe.jsonl")); } catch(IOException) { flagged=true; }
            check(flagged && File.Exists(audit+"."+Environment.ProcessId),"only the test writer's operational destination creates a PID witness");
        }
        finally { Environment.SetEnvironmentVariable("JINDAN_TEST_WRITE_WITNESS",outer); }

        using (var handler = new FolderFixture())
        using (var client = new HttpClient(handler))
        {
            var date = new DateOnly(2026,11,27);
            var first = await DiagnosticDriveUploader.GetMonthFolderAsync(client,"root",date,default);
            var again = await DiagnosticDriveUploader.GetMonthFolderAsync(client,"root",date,default);
            check(first == again && handler.Created.SequenceEqual(new[]{"root/2026","year/11"}),
                "creates only missing year and month inside the diagnostics root and reuses them");
        }
        const string marker="SYNTHETIC_SECRET_42925";
        var spool=Path.Combine(folder,"diag");
        var destination=Path.Combine(folder,"fake-drive");
        DiagnosticLog.Start(localDirectory:spool);
        var document = Path.Combine(folder, marker + ".hwpx");
        using (var package = ZipFile.Open(document, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(package.CreateEntry("Contents/section0.xml").Open()))
            writer.Write("<section><p>" + marker + "</p></section>");
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(document)));
        DiagnosticLog.Write("files", "document.open", "success", ctx: new(){ ["sourceSha256"]=digest, ["body"]=marker, ["path"]=document });
        for(int i=0;i<210;i++)DiagnosticLog.Write("files","document.open","success",ctx:new(){["items"]=i});
        try{throw new IOException(@"F:\fixture\"+marker+".hwpx");}
        catch(IOException ex){DiagnosticLog.Write(marker,marker,"failure",marker,ex,new(){[marker]=marker,["operation"]=marker,["sourceSha256"]=marker});}
        var transfer=new DiagnosticTransfer(spool);
        check(transfer.Closed().Count==0,"active segments excluded from transfer");
        DiagnosticLog.Close();
        var uploader=new Fake(destination);await transfer.SendClosedAsync(uploader,default);
        check(Directory.GetFiles(spool,"*.sent").Length==0,"failed upload remains retryable");
        await transfer.SendClosedAsync(uploader,default);await transfer.SendClosedAsync(uploader,default);
        var remote=Directory.GetFiles(destination,"*.jsonl",SearchOption.AllDirectories).Single();
        var text=File.ReadAllText(remote);
        check(uploader.Attempts==2&&!text.Contains(marker),"retry produces one redacted payload, without reupload after receipt");
        var file=Path.Combine(folder,"bundle.zip");transfer.Bundle(file,transfer.Closed());
        using var zip=ZipFile.OpenRead(file);using var reader=new StreamReader(zip.Entries.Single().Open());
        check(reader.ReadToEnd()==text && !zip.Entries[0].FullName.Contains(marker),"ZIP and fake upload contain only inspected safe segments");
        var failure=text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(l=>JsonSerializer.Deserialize<JsonElement>(l))
            .Single(r=>r.GetProperty("phase").GetString()=="failure");
        check(failure.GetProperty("flow").GetArrayLength()==200 && failure.GetProperty("error").GetProperty("site").GetArrayLength()>0,"200 breadcrumbs and a message-free exception site");
        // Duplicate JSON fields must not smuggle a private value past the last-value lookup.
        var forged = "2026-11-27_host_" + Guid.NewGuid().ToString("N") + "_" + Guid.NewGuid().ToString("N") + ".jsonl";
        File.WriteAllText(Path.Combine(spool, forged), text.Split('\n')[0].Replace("\"event\":", "\"event\":\"" + marker + "\",\"event\":"));
        var rejectedBundle = Path.Combine(folder, "rejected.zip");
        try
        {
            transfer.Bundle(rejectedBundle, transfer.Closed());
            throw new Exception("Forged log unexpectedly accepted");
        }
        catch (InvalidDataException) { check(!File.Exists(rejectedBundle), "ZIP rejects forged duplicate fields without publishing a partial bundle"); }
        await transfer.SendClosedAsync(uploader, default);
        check(uploader.Attempts == 2, "forged log never reaches the uploader");
        var offlineSpool = Path.Combine(folder, "offline-spool");
        await DiagnosticDriveUploader.RunAsync(Path.Combine(folder, "installation-without-config"), offlineSpool, default);
        check(Guid.TryParseExact(File.ReadAllText(Path.Combine(offlineSpool, "installation-id")), "N", out _),
            "first launch without service credentials creates an anonymous ID and remains offline");
        var retention = Directory.CreateDirectory(Path.Combine(folder, "retention")).FullName;
        var activeFile = Path.Combine(retention, $"2000-01-01_host_{Guid.NewGuid():N}_{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(activeFile, "");
        File.SetLastWriteTimeUtc(activeFile, DateTime.UtcNow.AddDays(-31));
        using (File.Open(activeFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DiagnosticLog.Start(localDirectory: retention);
            DiagnosticLog.Close();
        }
        var currentFile = Directory.EnumerateFiles(retention, "*.jsonl").Single(p => p != activeFile);
        var rows = File.ReadLines(currentFile).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        check(rows[0].GetProperty("event").GetString() == "app.start" && rows.Any(r =>
            r.GetProperty("code").GetString() == "IO_FAILURE" && r.GetProperty("error").GetProperty("hresult").GetInt32() == unchecked((int)0x80070020)),
            "locked old segment survives rotation and its sharing violation is recorded in the new segment");
        DiagnosticLog.Start(localDirectory:Path.Combine(folder,"test-session"));
    }
    private sealed class FolderFixture : HttpMessageHandler
    {
        public List<string> Created { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body;
            if (request.Method == HttpMethod.Post)
            {
                using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var folder=json.RootElement;
                Created.Add(folder.GetProperty("parents")[0].GetString()+"/"+folder.GetProperty("name").GetString());
                body=JsonSerializer.Serialize(new{id=Created.Count==1?"year":"month"});
            }
            else
            {
                var query=Uri.UnescapeDataString(request.RequestUri!.Query);
                var year=query.Contains("'root' in parents",StringComparison.Ordinal);
                var exists=Created.Contains(year?"root/2026":"year/11");
                body=JsonSerializer.Serialize(new{files=exists?new[]{new{id=year?"year":"month"}}:[]});
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(body)};
        }
    }
    private sealed class Fake(string root):IDiagnosticUploader
    {
        public int Attempts{get;private set;}
        public async Task UploadAsync(DateOnly date,string name,byte[] data,string digest,CancellationToken ct)
        {
            if(++Attempts==1)throw new IOException("synthetic offline");
            var dir=Path.Combine(root,"진단앱로그",date.ToString("yyyy"),date.ToString("MM"));Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir,name),data,ct);
        }
    }
}
