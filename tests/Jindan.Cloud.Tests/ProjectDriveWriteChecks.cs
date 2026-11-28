using System.Net;
using System.Text.Json;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Cloud;

internal static class ProjectDriveWriteChecks
{
    public static async Task Run(Action<bool,string> check,string logRoot)
    {
        var fake=new DriveFixture();
        bool deny=true;int upgrades=0;
        Task Browser(Uri uri){
            var q=System.Web.HttpUtility.ParseQueryString(uri.Query);
            bool write=q["scope"]=="https://www.googleapis.com/auth/drive";
            if(write)upgrades++;
            _=Task.Run(async()=>{
                using var loopback=new HttpClient();
                using var reply=await loopback.GetAsync(q["redirect_uri"]+"?state="+q["state"]+(write&&deny?"&error=access_denied":"&code="+(write?"write":"read")));
            });
            return Task.CompletedTask;
        }
        var vault=new DriveGrantVault(Path.Combine(logRoot,"grants"),"synthetic-member");
        using var cloud=new CloudReadService71(handler:fake,browser:Browser){GrantVault=vault};
        async Task Refuses(Func<Task> operation,string code){
            var before=fake.Mutations;
            try{await operation();throw new Exception("Accepted "+code);}
            catch(CloudConnectionException error){check(error.Message==code && before==fake.Mutations,code+" before remote mutation");}
        }
        await cloud.ConnectDriveAsync("test.apps.googleusercontent.com","synthetic","root",default);
        await cloud.ListDriveAsync(null,default);
        await Refuses(()=>cloud.CreateFolderAsync(null,"폴더",default),"GOOGLE_AUTH_CANCELLED");
        check((await cloud.ListDriveAsync(null,default)).Any(e=>e.Id=="a"),"denying incremental consent preserves reads");
        deny=false;
        await cloud.CreateFolderAsync(null,"폴더",default);
        var rows=await cloud.ListDriveAsync(null,default);var created=rows.Single(e=>e.Name=="폴더");
        await Refuses(()=>cloud.RenameAsync("a","",default),"DRIVE_INVALID_NAME");
        await Refuses(()=>cloud.RenameAsync("a","a/b",default),"DRIVE_INVALID_NAME");
        await Refuses(()=>cloud.RenameAsync("a","폴더",default),"DRIVE_NAME_TAKEN");
        await cloud.RenameAsync(created.Id,"수정",default);
        check((await cloud.ListDriveAsync(null,default)).Any(e=>e.Name=="수정"),"create and inline rename metadata");
        await cloud.ListDriveAsync("a",default);
        await Refuses(()=>cloud.MoveAsync("a","b",default),"DRIVE_MOVE_INVALID");
        await Refuses(()=>cloud.MoveAsync("a",null,default),"DRIVE_MOVE_INVALID");
        await Refuses(()=>cloud.TrashAsync("root",default),"DRIVE_PROTECTED");
        await Refuses(()=>cloud.TrashAsync("json",default),"DRIVE_PROTECTED");
        await Refuses(()=>cloud.MoveAsync("a","foreign",default),"DRIVE_FOLDER_SCOPE");
        fake.Nodes["b"]=fake.Nodes["b"] with {Parent="foreign"};
        await Refuses(()=>cloud.MoveAsync(created.Id,"b",default),"DRIVE_FOLDER_SCOPE");
        fake.Nodes["b"]=fake.Nodes["b"] with {Parent="a"};
        await cloud.MoveAsync(created.Id,"a",default);
        check((await cloud.ListDriveAsync("a",default)).Any(e=>e.Id==created.Id),"move reconciles source and destination");
        await cloud.TrashAsync(created.Id,default);check(fake.Nodes[created.Id].Trashed,"trash sets trashed without deleting");
        var removed=await cloud.ProjectTrashAsync(default);
        check(removed.Any(r=>r.Entry.Id==created.Id) && removed.All(r=>r.Entry.Id!="foreign"),"trash view follows reachable project folders");
        check(!await cloud.RestoreProjectItemAsync(created.Id,default) && !fake.Nodes[created.Id].Trashed,"restore retains original folder");
        await cloud.ListDriveAsync("a",default);await cloud.TrashAsync(created.Id,default);fake.Nodes[created.Id]=fake.Nodes[created.Id] with{Parent=""};
        check(await cloud.RestoreProjectItemAsync(created.Id,default) && fake.Nodes[created.Id].Parent=="root","restore a marked orphan to project root");
        await cloud.ListDriveAsync(null,default);await cloud.MoveAsync(created.Id,"a",default);await cloud.ListDriveAsync("a",default);await cloud.TrashAsync(created.Id,default);fake.Nodes["a"]=fake.Nodes["a"] with{Trashed=true};
        check((await cloud.ProjectTrashAsync(default)).Any(e=>e.Entry.Id==created.Id) && await cloud.RestoreProjectItemAsync(created.Id,default),"explicitly trashed child of a deleted folder restores to the root");
        fake.Nodes["a"]=fake.Nodes["a"] with{Trashed=false};
        var searchRows=await cloud.SearchFolderListingAsync("root","자료",default);
        check(!searchRows.Any(x=>x.Id=="foreign")&&searchRows.Any(x=>x.Id=="file"),"project search rejects an injected outside parent and returns the root member");
        await Refuses(()=>cloud.SearchFolderListingAsync("foreign","자료",default),"DRIVE_FOLDER_SCOPE");
        var state=await cloud.InspectFileAsync("file",default);
        await cloud.MarkFileAsync("file","fixture-marker","가상 사용자",false,default);
        var marked=await cloud.InspectFileAsync("file",default);
        check(marked.OtherEditor("another",DateTimeOffset.UtcNow) && !marked.OtherEditor("another",DateTimeOffset.UtcNow.AddHours(13)),"editing advisory expires");
        await Refuses(()=>cloud.RestoreRevisionAsync("file","1",state.Revision,default),"DRIVE_EDITING");
        await cloud.MarkFileAsync("file","fixture-marker","가상 사용자",true,default);
        using(var edit=new MemoryStream([10,20])){
            await Refuses(()=>cloud.UpdateFileContentAsync("file","old",edit,default),"DRIVE_CONFLICT");
            var updated=await cloud.UpdateFileContentAsync("file",state.Revision,edit,default);
            check(updated.Revision!=state.Revision && fake.Patched.SequenceEqual(new byte[]{10,20}),"conditional same-ID media update");
        }
        check((await cloud.FileVersionsAsync("file",default)).Count==2,"project file version history");
        await cloud.KeepRevisionAsync("file","1",default);
        var pinned=(await cloud.FileVersionsAsync("file",default)).First(v=>v.Revision=="1");
        check(pinned.Kept && pinned.ModifiedBy=="fixture","revision retained with author");
        using(var detached=new MemoryStream()){await cloud.ReadRevisionAsync("file","1",detached,default);check(detached.ToArray().SequenceEqual(new byte[]{31,41}),"immutable earlier revision download");}
        var preRestore=await cloud.InspectFileAsync("file",default);
        await cloud.RestoreRevisionAsync("file","1",preRestore.Revision,default);
        check(fake.Patched.SequenceEqual(new byte[]{31,41}) && (await cloud.InspectFileAsync("file",default)).Revision!=preRestore.Revision,"restore creates a new head");
        await cloud.CopyAsync("file","a",default);
        check(fake.Nodes.Values.Any(n=>n.Name=="자료.txt" && n.Parent=="a"),"file copy under project root");
        var bytes=new byte[6*1024*1024+157];new Random(42).NextBytes(bytes);using var input=new MemoryStream(bytes);
        await Refuses(()=>cloud.UploadAsync(null,"자료.txt",input,null,default),"DRIVE_NAME_TAKEN");
        var unique=ProjectFileNames.Available("자료.txt",["자료.txt","자료 (1).txt"]);
        fake.HoldUpload=true;
        var upload=cloud.UploadAsync(null,unique,input,null,default);
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check((await cloud.ListDriveAsync("a",default).WaitAsync(TimeSpan.FromSeconds(4))).Count>0,"browse while remote upload session is active");
        fake.Continue.SetResult();await upload;

        check(unique=="자료 (2).txt" && fake.Probes==1 && fake.Upload.ToArray().SequenceEqual(input.ToArray()),"resumable upload recovers acknowledged offset after 503 and preserves bytes");
        input.Position=0;
        var latest=await cloud.InspectFileAsync("file",default);
        await cloud.UpdateFileContentAsync("file",latest.Revision,input,default);
        check(fake.VersionUpload.ToArray().SequenceEqual(bytes),"large same-ID save uses a conditional resumable session");
        using var cancel=new CancellationTokenSource();
        fake.CancelAtChunk=cancel;
        try{await cloud.UploadAsync(null,"cancel.bin",input,null,cancel.Token);throw new Exception("cancel ignored");}
        catch(OperationCanceledException){check(cancel.IsCancellationRequested,"upload cancellation stops outstanding HTTP request");}
        static IEnumerable<JsonElement> ReadRows(string path){
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            using var reader=new StreamReader(stream);
            while(reader.ReadLine() is {} line){using var json=JsonDocument.Parse(line);yield return json.RootElement.Clone();}
        }
        static IEnumerable<string> Values(JsonElement e) => e.ValueKind switch{
            JsonValueKind.Object=>e.EnumerateObject().SelectMany(p=>Values(p.Value)),
            JsonValueKind.Array=>e.EnumerateArray().SelectMany(Values),
            JsonValueKind.String=>[e.GetString()!],_=>[]
        };
        var logs=Directory.GetFiles(logRoot,"*.jsonl").SelectMany(ReadRows).ToArray();
        var operations=logs.Where(e=>e.GetProperty("event").GetString()=="drive.upload").ToArray();
        check(operations.Any(e=>e.GetProperty("phase").GetString()=="success" && e.GetProperty("ctx").GetProperty("bytes").GetInt64()==bytes.Length) &&
            operations.Any(e=>e.GetProperty("phase").GetString()=="cancelled") &&
            !logs.SelectMany(Values).Any(value=>new[]{"자료.txt","fake-write","test.apps.googleusercontent.com","cancel.bin"}.Any(value.Contains)),
            "diagnostics report transfer sizes and cancellation without names, client IDs or tokens");
        using(var resumed=new CloudReadService71(handler:new DriveFixture(),browser:_=>throw new Exception("unexpected consent")){GrantVault=vault}){
            await resumed.ConnectDriveAsync("test.apps.googleusercontent.com","synthetic","root",default);
            check(resumed.Status.DriveConnected && vault.Read("other-client")==null && new DriveGrantVault(Path.Combine(logRoot,"grants"),"other-member").Read("test.apps.googleusercontent.com")==null,"DPAPI silent refresh scoped to app member and client");
        }
        await BoardResourceChecks(check,vault);
        var closingWorkspace=new DriveGrantVault(Path.Combine(logRoot,"grants"),"synthetic-member");
        vault.Forget();
        try{closingWorkspace.Save(new("test.apps.googleusercontent.com","stale-token",true));throw new Exception("late token resurrected");}
        catch(OperationCanceledException){check(true,"late refresh cannot recreate a logged-out grant");}
        check(vault.Read("test.apps.googleusercontent.com")==null,"explicit logout forgets grant");
        check(upgrades==2,"one accepted write consent reused for subsequent mutations");
    }

