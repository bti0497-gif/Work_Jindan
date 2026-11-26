using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;

namespace Jindan.Infrastructure;

public sealed class DiagnosticDriveUploader : IDiagnosticUploader, IDisposable
{
    private const string TokenEndpoint="https://oauth2.googleapis.com/token";
    private const string Files="https://www.googleapis.com/drive/v3/files";
    private readonly HttpClient client=new(new DiagnosticHttpHandler(new HttpClientHandler { AllowAutoRedirect=false })){Timeout=TimeSpan.FromSeconds(35)};
    private readonly string root,email;
    private readonly RSA key;
    private DateTimeOffset expires;

    private DiagnosticDriveUploader(JsonElement settings)
    {
        root=settings.GetProperty("diagnosticFolderId").GetString()!;
        if(!System.Text.RegularExpressions.Regex.IsMatch(root,@"^[a-zA-Z0-9_-]{1,256}$"))throw new InvalidDataException();
        var identity=settings.GetProperty("serviceAccount");
        if(identity.GetProperty("type").GetString()!="service_account")throw new InvalidDataException();
        email=identity.GetProperty("client_email").GetString()!;
        key=RSA.Create();key.ImportFromPem(identity.GetProperty("private_key").GetString());
    }
    public static async Task RunAsync(string installation,string directory,CancellationToken ct)
    {
        var transfer=new DiagnosticTransfer(directory);
        var config=Path.Combine(installation,"config","diagnostic-drive.json");
        try { transfer.InstallId(); }
        catch(Exception error) { DiagnosticLog.Caught("host",error); return; }
        if(!File.Exists(config))return;
        do{
            try{
                using var settings=JsonDocument.Parse(await File.ReadAllBytesAsync(config,ct));
                using var uploader=new DiagnosticDriveUploader(settings.RootElement);
                await transfer.SendClosedAsync(uploader,ct);
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception error){DiagnosticLog.Caught("cloud",error);}
            await Task.Delay(TimeSpan.FromMinutes(30),ct);
        }while(!ct.IsCancellationRequested);
    }
    private static string B64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private async Task AuthorizeAsync(CancellationToken ct)
    {
        if(DateTimeOffset.UtcNow<expires)return;
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header=B64(JsonSerializer.SerializeToUtf8Bytes(new{alg="RS256",typ="JWT"}));
        var claims=B64(JsonSerializer.SerializeToUtf8Bytes(new{iss=email,scope="https://www.googleapis.com/auth/drive",aud=TokenEndpoint,iat=now,exp=now+3600}));
        var payload=header+"."+claims;
        var signature=key.SignData(Encoding.ASCII.GetBytes(payload),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var form=new FormUrlEncodedContent(new Dictionary<string,string>{
            ["grant_type"]="urn:ietf:params:oauth:grant-type:jwt-bearer",["assertion"]=payload+"."+B64(signature)});
        using var response=await client.PostAsync(TokenEndpoint,form,ct);response.EnsureSuccessStatusCode();
        using var token=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token.RootElement.GetProperty("access_token").GetString());
        expires=DateTimeOffset.UtcNow.AddSeconds(token.RootElement.GetProperty("expires_in").GetInt32()-120);
    }
    private async Task<string?> FindAsync(string parent,string match,CancellationToken ct)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(parent,@"^[A-Za-z0-9_-]+$"))throw new InvalidDataException();
        var query=Uri.EscapeDataString($"'{parent}' in parents and trashed=false and {match}");
        using var result=await client.GetAsync(Files+"?supportsAllDrives=true&includeItemsFromAllDrives=true&fields=nextPageToken,files(id)&pageSize=2&q="+query,ct);
        result.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await result.Content.ReadAsStreamAsync(ct));
        var files=doc.RootElement.GetProperty("files");
        if(files.GetArrayLength()>1||doc.RootElement.TryGetProperty("nextPageToken",out _))throw new InvalidDataException();
        return files.GetArrayLength()==1?files[0].GetProperty("id").GetString():null;
    }
    public async Task UploadAsync(DateOnly date,string name,byte[] data,string digest,CancellationToken ct)
    {
        await AuthorizeAsync(ct);
        async Task<string> Folder(string parent,string namePart)=>await FindAsync(parent,$"mimeType='application/vnd.google-apps.folder' and name='{namePart}'",ct)??throw new DirectoryNotFoundException();
        var month=await Folder(await Folder(root,date.ToString("yyyy")),date.ToString("MM"));
        if(await FindAsync(month,$"appProperties has {{ key='segmentSha256' and value='{digest}' }}",ct)!=null)return;
        using var content=new MultipartContent("related");
        content.Add(new StringContent(JsonSerializer.Serialize(new{name,parents=new[]{month},appProperties=new{segmentSha256=digest}}),Encoding.UTF8,"application/json"));
        var body=new ByteArrayContent(data);body.Headers.ContentType=new("application/x-ndjson");content.Add(body);
        using var response=await client.PostAsync("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&supportsAllDrives=true&fields=id",content,ct);
        response.EnsureSuccessStatusCode();
    }
    public void Dispose(){key.Dispose();client.Dispose();}
}
