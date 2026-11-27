using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jindan.Contracts;

namespace Jindan.Infrastructure;

public interface IDiagnosticUploader
{
    Task UploadAsync(DateOnly date,string name,byte[] data,string digest,CancellationToken ct);
}

public sealed record DiagnosticFile(string Name,long Size);

public sealed class DiagnosticTransfer(string directory)
{
    private static readonly Regex Segment = new(@"^\d{4}-\d{2}-\d{2}_(?:host|studio)_[a-f0-9]{32}_[a-f0-9]{32}\.jsonl$", RegexOptions.CultureInvariant);
    public IReadOnlyList<DiagnosticFile> Closed()
    {
        if(!Directory.Exists(directory))return [];
        var result=new List<DiagnosticFile>();
        foreach(var file in new DirectoryInfo(directory).EnumerateFiles("*.jsonl").Where(f=>Segment.IsMatch(f.Name)&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            try{using var input=file.Open(FileMode.Open,FileAccess.Read,FileShare.None);result.Add(new(file.Name,input.Length));}
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                // An active segment cannot be transmitted. This is normal while either app is open.
                DiagnosticLog.Write("host", "upload", "info", ctx: new() { ["operation"] = "activeSegment" }, assembly: GetType().Assembly);
            }
            catch (IOException error) { DiagnosticLog.Caught("host", error); }
        }
        return result.OrderBy(f=>f.Name,StringComparer.Ordinal).ToArray();
    }

    private byte[] Checked(DiagnosticFile file)
    {
        if(!Segment.IsMatch(file.Name))throw new InvalidDataException();
        using var input=new FileStream(Path.Combine(directory,file.Name),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length!=file.Size || input.Length>4*1024*1024 || input.Length==0)throw new InvalidDataException();
        var data=new byte[(int)input.Length];input.ReadExactly(data);
        using var reader=new StreamReader(new MemoryStream(data),new System.Text.UTF8Encoding(false,true));
        while(reader.ReadLine() is {} line){
            using var doc=JsonDocument.Parse(line);
            if(!DiagnosticLog.IsTransferable(doc.RootElement))throw new InvalidDataException("진단 로그 형식을 확인하세요.");
        }
        return data;
    }
    public void Bundle(string destination,IReadOnlyList<DiagnosticFile> approved)
    {
        Jindan.Contracts.DiagnosticWriteBoundary.Check(destination);
        var temp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
                foreach(var file in approved){var bytes=Checked(file);using var output=zip.CreateEntry(file.Name).Open();output.Write(bytes);}
            File.Move(temp,destination,false);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal Guid InstallId()
    {
        Jindan.Contracts.DiagnosticWriteBoundary.Check(directory);
        Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"installation-id");
        if(!File.Exists(path)){
            var temp=path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,Guid.NewGuid().ToString("N"));
            try{File.Move(temp,path,false);}catch(IOException)when(File.Exists(path)){File.Delete(temp);}
        }
        return Guid.ParseExact(File.ReadAllText(path),"N");
    }
    public async Task SendClosedAsync(IDiagnosticUploader uploader,CancellationToken ct)
    {
        Jindan.Contracts.DiagnosticWriteBoundary.Check(directory);
        foreach(var file in Closed()){
            ct.ThrowIfCancellationRequested();
            var sent=Path.Combine(directory,file.Name+".sent");
            if(File.Exists(sent))continue;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var metadata = new Dictionary<string, object?> { ["bytes"] = file.Size };
            DiagnosticLog.Write("cloud", "upload", "start", ctx: metadata, assembly: GetType().Assembly);
            try{
                var date=DateOnly.ParseExact(file.Name[..10],"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                var bytes=Checked(file);var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
                await uploader.UploadAsync(date,$"{date:yyyy-MM-dd}_{InstallId():N}_jindan-diag.jsonl",bytes,digest,ct);
                File.WriteAllText(sent,digest);
                DiagnosticLog.Write("cloud", "upload", "success", ctx: metadata, elapsedMs: timer.ElapsedMilliseconds, assembly: GetType().Assembly);
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested)
            {
                DiagnosticLog.Write("cloud", "upload", "cancelled", "CANCELLED", ctx: metadata, elapsedMs: timer.ElapsedMilliseconds, assembly: GetType().Assembly);
                throw;
            }
            catch(Exception error)
            {
                DiagnosticLog.Write("cloud", "upload", "failure", error is InvalidDataException ? "INVALID_DATA" : "CLOUD_REQUEST_FAILED",
                    error, metadata, timer.ElapsedMilliseconds, GetType().Assembly);
            }
        }
        foreach(var receipt in Directory.EnumerateFiles(directory,"*.jsonl.sent"))
            if(Segment.IsMatch(Path.GetFileName(receipt)[..^5])&&!File.Exists(receipt[..^5]))File.Delete(receipt);
    }
}
