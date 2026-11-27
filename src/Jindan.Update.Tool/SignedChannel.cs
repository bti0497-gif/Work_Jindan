using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Infrastructure;
using Jindan.ModuleHost;
using Jindan.Update;

namespace Jindan.Update.Tool;

internal sealed record Delivery(string Module, string Version, string Previous, string Kind, int ContractMajor,
    string ArchiveSha256, string ManifestSha256, long Bytes, string MinimumHostContract);
internal sealed record Channel(string Schema, Delivery[] Patches);
internal sealed record Envelope(string Payload, string Signature);

internal static class SignedChannel
{
    internal static readonly string[] Inventory = ["host", "login", "projects", "report-studio", "engine-worker"];
    private const int IndexLimit = 2 * 1024 * 1024;
    private const long PackageLimit = 520L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private static string Cache(string root) => Directory.CreateDirectory(Path.Combine(root,".delivery")).FullName;
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool Digest(string value) => value?.Length == 64 && value.All(c => char.IsAsciiHexDigit(c) && !char.IsUpper(c));
    private static Channel ReadSigned(string root, byte[] bytes)
    {
        if (bytes.Length > IndexLimit) throw new InvalidDataException();
        var signed = JsonSerializer.Deserialize<Envelope>(bytes,Json) ?? throw new InvalidDataException();
        var payload = Convert.FromBase64String(signed.Payload);
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(Path.Combine(root,"publisher.pem")));
        if (key.KeySize != 256 || !key.VerifyData(payload, Convert.FromBase64String(signed.Signature),HashAlgorithmName.SHA256))
            throw new CryptographicException("Publisher signature is invalid.");
        var index = JsonSerializer.Deserialize<Channel>(payload,Json) ?? throw new InvalidDataException();
        if (index.Schema != "jindan-release/1" || index.Patches == null || index.Patches.Length > 2048) throw new InvalidDataException();
        var transitions = new HashSet<(string,string)>();
        foreach (var p in index.Patches)
            if (!Inventory.Contains(p.Module) || !Version.TryParse(p.Previous,out var old) || !Version.TryParse(p.Version,out var next) ||
                next <= old || p.Kind != (p.Module == "host" ? "full" : "module") || p.ContractMajor != 1 ||
                !Version.TryParse(p.MinimumHostContract, out var minimal) || minimal.Major != p.ContractMajor || minimal.Revision < 0 ||
                !Digest(p.ArchiveSha256) || !Digest(p.ManifestSha256) || p.Bytes is < 1 or > PackageLimit ||
                !transitions.Add((p.Module,p.Previous))) throw new InvalidDataException("Invalid signed transition.");
        return index;
    }

    private static string InstalledVersion(string root,string module)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"modules",module,"module.json")));
        return doc.RootElement.GetProperty("version").GetString() ?? throw new InvalidDataException();
    }

    private static IEnumerable<Delivery> Needed(string root, Channel channel)
    {
        foreach (var group in channel.Patches.GroupBy(p=>p.Module))
        {
            var current = InstalledVersion(root,group.Key);
            var edges = group.ToDictionary(p=>p.Previous);
            if (group.All(p=>Version.Parse(p.Version)<Version.Parse(current))) throw new InvalidDataException("Channel version is older than installation.");
            while (edges.TryGetValue(current,out var next)) { yield return next; current = next.Version; }
            if (group.Any(p=>Version.Parse(p.Version)>Version.Parse(current))) throw new InvalidDataException("Missing predecessor.");
        }
    }

    internal static async Task<bool> StageAsync(string root,string? fixture,CancellationToken ct)
    {
        var dir = Cache(root);
        using var gate = new FileStream(Path.Combine(dir,"delivery.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        using var remote = fixture == null ? DiagnosticDriveUploader.OpenUpdateReader(root) : null;
        var folder = fixture == null ? File.ReadAllText(Path.Combine(root,"config","update-folder.id")).Trim() : "";
        async Task ReadAsync(string name,Stream target,long limit)
        {
            if (remote != null) { await remote.DownloadUpdateAsync(folder,name,target,limit,ct); return; }
            using var input = File.OpenRead(Path.Combine(fixture!,name));
            if(input.Length > limit) throw new InvalidDataException();
            await input.CopyToAsync(target,ct);
        }
        using var check = Operation("update.check");
        try
        {
            using var memory = new MemoryStream();
            await ReadAsync("channel.json",memory,IndexLimit);
            var envelope = memory.ToArray();
            Delivery[] deliveries;
            using (var verify = Operation("update.verify")) {
                try { deliveries = Needed(root,ReadSigned(root,envelope)).ToArray(); }
                catch (Exception error) { verify.Failed(error); throw; }
            }
            if(deliveries.Length == 0 || File.Exists(Path.Combine(dir,"rejected-"+Hash(envelope)))) return false;
            foreach(var p in deliveries)
            {
                var name = p.ArchiveSha256+".zip"; var saved = Path.Combine(dir,name);
                if(File.Exists(saved) && new FileInfo(saved).Length==p.Bytes && ModuleCatalog.Hash(saved)==p.ArchiveSha256) continue;
                var temp = saved+"."+Guid.NewGuid().ToString("N")+".tmp";
                using var download = Operation("update.download");
                try
                {
                    using(var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) await ReadAsync(name,file,p.Bytes);
                    if(new FileInfo(temp).Length!=p.Bytes || ModuleCatalog.Hash(temp)!=p.ArchiveSha256) {
                        DiagnosticLog.Write("updater","update.verify","failure","FILE_HASH_MISMATCH",assembly:typeof(SignedChannel).Assembly);
                        throw new InvalidDataException("Package digest mismatch.");
                    }
                    File.Move(temp,saved,true);
                }
                catch(Exception e) { download.Failed(e); throw; }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
            var pending = Path.Combine(dir,"pending.json");
            File.WriteAllBytes(pending+".tmp",envelope);
            File.Move(pending+".tmp",pending,true);
            return true;
        }
        catch(Exception e) { check.Failed(e); throw; }
    }

    private static DiagnosticLog.Operation Operation(string name) => new("updater",name,typeof(SignedChannel).Assembly);
    private static void Unpack(string archive,string dest,Delivery p)
    {
        if(ModuleCatalog.Hash(archive)!=p.ArchiveSha256) throw new InvalidDataException("Untrusted archive.");
        using var zip = ZipFile.OpenRead(archive);
        if(zip.Entries.Count is <2 or >10001) throw new InvalidDataException();
        long total=0;
        foreach(var entry in zip.Entries)
        {
            if(entry.Length>256L*1024*1024 || (total+=entry.Length)>PackageLimit) throw new InvalidDataException();
            var file=ModuleCatalog.SafePath(dest,entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var input=entry.Open();
            using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var remaining=entry.Length;
            var buffer=new byte[81920];
            while(remaining>0) {
                int n=input.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                if(n==0) throw new InvalidDataException();
                output.Write(buffer,0,n);remaining-=n;
            }
            if(input.ReadByte()!=-1) throw new InvalidDataException();
        }
        var verified=ModuleCatalog.Verify(dest,new([p.ManifestSha256]),p.ContractMajor);
        if(verified.Manifest.ModuleId!=p.Module || verified.Manifest.Version!=p.Version) throw new InvalidDataException();
    }

    private static HashSet<string> Trusted(string root)
    {
        var trust = new HashSet<string>(Program.ReadTrustedHashes(Path.Combine(root,"baseline-trust.json")));
        foreach (var history in Directory.GetFiles(Cache(root),"accepted-*.json"))
            foreach (var p in ReadSigned(root,File.ReadAllBytes(history)).Patches) trust.Add(p.ManifestSha256);
        return trust;
    }

    private static void VerifyImage(string root)
    {
        var policy = new ModuleTrustPolicy(Trusted(root));
        foreach (var id in Inventory)
        {
            var module = ModuleCatalog.Verify(Path.Combine(root,"modules",id),policy);
            if (module.Manifest.ModuleId != id || System.Reflection.AssemblyName.GetAssemblyName(module.EntryAssemblyPath).Version?.ToString() != module.Manifest.Version)
                throw new InvalidDataException("Installed component identity mismatch.");
        }
    }

    internal static async Task ApplyAsync(string root,Func<CancellationToken,Task<bool>> health,CancellationToken ct)
    {
        var dir=Cache(root);
        using var gate=new FileStream(Path.Combine(dir,"delivery.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        var trust=Trusted(root);
        var pending=Path.Combine(dir,"pending.json");
        // Restoration consults the existing coordinator journal even when no new feed is available.
        await new UpdateCoordinator(new(trust)).RecoverInterruptedAsync(root,ct);
        if(!File.Exists(pending)) return;
        var signed=File.ReadAllBytes(pending);
        var channel=ReadSigned(root,signed);
        var receipt = Path.Combine(dir,"accepted-"+Hash(signed)+".json");
        if (!File.Exists(receipt)) {
            File.WriteAllBytes(receipt+".tmp",signed);
            File.Move(receipt+".tmp",receipt,true);
        }
        foreach(var p in channel.Patches) trust.Add(p.ManifestSha256);
        foreach(var patch in Needed(root,channel).OrderBy(p => p.Module == "host" ? 0 : 1).ToArray())
        {
            var temp=Directory.CreateTempSubdirectory("jindan-candidate-");
            try
            {
                using(var verify=Operation("update.verify")) {
                    try {
                        Unpack(Path.Combine(dir,patch.ArchiveSha256+".zip"),temp.FullName,patch);
                        var directory = patch.Module == "host" ? temp.FullName : Path.Combine(root,"modules","host");
                        var contract = System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(directory,"Jindan.Contracts.dll")).Version;
                        if (contract == null || contract.Major != patch.ContractMajor || contract < Version.Parse(patch.MinimumHostContract))
                            throw new InvalidDataException("The package requires a different host contract.");
                    }
                    catch(Exception error) {verify.Failed(error);throw;}
                }
                await new UpdateCoordinator(new(trust)).ApplyAsync(new(root,patch.Module,temp.FullName,patch.Previous,"p-"+patch.ManifestSha256),
                    async (installed,token)=>{
                        var module = ModuleCatalog.Verify(installed, new([patch.ManifestSha256]));
                        try {
                            if (System.Reflection.AssemblyName.GetAssemblyName(module.EntryAssemblyPath).Version?.ToString() != patch.Version)
                                return false;
                        }
                        catch (BadImageFormatException error) { DiagnosticLog.Caught("updater",error); return false; }
                        return await health(token);
                    },healthTimeout:TimeSpan.FromSeconds(45),cancellationToken:ct);
            }
            catch (Exception error) when (error is InvalidDataException or BadImageFormatException or CryptographicException || error is PackageException { Code: "HEALTH_FAILED" or "VERSION_MISMATCH" })
            {
                File.Move(pending,Path.Combine(dir,"rejected-"+Hash(signed)),true);
                throw;
            }
            finally { temp.Delete(true); }
        }
        File.Delete(pending);
    }

    private static async Task<bool> HealthAsync(string root,CancellationToken ct)
    {
        using var child=Process.Start(HostStart(root,true)) ?? throw new IOException();
        try { await child.WaitForExitAsync(ct); return child.ExitCode==0; }
        catch(OperationCanceledException) { if(!child.HasExited) child.Kill(true); await child.WaitForExitAsync(); throw; }
    }
    private static ProcessStartInfo HostStart(string root,bool health)
    {
        var dotnet=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet","dotnet.exe");
        var start=new ProcessStartInfo(dotnet){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root};
        start.ArgumentList.Add(Path.Combine(root,"modules","host","Jindan.Wpf.Desktop.dll"));
        if(health) start.ArgumentList.Add("--release-health");
        return start;
    }
    private static async Task RunInstalledAsync(string root,string? fixture)
    {
        using var supervisor=new FileStream(Path.Combine(Cache(root),"supervisor.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        async Task Activate()
        {
            try { await ApplyAsync(root,ct=>HealthAsync(root,ct),default); }
            catch(Exception error)
            {
                DiagnosticLog.Caught("updater",error);
                // Only start the restored version if the coordinator confirms a clean journal.
                using var lease=ApplicationLease.Acquire(root);
            }
        }
        await Activate();
        VerifyImage(root);
        using var host=Process.Start(HostStart(root,false)) ?? throw new IOException();
        using var stopping=new CancellationTokenSource();
        async Task Poll()
        {
            while(!stopping.IsCancellationRequested)
            {
                try
                {
                    if(fixture!=null || (File.Exists(Path.Combine(root,"config","diagnostic-drive.json")) && File.Exists(Path.Combine(root,"config","update-folder.id"))))
                        await StageAsync(root,fixture,stopping.Token);
                    await Task.Delay(TimeSpan.FromMinutes(30),stopping.Token);
                }
                catch(OperationCanceledException) when(stopping.IsCancellationRequested) {return;}
                catch(Exception error) { DiagnosticLog.Caught("updater",error); await Task.Delay(TimeSpan.FromMinutes(30),stopping.Token); }
            }
        }
        var polling=Poll();
        await host.WaitForExitAsync();
        stopping.Cancel();
        try { await polling; } catch(OperationCanceledException) when(stopping.IsCancellationRequested) { }
        await Activate();
    }

    public static async Task<int> CommandAsync(string[] args)
    {
        try
        {
            if(args is ["make-key",var privateFile,var publicFile])
            {
                using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var secret=new StreamWriter(new FileStream(privateFile,FileMode.CreateNew,FileAccess.Write,FileShare.None));
                using var pub=new StreamWriter(new FileStream(publicFile,FileMode.CreateNew,FileAccess.Write,FileShare.None));
                secret.Write(key.ExportPkcs8PrivateKeyPem()); pub.Write(key.ExportSubjectPublicKeyInfoPem());return 0;
            }
            if(args is ["sign-channel",var payload,var keyPath,var output])
            {
                using var key=ECDsa.Create();key.ImportFromPem(keyPath == "-" ? Console.In.ReadToEnd() : File.ReadAllText(keyPath));
                var data=File.ReadAllBytes(payload);
                if(key.KeySize!=256 || data.Length>IndexLimit/2)throw new InvalidDataException();
                File.WriteAllBytes(output,JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(data),
                    Convert.ToBase64String(key.SignData(data,HashAlgorithmName.SHA256))),Json));return 0;
            }
            var root=Path.GetFullPath(args[1]);
            string? fixture=args.Length==3 && DiagnosticLog.TestRoot!=null ? Path.GetFullPath(args[2]) : null;
            if(args[0]=="verify-image") VerifyImage(root);
            else if(args is ["verify-channel",_,var indexFile]) ReadSigned(root,File.ReadAllBytes(indexFile));
            else if(args[0]=="stage") await StageAsync(root,fixture,default);
            else if(args[0]=="activate") await ApplyAsync(root,ct=>HealthAsync(root,ct),default);
            else if(args[0]=="installed") await RunInstalledAsync(root,fixture);
            else throw new InvalidDataException();
            return 0;
        }
        catch(Exception e){DiagnosticLog.Caught("updater",e);Console.Error.WriteLine("Update failed: "+e.GetType().Name);return 2;}
    }
}