    static async Task BoardResourceChecks(Action<bool,string> check,DriveGrantVault vault)
    {
        var fake=new DriveFixture { BoardMode=true };
        using var cloud=new CloudReadService71(handler:fake,browser:_=>throw new Exception("unexpected consent")){GrantVault=vault};
        await cloud.ConnectDriveAsync("test.apps.googleusercontent.com","synthetic","root",default);
        var first=cloud.BoardUploads();var second=cloud.BoardUploads();
        using var bytes=new MemoryStream([11,12]);
        var a=await first.UploadAsync("first.pdf",bytes,default);var b=await second.UploadAsync("next.pdf",bytes,default);
        var system=fake.Nodes.Single(n=>n.Value.Name==".system").Key;
        var folder=fake.Nodes.Single(n=>n.Value.Name=="resources").Key;
        check(fake.Nodes[system].Parent=="root" && fake.Nodes[folder].Parent==system && fake.Nodes[a.Id].Parent==folder,"board uploads create exactly the two shared folders and use their direct child");
        fake.Nodes[folder]=fake.Nodes[folder] with{Name="ReSoUcEs"};
        using var copy=new MemoryStream();await cloud.BoardDownloadAsync(a.Id,copy,default);
        check(copy.ToArray().SequenceEqual(bytes.ToArray()),"board attachment downloads from legacy resource directory");
        async Task Refused(Task action){try{await action;throw new Exception("accepted outside board resources");}catch(CloudConnectionException e){check(e.Message=="DRIVE_FOLDER_SCOPE","dedicated board boundary rejects outside or ambiguous path");}}
        await Refused(cloud.BoardDownloadAsync("file",Stream.Null,default));
        fake.Nodes["duplicate"]=new("resources",system);
        await Refused(first.RollbackAsync(default));fake.Nodes.Remove("duplicate");
        fake.Nodes[a.Id]=fake.Nodes[a.Id] with{Parent="a"};await Refused(first.RollbackAsync(default));
        fake.Nodes[a.Id]=fake.Nodes[a.Id] with{Parent=folder};
        second.Accept();await first.RollbackAsync(default);await second.RollbackAsync(default);
        await first.RollbackAsync(default);
        check(fake.Nodes[a.Id].Trashed && !fake.Nodes[b.Id].Trashed && !fake.Nodes["file"].Trashed,"rollback touches only an unaccepted upload in its own compose session");
    }

