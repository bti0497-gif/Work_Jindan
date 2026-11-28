using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;

namespace Jindan.Infrastructure.Cloud;

/// <summary>Session-only cloud connections. The project file workspace separately authorizes Drive mutations.</summary>
public sealed partial class CloudReadService71 : ICloudReadService
{
    readonly HttpClient http; readonly Func<Uri, Task> openBrowser; readonly Diagnostic71? log;
    readonly SemaphoreSlim gate = new(1); readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource session = new(); long generation;
    string driveToken = "", driveRoot = "", boardToken = "", boardProject = "", boardUid = "";
    DateTimeOffset driveExpiry, boardExpiry;
    readonly Dictionary<string, DriveEntry> known = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> children = new(StringComparer.Ordinal);
    readonly HashSet<string> posts = new(StringComparer.Ordinal);
    public DriveGrantVault? GrantVault { private get; init; }
    string refreshToken = "";
    async Task<JsonElement?> RefreshGrant(string client,string secret,string refresh,CancellationToken ct)
    {
        using var form=new FormUrlEncodedContent(new Dictionary<string,string>{
            ["grant_type"]="refresh_token",["client_id"]=client,["client_secret"]=secret,["refresh_token"]=refresh});
        using var response=await http.PostAsync("https://oauth2.googleapis.com/token",form,ct);
        if(response.StatusCode==HttpStatusCode.BadRequest){
            using var failure=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if(Text(failure.RootElement,"error")=="invalid_grant"){GrantVault?.DiscardRejected(client,refresh);refreshToken="";return null;}
        }
        Require(response.IsSuccessStatusCode,"CLOUD_RETRY_LATER");
        using var data=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));return data.RootElement.Clone();
    }
    void RememberGrant(JsonElement grant,string client,bool canWrite,string prior="")
    {
        if(GrantVault==null)return;
        var fresh=Text(grant,"refresh_token");
        refreshToken=fresh.Length>0?fresh:prior;
        if(refreshToken.Length>0)GrantVault.Save(new(client,refreshToken,canWrite));
    }
    async Task RenewIfNeeded(string op,CancellationToken ct){
        if(!op.StartsWith("drive.",StringComparison.Ordinal)||op=="drive.connect"||driveToken.Length==0||refreshToken.Length==0||driveExpiry>DateTimeOffset.UtcNow)return;
        var renewed=await RefreshGrant(driveClient,driveSecret,refreshToken,ct);
        if(renewed is not {} grant){driveToken="";throw new CloudConnectionException("GOOGLE_SIGN_IN_REQUIRED");}
        var access=Text(grant,"access_token");Require(access.Length>0,"CLOUD_TOKEN_INVALID");
        driveExpiry=Expiry(grant);driveToken=access;
        if(Text(grant,"scope").Length>0)writeGranted=Text(grant,"scope").Split(' ').Contains(WriteScope);
        RememberGrant(grant,driveClient,writeGranted,refreshToken);
    }
    public CloudStatus Status => new(driveToken.Length > 0 && (driveExpiry > DateTimeOffset.UtcNow || refreshToken.Length>0), boardToken.Length > 0 && boardExpiry > DateTimeOffset.UtcNow);
    public CloudReadService71(Diagnostic71? diagnostic = null, HttpMessageHandler? handler = null, Func<Uri, Task>? browser = null)
    {
        log = diagnostic;
        http = new(new DiagnosticHttpHandler(handler ?? new HttpClientHandler { AllowAutoRedirect = false })) { Timeout = TimeSpan.FromSeconds(30) };
        openBrowser = browser ?? (uri => { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return Task.CompletedTask; });
    }
    public void Disconnect() { Interlocked.Increment(ref generation); session.Cancel(); refreshToken=""; driveToken = boardToken = ""; log?.Write("cloud.disconnect", "success"); }
    public void Dispose() { Disconnect(); lifetime.Cancel(); http.Dispose(); lifetime.Dispose(); }
    async Task<T> Run<T>(string operation, Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var stamp = Interlocked.Read(ref generation);
        await gate.WaitAsync(wait.Token).ConfigureAwait(false);
        if (stamp != Interlocked.Read(ref generation)) { gate.Release(); throw new OperationCanceledException(); }
        if (session.IsCancellationRequested) { session.Dispose(); session = new(); }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(wait.Token, session.Token);
        var timer = Stopwatch.StartNew(); log?.Write(operation, "start");
        try { await RenewIfNeeded(operation,linked.Token).ConfigureAwait(false); var result = await action(linked.Token).ConfigureAwait(false); linked.Token.ThrowIfCancellationRequested(); if (stamp != Interlocked.Read(ref generation)) throw new OperationCanceledException(); log?.Write(operation, "success", timer.ElapsedMilliseconds); return result; }
        catch (OperationCanceledException caughtFailure) { DiagnosticLog.Caught("cloud", caughtFailure); if (stamp != Interlocked.Read(ref generation)) driveToken = boardToken = ""; log?.Write(operation, "cancelled", timer.ElapsedMilliseconds); throw; }
        catch (CloudConnectionException error) { DiagnosticLog.Caught("cloud", error); log?.Write(operation, "failure", timer.ElapsedMilliseconds, code: error.Message); throw; }
        catch (System.Exception caughtFailure) { DiagnosticLog.Caught("cloud", caughtFailure); log?.Write(operation, "failure", timer.ElapsedMilliseconds); throw new CloudConnectionException("CLOUD_REQUEST_FAILED"); }
        finally { gate.Release(); }
    }
    static void Require(bool condition, string code) { if (!condition) throw new CloudConnectionException(code); }
    static string Text(JsonElement value, string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString()! : "";
    static string Field(JsonElement value, string key) => value.TryGetProperty(key, out var field) ? Text(field, "stringValue") : "";
    static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static string Base64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Query(IEnumerable<KeyValuePair<string, string>> values) => string.Join("&", values.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    async Task<JsonElement> JsonAsync(string url, string? token, object? body, CancellationToken ct, bool form = false)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = form ? new FormUrlEncodedContent((Dictionary<string, string>)body) : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        Require(response.IsSuccessStatusCode, response.StatusCode switch { HttpStatusCode.Unauthorized => "CLOUD_SIGN_IN_REQUIRED", HttpStatusCode.Forbidden => "CLOUD_ACCESS_DENIED", HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError => "CLOUD_RETRY_LATER", _ => "CLOUD_REQUEST_REJECTED" });
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false); using var memory = new MemoryStream();
        await CopyBounded(stream, memory, 8 * 1024 * 1024, ct).ConfigureAwait(false);
        using var json = JsonDocument.Parse(memory.ToArray()); return json.RootElement.Clone();
    }
    static async Task CopyBounded(Stream source, Stream target, long limit, CancellationToken ct)
    {
        var buffer = new byte[65536]; long total = 0; int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) { total += read; Require(total <= limit, "CLOUD_SIZE_LIMIT"); await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false); }
    }
    public Task ConnectBoardAsync(string projectId, string apiKey, string personId, string password, CancellationToken ct) => Run("board.connect", async token =>
    {
        boardToken = ""; posts.Clear();
        Require(projectId.Length is > 0 and <= 100 && projectId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'), "FIREBASE_PROJECT_REQUIRED");
        Require(apiKey.Length is > 0 and <= 256 && personId.Trim().Length is > 0 and <= 128 && password.Length is > 0 and <= 1024, "FIREBASE_LOGIN_REQUIRED");
        var identity = personId.Trim();
        var result = await JsonAsync("https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key=" + Uri.EscapeDataString(apiKey), null,
            new { email = "id-" + Hash("work-jindan:id:v1:" + identity) + "@work-jindan.internal", password = Hash("work-jindan:password:v1:" + identity + ":" + password), returnSecureToken = true }, token);
        var access = Text(result, "idToken"); var uid = Text(result, "localId");
        Require(access.Length > 0 && uid.Length > 0 && !uid.Contains('/'), "FIREBASE_RESPONSE_INVALID");
        var profile = await JsonAsync(Firestore(projectId) + "/jindan_members/" + Uri.EscapeDataString(uid), access, null, token);
        var fields = profile.GetProperty("fields");
        Require(fields.TryGetProperty("isActive", out var active) && active.GetProperty("booleanValue").GetBoolean() && Field(fields, "person_id") == identity, "FIREBASE_MEMBER_DISABLED");
        token.ThrowIfCancellationRequested(); boardApiKey=apiKey; boardProject = projectId; boardUid = uid; boardExpiry = Expiry(result); boardToken = access;
        member75 = ReadMember75(fields, uid, identity); return true;
    }, ct);
    static DateTimeOffset Expiry(JsonElement result) { var text = Text(result, "expiresIn"); var seconds = int.TryParse(text, out var n) ? n : result.TryGetProperty("expires_in", out var expiry) && expiry.TryGetInt32(out n) ? n : 0; Require(seconds > 0, "CLOUD_TOKEN_INVALID"); return DateTimeOffset.UtcNow.AddSeconds(Math.Min(seconds, 3600) - 30); }
    static string Firestore(string project) => "https://firestore.googleapis.com/v1/projects/" + Uri.EscapeDataString(project) + "/databases/(default)/documents";
    async Task CheckMember(CancellationToken ct)
    {
        Require(Status.BoardConnected, "FIREBASE_SIGN_IN_REQUIRED");
        var profile = await JsonAsync(Firestore(boardProject) + "/jindan_members/" + Uri.EscapeDataString(boardUid), boardToken, null, ct);
        var fields = profile.GetProperty("fields");
        if (!fields.GetProperty("isActive").GetProperty("booleanValue").GetBoolean() || member75 is null || Field(fields, "person_id") != member75.PersonId)
        { boardToken = ""; member75 = null; throw new CloudConnectionException("FIREBASE_MEMBER_DISABLED"); }
        member75 = ReadMember75(fields, boardUid, member75.PersonId);
    }
    async Task<List<JsonElement>> Documents(string collection, CancellationToken ct, bool entireWorkList = false)
    {
        var all = new List<JsonElement>(); var pages = new HashSet<string>(); var next = "";
        do { var page = await JsonAsync(Firestore(boardProject) + "/" + collection + "?pageSize=200" + (next.Length > 0 ? "&pageToken=" + Uri.EscapeDataString(next) : ""), boardToken, null, ct);
            if (page.TryGetProperty("documents", out var rows)) all.AddRange(rows.EnumerateArray().Select(x => x.Clone()));
            if (!entireWorkList) Require(all.Count <= 2000 && pages.Count < 30, "CLOUD_LIST_LIMIT"); next = Text(page, "nextPageToken"); Require(next.Length == 0 || pages.Add(next), "CLOUD_PAGE_INVALID");
        } while (next.Length > 0); return all;
    }
    static List<CloudAttachment> BoardAttachments(JsonElement f)
    {
        var attachments = new List<CloudAttachment>();
            if (f.TryGetProperty("attachments", out var a) && a.GetProperty("arrayValue").TryGetProperty("values", out var values)) foreach (var value in values.EnumerateArray()) { var v = value.GetProperty("mapValue").GetProperty("fields"); attachments.Add(new(Field(v, "id"), Field(v, "name"), v.TryGetProperty("size", out var size) && long.TryParse(Text(size, "integerValue"), out var length) ? length : 0, Field(v, "mimeType"))); }
        return attachments;
    }
    async Task<List<JsonElement>> BoardQuery(string collection,string field,string value,CancellationToken ct)
    {
        var result=new List<JsonElement>();string? last=null;
        // A page of ten maximum-size posts stays below the bounded JSON reader.
        while(true){
            var query=new Dictionary<string,object>{
                ["from"]=new[]{new{collectionId=collection}},
                ["where"]=new{fieldFilter=new{field=new{fieldPath=field},op="EQUAL",value=String77(value)}},
                ["orderBy"]=new[]{new{field=new{fieldPath="__name__"},direction="ASCENDING"}},["limit"]=10};
            if(last!=null)query["startAt"]=new{values=new[]{new{referenceValue=last}},before=false};
            var response=await JsonAsync(Firestore(boardProject)+":runQuery",boardToken,new{structuredQuery=query},ct);
            var page=response.EnumerateArray().Where(r=>r.TryGetProperty("document",out _)).Select(r=>r.GetProperty("document")).ToArray();
            result.AddRange(page);if(page.Length<10)return result;
            var cursor=Text(page[^1],"name");Require(cursor.Length>0&&cursor!=last,"CLOUD_PAGE_INVALID");last=cursor;
        }
    }
    CloudPost? BoardPost(JsonElement doc,string menu)
    {
        var f=doc.GetProperty("fields");
        if(Field(f,"menu")!=menu||Boolean77(f,"deleted"))return null;
        var id=Field(f,"id");Require(id.Length>0&&!id.Contains('/')&&Text(doc,"name").EndsWith("/jindan_board_posts/"+id,StringComparison.Ordinal),"BOARD_SCHEMA_INVALID");
        var files=BoardAttachments(f);Require(files.Count<=10,"BOARD_SCHEMA_INVALID");
        return new(id,Field(f,"title"),Field(f,"content"),Field(f,"author"),Field(f,"updatedAt"),files){
            Version=Text(doc,"updateTime"),CreatedAt=Field(f,"createdAt"),CanEdit=Field(f,"ownerUid")==Member75.Uid||IsTeamAdmin};
    }
    public Task<CloudPost?> GetBoardPostAsync(string menu,string id,CancellationToken ct)=>Run<CloudPost?>("board.list",async token=>{
        RequireProjectId77(id);await CheckMember(token);
        var doc=await OptionalDocument77("jindan_board_posts",id,token);
        var post=doc.HasValue?BoardPost(doc.Value,menu):null;
        if(post!=null)posts.Add(post.Id);else posts.Remove(id);
        return post;
    },ct);
    public Task<IReadOnlyList<CloudPost>> ListBoardAsync(string menu,CancellationToken ct)=>Run<IReadOnlyList<CloudPost>>("board.list",async token=>{
        Require(menu is "전체게시판" or "본사공지","BOARD_MENU_INVALID");await CheckMember(token);
        var rows=(await BoardQuery("jindan_board_posts","menu",menu,token)).Select(d=>BoardPost(d,menu)).OfType<CloudPost>().ToArray();
        posts.Clear();foreach(var row in rows)posts.Add(row.Id);
        return rows.OrderByDescending(p=>p.CreatedAt.Length==0?p.UpdatedAt:p.CreatedAt,StringComparer.Ordinal).ToArray();
    },ct);
    public Task<IReadOnlyList<CloudComment>> ListCommentsAsync(string postId, CancellationToken ct) => Run<IReadOnlyList<CloudComment>>("board.comments", async token =>
    {
        Require(posts.Contains(postId), "BOARD_SELECTION_REQUIRED"); await CheckMember(token);
        var rows = await BoardQuery("jindan_board_comments","postId",postId,token);
        return rows.Select(x => x.GetProperty("fields")).Where(f => Field(f, "postId") == postId).Select(f => new CloudComment(Field(f, "id"), Field(f, "content"), Field(f, "author"), Field(f, "createdAt"))).OrderBy(x => x.CreatedAt, StringComparer.Ordinal).ToArray();
    }, ct);
    public Task ConnectDriveAsync(string clientId, string clientSecret, string rootId, CancellationToken ct)=>ConnectProjectDriveAsync(clientId,clientSecret,rootId,true,ct);
    public Task<bool> ConnectProjectDriveAsync(string clientId,string clientSecret,string rootId,bool interactive,CancellationToken ct)=>Run("drive.connect", async token =>
    {
        writeGranted = false; driveToken = ""; known.Clear(); children.Clear(); DriveBoundary.Id(rootId);
        Require(clientId.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) && clientId.Length <= 256 && clientSecret.Length <= 512, "GOOGLE_DESKTOP_CLIENT_REQUIRED");
        var saved=GrantVault?.Read(clientId);
        var renewed=saved==null?null:await RefreshGrant(clientId,clientSecret,saved.Refresh,token);
        if(!interactive && renewed==null)return false;
        var access = renewed ?? await AuthorizeGoogle(clientId, clientSecret, token); var bearer = Text(access, "access_token"); Require(bearer.Length > 0, "CLOUD_TOKEN_INVALID");
        var root = await JsonAsync("https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(rootId) + "?supportsAllDrives=true&fields=id,name,mimeType,trashed", bearer, null, token);
        Require(Text(root, "id") == rootId && Text(root, "mimeType") == DriveEntry.FolderMime && !root.GetProperty("trashed").GetBoolean(), "DRIVE_ROOT_INVALID");
        token.ThrowIfCancellationRequested(); writeGranted = Text(access,"scope").Split(' ').Contains(WriteScope) || renewed.HasValue && Text(access,"scope")=="" && saved!.Writable; RememberGrant(access,clientId,writeGranted,renewed.HasValue?saved!.Refresh:""); driveRoot = rootId; driveExpiry = Expiry(access); driveToken = bearer; driveClient = clientId; driveSecret = clientSecret; known[rootId] = new(rootId, Text(root, "name"), DriveEntry.FolderMime); return true;
    }, ct);
    async Task<JsonElement> AuthorizeGoogle(string clientId, string clientSecret, CancellationToken ct, string scope = "https://www.googleapis.com/auth/drive.readonly")
    {
        var reservation = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); reservation.Start(); var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        using var listener = new HttpListener(); var redirect = $"http://127.0.0.1:{port}/callback/"; listener.Prefixes.Add(redirect); listener.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var verifier = Base64(RandomNumberGenerator.GetBytes(32)); var state = Base64(RandomNumberGenerator.GetBytes(32));
        var parameters = new Dictionary<string, string> { ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code", ["scope"] = scope, ["code_challenge_method"] = "S256", ["code_challenge"] = Base64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["state"] = state };
        if(GrantVault!=null){parameters["access_type"]="offline";parameters["prompt"]="consent";}
        await openBrowser(new Uri("https://accounts.google.com/o/oauth2/v2/auth?" + Query(parameters)));
        while (true) {
            var callback = await listener.GetContextAsync().WaitAsync(timeout.Token); var query = callback.Request.QueryString;
            var valid = callback.Request.HttpMethod == "GET" && callback.Request.Url?.AbsolutePath == "/callback/" && query.GetValues("state") is { Length: 1 } states && states[0] == state;
            callback.Response.StatusCode = valid ? 200 : 400; callback.Response.ContentType = "text/plain; charset=utf-8";
            var bytes = Encoding.UTF8.GetBytes(valid ? "인증 응답을 받았습니다. 진단 작업대로 돌아가세요." : "인증 요청이 일치하지 않습니다.");
            await callback.Response.OutputStream.WriteAsync(bytes, timeout.Token); callback.Response.Close();
            if (!valid) continue; Require(query.GetValues("code") is { Length: 1 } && !string.IsNullOrEmpty(query["code"]), "GOOGLE_AUTH_CANCELLED");
            return await JsonAsync("https://oauth2.googleapis.com/token", null, new Dictionary<string, string> { ["client_id"] = clientId, ["client_secret"] = clientSecret, ["code"] = query["code"]!, ["code_verifier"] = verifier, ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code" }, timeout.Token, true);
        }
    }
    public Task<IReadOnlyList<DriveEntry>> ListDriveAsync(string? folderId, CancellationToken ct) => Run("drive.list", token => ListDriveCore(folderId, token), ct);
    public Task<IReadOnlyList<DriveEntry>> SearchFolderListingAsync(string folder,string term,CancellationToken ct)=>
        Run("drive.list",async token=>{await CheckTarget(folder,true,token,requireListed:false,reading:true);return await ListDriveCore(folder,token,term);},ct);
    async Task<IReadOnlyList<DriveEntry>> ListDriveCore(string? folderId, CancellationToken token,string? term=null)
    {
        Require(Status.DriveConnected, "GOOGLE_SIGN_IN_REQUIRED"); folderId ??= driveRoot;
        Require(term!=null || known.TryGetValue(folderId, out var parent) && parent.IsFolder, "DRIVE_FOLDER_SCOPE"); DriveBoundary.Id(folderId);
        var entries = new List<DriveEntry>(); var pages = new HashSet<string>(); var next = "";
        // Drive name contains matches prefixes. Fetch the disjoint remainder too for
        // substring/whitespace matches and to keep a complete reusable folder cache.
        string escaped=(term??"").Replace("\\","\\\\").Replace("'","\\'");
        string[] parts=string.IsNullOrWhiteSpace(term)?[""]:[$" and name contains '{escaped}'",$" and not name contains '{escaped}'"];
        foreach(var part in parts){
            pages.Clear();
            do { var query = new Dictionary<string, string> { ["q"] = $"'{folderId}' in parents and trashed=false"+part, ["fields"] = "nextPageToken,incompleteSearch,files(id,name,mimeType,size,modifiedTime,parents,lastModifyingUser(displayName),imageMediaMetadata(time))", ["pageSize"] = "1000", ["supportsAllDrives"] = "true", ["includeItemsFromAllDrives"] = "true" }; if (next.Length > 0) query["pageToken"] = next;
                var data = await JsonAsync("https://www.googleapis.com/drive/v3/files?" + Query(query), driveToken, null, token);
                Require(!data.TryGetProperty("incompleteSearch", out var incomplete) || !incomplete.GetBoolean(), "DRIVE_INCOMPLETE_SEARCH");
                foreach (var file in data.GetProperty("files").EnumerateArray()){
                    if(term!=null && (!file.TryGetProperty("parents",out var parents)||!parents.EnumerateArray().Any(p=>p.GetString()==folderId)))continue;
                    entries.Add(new(Text(file, "id"), Text(file, "name"), Text(file, "mimeType"), long.TryParse(Text(file, "size"), out var length) ? length : 0, DateTimeOffset.TryParse(Text(file, "modifiedTime"), out var time) ? time : null)
                    { CaptureDate = file.TryGetProperty("imageMediaMetadata",out var media) && DateTime.TryParseExact(Text(media,"time"),"yyyy:MM:dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var captured)?DateOnly.FromDateTime(captured):null, ModifiedBy = file.TryGetProperty("lastModifyingUser", out var editor) && editor.ValueKind == JsonValueKind.Object ? Text(editor, "displayName") : null });}
                Require(entries.Count <= 10000 && pages.Count < 30, "CLOUD_LIST_LIMIT"); next = Text(data, "nextPageToken"); Require(next.Length == 0 || pages.Add(next), "CLOUD_PAGE_INVALID");
            } while (next.Length > 0);
        }
        if(parts.Length>1)entries=entries.DistinctBy(e=>e.Id).ToList();
        DriveBoundary.Entries(entries);
        if(term!=null && !known.ContainsKey(folderId))return entries.Where(DriveBoundary.Visible).ToArray();
        children[folderId] = entries.Where(DriveBoundary.Visible).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in entries.Where(DriveBoundary.Visible)) known[entry.Id] = entry;
        var reachable = new HashSet<string>(StringComparer.Ordinal) { driveRoot }; var queue = new Queue<string>(); queue.Enqueue(driveRoot);
        while (queue.TryDequeue(out var current)) if (children.TryGetValue(current, out var descendants)) foreach (var id in descendants) if (reachable.Add(id)) queue.Enqueue(id);
        foreach (var stale in known.Keys.Where(id => !reachable.Contains(id)).ToArray()) { known.Remove(stale); children.Remove(stale); }
        Require(known.Count <= 20000, "CLOUD_LIST_LIMIT");
        return entries.Where(DriveBoundary.Visible).OrderByDescending(x => x.IsFolder).ThenBy(x => x.Name).ToArray();
    }
    public Task DownloadDriveAsync(string fileId, Stream destination, CancellationToken ct)=>DownloadDriveAsync(fileId,destination,ct,long.MaxValue);
    public async Task DownloadDriveAsync(string fileId, Stream destination, CancellationToken ct, long maximumBytes)
    {
        var lease=await Run("drive.download",token=>{
            Require(Status.DriveConnected,"GOOGLE_SIGN_IN_REQUIRED");
            Require(known.TryGetValue(fileId,out var entry) && !entry.IsFolder,"DRIVE_SELECTION_REQUIRED");
            var export=ProjectFileNames.Export(entry!.MimeType);
            Require(export!=null || !entry.MimeType.StartsWith("application/vnd.google-apps.",StringComparison.Ordinal),"DRIVE_EXPORT_NOT_SUPPORTED");
            var url=FilesUrl+"/"+Uri.EscapeDataString(fileId)+(export is {} format?"/export?mimeType="+Uri.EscapeDataString(format.Mime):"?alt=media&supportsAllDrives=true");
            return Task.FromResult((url,bearer:driveToken,stop:CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token,session.Token)));
        },ct);
        using(lease.stop)
        {
            var token=lease.stop.Token;
            for(int attempt=0;;attempt++){
                using var request=new HttpRequestMessage(HttpMethod.Get,lease.url);
                request.Headers.Authorization=new("Bearer",lease.bearer);
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
                if(await Retry(response,attempt,token))continue;
                Require(response.IsSuccessStatusCode,"DRIVE_DOWNLOAD_DENIED");
                using var stream=await response.Content.ReadAsStreamAsync(token);
                await CopyBounded(stream,destination,maximumBytes,token);return;
            }
        }
    }
}
