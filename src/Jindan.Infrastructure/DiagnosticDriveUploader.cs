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
    private readonly HttpClient client = new(new DiagnosticHttpHandler(new HttpClientHandler { AllowAutoRedirect=false })) { Timeout=TimeSpan.FromSeconds(35) };
    private readonly string root;
    private readonly string? email, clientId, clientSecret, refreshToken;
    private readonly bool readOnly;
    private readonly RSA? key;
    private readonly string tokenUrl = TokenEndpoint, filesUrl = Files, uploadUrl = "https://www.googleapis.com/upload/drive/v3/files";
    private const string FileScope = "https://www.googleapis.com/auth/drive.file";
    private DateTimeOffset expires;
    public string UpdateFolderId { get; }

    private static string Required(JsonElement settings, string name) =>
        settings.GetProperty(name).GetString() is { Length: >0 } value ? value : throw new InvalidDataException();

    private static string FolderId(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{1,256}\z") ? value : throw new InvalidDataException();

    private DiagnosticDriveUploader(JsonElement settings, bool readOnly, string installation)
    {
        this.readOnly = readOnly;
        root = FolderId(Required(settings, "diagnosticFolderId"));
        var mode = settings.TryGetProperty("authMode", out var modeValue) ? modeValue.GetString()
            : settings.TryGetProperty("serviceAccount", out _) ? "serviceAccount" : "oauth";
        if (mode == "oauth")
        {
            clientId = Required(settings, "clientId");
            clientSecret = Required(settings, "clientSecret");
            refreshToken = Required(settings, "refreshToken");
            UpdateFolderId = FolderId(Required(settings, "updateFolderId"));
            if (UpdateFolderId == root) throw new InvalidDataException();
        }
        else if (mode == "serviceAccount")
        {
            var identity = settings.GetProperty("serviceAccount");
            if (Required(identity, "type") != "service_account") throw new InvalidDataException();
            email = Required(identity, "client_email");
            key = RSA.Create();
            key.ImportFromPem(Required(identity, "private_key"));
            var legacyId = Path.Combine(installation,"config","update-folder.id");
            UpdateFolderId = settings.TryGetProperty("updateFolderId", out _) ? FolderId(Required(settings, "updateFolderId"))
                : readOnly && File.Exists(legacyId) ? FolderId(File.ReadAllText(legacyId).Trim()) : "";
        }
        else throw new InvalidDataException();

        // Disposable installed-process regression only. Never send operational credentials to a test endpoint.
        if (DiagnosticLog.TestRoot != null)
        {
            var port = Environment.GetEnvironmentVariable("JINDAN_TEST_DRIVE_PORT");
            if (clientId != "fixture-client" || clientSecret != "fixture-secret" || refreshToken != "fixture-refresh"
                || !ushort.TryParse(port, out var number) || number == 0) throw new InvalidDataException();
            string origin = $"http://127.0.0.1:{number}";
            tokenUrl = origin + "/token";
            filesUrl = origin + "/drive/v3/files";
            uploadUrl = origin + "/upload/drive/v3/files";
        }
    }

    public static DiagnosticDriveUploader Open(string installation, bool readOnly = false)
    {
        using var config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(installation,"config","diagnostic-drive.json")));
        return new DiagnosticDriveUploader(config.RootElement, readOnly, installation);
    }
    public static async Task RunAsync(string installation,string directory,CancellationToken ct)
    {
        var transfer=new DiagnosticTransfer(directory);
        var config=Path.Combine(installation,"config","diagnostic-drive.json");
        try { transfer.InstallId(); }
        catch(Exception error) { DiagnosticLog.Caught("host",error); return; }
        if(DiagnosticLog.TestRoot != null || !File.Exists(config))return;
        do{
            try{
                using var uploader=Open(installation);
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
        var fields = new Dictionary<string,string>();
        if (refreshToken != null)
        {
            fields["grant_type"] = "refresh_token";
            fields["client_id"] = clientId!;
            fields["client_secret"] = clientSecret!;
            fields["refresh_token"] = refreshToken;
            fields["scope"] = FileScope;
        }
        else
        {
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header=B64(JsonSerializer.SerializeToUtf8Bytes(new{alg="RS256",typ="JWT"}));
            var claims=B64(JsonSerializer.SerializeToUtf8Bytes(new{iss=email,scope=readOnly ? "https://www.googleapis.com/auth/drive.readonly" : "https://www.googleapis.com/auth/drive",aud=TokenEndpoint,iat=now,exp=now+3600}));
            var payload=header+"."+claims;
            var signature=key!.SignData(Encoding.ASCII.GetBytes(payload),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            fields["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer";
            fields["assertion"] = payload+"."+B64(signature);
        }
        using var form = new FormUrlEncodedContent(fields);
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl) { Content=form };
        client.DefaultRequestHeaders.Authorization = null;
        using var response=await client.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        using var token=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        if (refreshToken != null && token.RootElement.TryGetProperty("scope", out var scope) && scope.GetString() != FileScope) throw new InvalidDataException();
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token.RootElement.GetProperty("access_token").GetString());
        expires=DateTimeOffset.UtcNow.AddSeconds(token.RootElement.GetProperty("expires_in").GetInt32()-120);
    }
    private async Task<string?> FindAsync(string parent,string match,CancellationToken ct)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(parent,@"^[A-Za-z0-9_-]+$"))throw new InvalidDataException();
        var query=Uri.EscapeDataString($"'{parent}' in parents and trashed=false and {match}");
        using var result=await client.GetAsync(filesUrl+"?supportsAllDrives=true&includeItemsFromAllDrives=true&fields=nextPageToken,files(id)&pageSize=2&q="+query,ct);
        result.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await result.Content.ReadAsStreamAsync(ct));
        var files=doc.RootElement.GetProperty("files");
        if(files.GetArrayLength()>1||doc.RootElement.TryGetProperty("nextPageToken",out _))throw new InvalidDataException();
        return files.GetArrayLength()==1?files[0].GetProperty("id").GetString():null;
    }
    internal static async Task<string> GetMonthFolderAsync(HttpClient client, string root, DateOnly date, CancellationToken ct, string filesUrl = Files)
    {
        var parent = root;
        const string mime = "application/vnd.google-apps.folder";
        foreach (var segment in new[] { date.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture), date.ToString("MM", System.Globalization.CultureInfo.InvariantCulture) })
        {
            // If concurrent first uploads created duplicate monthly folders, use the oldest consistently.
            var query = Uri.EscapeDataString($"'{parent}' in parents and trashed=false and mimeType='{mime}' and name='{segment}'");
            var endpoint = filesUrl + "?supportsAllDrives=true&includeItemsFromAllDrives=true&orderBy=createdTime&fields=files(id)&pageSize=1&q=" + query;
            async Task<string?> FirstAsync()
            {
                using var found = await client.GetAsync(endpoint,ct);
                found.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await found.Content.ReadAsStreamAsync(ct));
                var items = json.RootElement.GetProperty("files");
                return items.GetArrayLength() == 0 ? null : items[0].GetProperty("id").GetString();
            }
            var id = await FirstAsync();
            if (id == null)
            {
                using var body = new StringContent(JsonSerializer.Serialize(new { name=segment, mimeType=mime, parents=new[]{parent} }),Encoding.UTF8,"application/json");
                using var created = await client.PostAsync(filesUrl+"?supportsAllDrives=true&fields=id",body,ct);
                created.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await created.Content.ReadAsStreamAsync(ct));
                id = await FirstAsync() ?? json.RootElement.GetProperty("id").GetString();
            }
            if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id,@"^[a-zA-Z0-9_-]{1,256}$")) throw new InvalidDataException();
            parent = id;
        }
        return parent;
    }
    public async Task UploadAsync(DateOnly date,string name,byte[] data,string digest,CancellationToken ct)
    {
        if (readOnly) throw new InvalidOperationException();
        await AuthorizeAsync(ct);
        var month = await GetMonthFolderAsync(client,root,date,ct,filesUrl);
        if(await FindAsync(month,$"appProperties has {{ key='segmentSha256' and value='{digest}' }}",ct)!=null)return;
        using var content=new MultipartContent("related");
        content.Add(new StringContent(JsonSerializer.Serialize(new{name,parents=new[]{month},appProperties=new{segmentSha256=digest}}),Encoding.UTF8,"application/json"));
        var body=new ByteArrayContent(data);body.Headers.ContentType=new("application/x-ndjson");content.Add(body);
        using var response=await client.PostAsync(uploadUrl+"?uploadType=multipart&supportsAllDrives=true&fields=id",content,ct);
        response.EnsureSuccessStatusCode();
    }
    public async Task DownloadUpdateAsync(string name, Stream target, long limit, CancellationToken ct)
    {
        if (!readOnly || !System.Text.RegularExpressions.Regex.IsMatch(name, @"^(channel\.json|[a-f0-9]{64}\.zip)$"))
            throw new InvalidDataException();
        await AuthorizeAsync(ct);
        var id = await FindAsync(UpdateFolderId, $"name='{name}'", ct) ?? throw new FileNotFoundException();
        using var result = await client.GetAsync(filesUrl+"/"+Uri.EscapeDataString(id)+"?alt=media&supportsAllDrives=true", HttpCompletionOption.ResponseHeadersRead, ct);
        result.EnsureSuccessStatusCode();
        if (result.Content.Headers.ContentLength > limit) throw new InvalidDataException();
        using var source = await result.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long count = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) != 0)
        {
            count += n;
            if (count > limit) throw new InvalidDataException();
            await target.WriteAsync(buffer.AsMemory(0,n), ct);
        }
    }
    public void Dispose(){key?.Dispose();client.Dispose();}
}