    sealed record Node(string Name,string Parent,bool Folder=true,bool Trashed=false);
    sealed class DriveFixture:HttpMessageHandler
    {
        public bool BoardMode;
        readonly Dictionary<string,byte[]> media=new();
        public int Mutations,Probes;
        public readonly Dictionary<string,Node> Nodes=new(){
            ["root"]=new("Root",""),["a"]=new("A","root"),["b"]=new("B","a"),["json"]=new("json","root"),
            ["foreign"]=new("Outside",""),["file"]=new("자료.txt","root",false)
        };
        public readonly MemoryStream Upload=new(), VersionUpload=new();
        readonly Dictionary<string,Dictionary<string,string?>> props=new();
        public byte[] Patched=[];int revision=1;
        bool injected,rateLimited,pinned;
        public bool HoldUpload;
        public CancellationTokenSource? CancelAtChunk;
        public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously),Continue=new(TaskCreationOptions.RunContinuationsAsynchronously);
        static HttpResponseMessage Json(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data))};
        object FileRow(string id,Node n)=>new{id,name=n.Name,mimeType=n.Folder?DriveEntry.FolderMime:"text/plain",parents=n.Parent==""?Array.Empty<string>():[n.Parent],trashed=n.Trashed,headRevisionId=revision.ToString(),appProperties=props.GetValueOrDefault(id)??new Dictionary<string,string?>()};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            var uri=r.RequestUri!;var q=System.Web.HttpUtility.ParseQueryString(uri.Query);var path=uri.AbsolutePath;
            if(uri.Host=="oauth2.googleapis.com"){
                var code=System.Web.HttpUtility.ParseQueryString(await r.Content!.ReadAsStringAsync(ct))["code"];
                code??="write";return Json(new{refresh_token="synthetic-refresh-"+code,access_token="fake-"+code,scope="https://www.googleapis.com/auth/drive"+(code=="read"?".readonly":""),expires_in=3600});
            }
            if(uri.Host!="www.googleapis.com")throw new Exception("unexpected remote host in fixture");
            if(r.Method==HttpMethod.Get){
                if(BoardMode && q["alt"]=="media")return new(HttpStatusCode.OK){Content=new ByteArrayContent(media[path.Split('/').Last()])};
                if(path.EndsWith("/revisions"))return Json(new{revisions=new[]{new{id="1",size="2",keepForever=pinned,lastModifyingUser=new{displayName="fixture"}},new{id="2",size="2",keepForever=false,lastModifyingUser=new{displayName="fixture"}}}});
                if(path.EndsWith("/revisions/1") && q["alt"]=="media")return new(pinned?HttpStatusCode.OK:HttpStatusCode.Forbidden){Content=new ByteArrayContent([31,41])};
                if(path=="/drive/v3/files"){
                    if(q["q"]!.Contains("name contains"))return Json(new{files=Nodes.Where(kv=>kv.Key=="foreign" || kv.Value.Parent=="root").Select(kv=>FileRow(kv.Key,kv.Value))});
                    if(q["q"]!.StartsWith("trashed=true and appProperties"))return Json(new{files=Nodes.Where(v=>v.Value.Trashed && props.ContainsKey(v.Key)).Select(v=>FileRow(v.Key,v.Value))});
                    var folder=q["q"]!.Split('\'')[1];
                    return Json(new{files=Nodes.Where(kv=>kv.Value.Parent==folder && (q["q"]!.Contains("or mimeType")?kv.Value.Trashed||kv.Value.Folder:!kv.Value.Trashed)).Select(kv=>FileRow(kv.Key,kv.Value))});
                }
                var id=path.Split('/').Last();var metadata=Json(FileRow(id,Nodes[id]));metadata.Headers.ETag=new(JsonSerializer.Serialize(revision.ToString()));return metadata;
            }
            Mutations++;
            if(BoardMode&&r.Method==HttpMethod.Put){
                var id=q["upload_id"]!;media[id]=await r.Content!.ReadAsByteArrayAsync(ct);return Json(new{id});
            }
            if(q["upload_id"]=="revision" && r.Method==HttpMethod.Put){
                if(r.Headers.IfMatch.Single().Tag!=JsonSerializer.Serialize(revision.ToString()))return new(HttpStatusCode.PreconditionFailed);
                var chunk=await r.Content!.ReadAsByteArrayAsync(ct);VersionUpload.Write(chunk);
                if(VersionUpload.Length==r.Content.Headers.ContentRange!.Length){revision++;return Json(FileRow("file",Nodes["file"]));}
                var ack=new HttpResponseMessage((HttpStatusCode)308);ack.Headers.TryAddWithoutValidation("Range","bytes=0-"+(VersionUpload.Length-1));return ack;
            }
            if(r.Method==HttpMethod.Put){
                CancelAtChunk?.Cancel();ct.ThrowIfCancellationRequested();
                if(HoldUpload){Started.TrySetResult();await Continue.Task.WaitAsync(ct);}
                if(r.Content!.Headers.ContentRange?.From==null)Probes++;
                else{
                    var chunk=await r.Content.ReadAsByteArrayAsync(ct);
                    if(r.Content.Headers.ContentRange.From!=Upload.Length)throw new Exception("wrong resume offset");
                    if(!injected){injected=true;Upload.Write(chunk,0,417);return new(HttpStatusCode.ServiceUnavailable);}
                    Upload.Write(chunk);if(Upload.Length==r.Content.Headers.ContentRange.Length)return Json(new{id="uploaded"});
                }
                var ack=new HttpResponseMessage((HttpStatusCode)308);ack.Headers.TryAddWithoutValidation("Range","bytes=0-"+(Upload.Length-1));return ack;
            }
            if(r.Headers.Authorization?.Parameter!="fake-write")throw new Exception("write without upgraded token");
            if(path.EndsWith("/revisions/1") && r.Method==HttpMethod.Patch){pinned=true;return Json(new{});}
            if(path.StartsWith("/upload/") && r.Method==HttpMethod.Patch){
                if(r.Headers.IfMatch.Single().Tag!=JsonSerializer.Serialize(revision.ToString()))return new(HttpStatusCode.PreconditionFailed);
                if(q["uploadType"]=="resumable"){
                    var session=Json(new{});session.Headers.Location=new Uri("https://www.googleapis.com/upload/drive/v3/files/file?upload_id=revision");return session;
                }
                Patched=await r.Content!.ReadAsByteArrayAsync(ct);revision++;return Json(FileRow("file",Nodes["file"]));
            }
            using var content=JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));var data=content.RootElement;
            if(path.StartsWith("/upload/")){
                if(BoardMode){
                    string id="upload-"+Mutations;
                    Nodes[id]=new(data.GetProperty("name").GetString()!,data.GetProperty("parents")[0].GetString()!,false);
                    var session=Json(new{});session.Headers.Location=new Uri("https://www.googleapis.com/upload/drive/v3/files?upload_id="+id);return session;
                }
                if(!rateLimited){rateLimited=true;return new(HttpStatusCode.TooManyRequests);}
                var reply=Json(new{});reply.Headers.Location=new Uri("https://www.googleapis.com/upload/drive/v3/files?upload_id=fake");return reply;
            }
            if(path.EndsWith("/copy")){Nodes["copy"]=new(data.GetProperty("name").GetString()!,data.GetProperty("parents")[0].GetString()!,false);return Json(new{id="copy"});}
            if(r.Method==HttpMethod.Post){Nodes.Add(BoardMode?"folder-"+Mutations:"new",new(data.GetProperty("name").GetString()!,data.GetProperty("parents")[0].GetString()!));}
            else if(r.Method==HttpMethod.Patch){
                var id=path.Split('/').Last();var node=Nodes[id];
                if(data.TryGetProperty("name",out var name))node=node with{Name=name.GetString()!};
                if(data.TryGetProperty("trashed",out var trash))node=node with{Trashed=trash.GetBoolean()};
                if(q["addParents"] is {} folder){if(node.Parent!="" && q["removeParents"]!=node.Parent)throw new Exception();node=node with{Parent=folder};}
                if(data.TryGetProperty("appProperties",out var app)){
                    if(!props.TryGetValue(id,out var dict))props[id]=dict=new();
                    foreach(var kv in app.EnumerateObject())dict[kv.Name]=kv.Value.GetString();
                }
                Nodes[id]=node;
            }else throw new Exception("unexpected mutation");
            return Json(new{id="new"});
        }
    }
}
