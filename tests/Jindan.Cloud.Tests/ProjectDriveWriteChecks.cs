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
        using var cloud=new CloudReadService71(handler:fake,browser:Browser);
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
        var bytes=new byte[6*1024*1024+157];new Random(42).NextBytes(bytes);using var input=new MemoryStream(bytes);
        await Refuses(()=>cloud.UploadAsync(null,"자료.txt",input,null,default),"DRIVE_NAME_TAKEN");
        var unique=ProjectFileNames.Available("자료.txt",["자료.txt","자료 (1).txt"]);
        fake.HoldUpload=true;
        var upload=cloud.UploadAsync(null,unique,input,null,default);
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check((await cloud.ListDriveAsync("a",default).WaitAsync(TimeSpan.FromSeconds(4))).Count>0,"browse while remote upload session is active");
        fake.Continue.SetResult();await upload;

        check(unique=="자료 (2).txt" && fake.Probes==1 && fake.Upload.ToArray().SequenceEqual(input.ToArray()),"resumable upload recovers acknowledged offset after 503 and preserves bytes");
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
        check(upgrades==2,"one accepted write consent reused for subsequent mutations");
    }

    sealed record Node(string Name,string Parent,bool Folder=true,bool Trashed=false);
    sealed class DriveFixture:HttpMessageHandler
    {
        public int Mutations,Probes;
        public readonly Dictionary<string,Node> Nodes=new(){
            ["root"]=new("Root",""),["a"]=new("A","root"),["b"]=new("B","a"),["json"]=new("json","root"),
            ["foreign"]=new("Outside",""),["file"]=new("자료.txt","root",false)
        };
        public readonly MemoryStream Upload=new();
        bool injected,rateLimited;
        public bool HoldUpload;
        public CancellationTokenSource? CancelAtChunk;
        public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously),Continue=new(TaskCreationOptions.RunContinuationsAsynchronously);
        static HttpResponseMessage Json(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data))};
        object FileRow(string id,Node n)=>new{id,name=n.Name,mimeType=n.Folder?DriveEntry.FolderMime:"text/plain",parents=n.Parent==""?Array.Empty<string>():[n.Parent],trashed=n.Trashed};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            var uri=r.RequestUri!;var q=System.Web.HttpUtility.ParseQueryString(uri.Query);var path=uri.AbsolutePath;
            if(uri.Host=="oauth2.googleapis.com"){
                var code=System.Web.HttpUtility.ParseQueryString(await r.Content!.ReadAsStringAsync(ct))["code"];
                return Json(new{access_token="fake-"+code,scope="https://www.googleapis.com/auth/drive"+(code=="read"?".readonly":""),expires_in=3600});
            }
            if(uri.Host!="www.googleapis.com")throw new Exception("unexpected remote host in fixture");
            if(r.Method==HttpMethod.Get){
                if(path=="/drive/v3/files"){
                    var folder=q["q"]!.Split('\'')[1];
                    return Json(new{files=Nodes.Where(kv=>kv.Value.Parent==folder&&!kv.Value.Trashed).Select(kv=>FileRow(kv.Key,kv.Value))});
                }
                var id=path.Split('/').Last();return Json(FileRow(id,Nodes[id]));
            }
            Mutations++;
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
            using var content=JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));var data=content.RootElement;
            if(path.StartsWith("/upload/")){
                if(!rateLimited){rateLimited=true;return new(HttpStatusCode.TooManyRequests);}
                var reply=Json(new{});reply.Headers.Location=new Uri("https://www.googleapis.com/upload/drive/v3/files?upload_id=fake");return reply;
            }
            if(r.Method==HttpMethod.Post){Nodes.Add("new",new(data.GetProperty("name").GetString()!,data.GetProperty("parents")[0].GetString()!));}
            else if(r.Method==HttpMethod.Patch){
                var id=path.Split('/').Last();var node=Nodes[id];
                if(data.TryGetProperty("name",out var name))node=node with{Name=name.GetString()!};
                if(data.TryGetProperty("trashed",out var trash))node=node with{Trashed=trash.GetBoolean()};
                if(q["addParents"] is {} folder){if(q["removeParents"]!=node.Parent)throw new Exception();node=node with{Parent=folder};}
                Nodes[id]=node;
            }else throw new Exception("unexpected mutation");
            return Json(new{id="new"});
        }
    }
}
