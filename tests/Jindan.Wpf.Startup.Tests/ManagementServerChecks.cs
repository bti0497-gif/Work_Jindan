using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Infrastructure.Cloud;

internal sealed partial class ManagementServerChecks : HttpMessageHandler
{
    readonly Dictionary<string,JsonObject> docs=[];
    string person="member";bool admin,active=true,offline,race;
    int sequence;
    static HttpResponseMessage Reply(object value)=>new(HttpStatusCode.OK){Content=JsonContent.Create(value)};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var path=request.RequestUri!.AbsolutePath;
        if(communityMode && await CommunityRequest(request,path,ct) is {} reply)return reply;
        if(path.Contains("signInWithPassword"))return Reply(new{idToken="fake",localId="uid-"+person,expiresIn="3600"});
        if(path.Contains("/jindan_members/"))return Reply(new{fields=new{person_id=new{stringValue=person},name=new{stringValue="합성 작성자"},userLevel=new{integerValue=admin?"0":"1"},isActive=new{booleanValue=active}}});
        if(path.EndsWith("documents:runQuery")){
            var query=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["structuredQuery"]!;
            var filter=query["where"]!["fieldFilter"]!;
            string field=filter["field"]!["fieldPath"]!.ToString();
            var value=filter["value"]!;
            bool permitted=field=="authorId" && value["stringValue"]!.ToString()==person ||
                field=="isPublic" && value["booleanValue"]!.GetValue<bool>();
            if(!permitted)return new(HttpStatusCode.Forbidden);
            return Reply(docs.Where(pair=>pair.Key.StartsWith("jindan_tasks/") && JsonNode.DeepEquals(pair.Value["fields"]![field],value))
                .Select(pair=>new{document=pair.Value}).ToArray());
        }
        if(path.EndsWith("documents:commit")){
            if(offline)return new(HttpStatusCode.ServiceUnavailable);
            var writes=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["writes"]!.AsArray();
            var pending=new Dictionary<string,JsonObject>();
            foreach(var w in writes){
                var update=w!["update"]!;string name=update["name"]!.ToString(),key=name.Split("/documents/")[1];
                docs.TryGetValue(key,out var existing);var condition=w["currentDocument"]!;
                if(race || (condition["updateTime"]!=null ? existing?["updateTime"]?.ToString()!=condition["updateTime"]!.ToString() : existing!=null)){
                    race=false;return new(HttpStatusCode.PreconditionFailed);
                }
                var fields=existing?["fields"]?.DeepClone().AsObject()??new();
                foreach(var field in update["fields"]!.AsObject())fields[field.Key]=field.Value?.DeepClone();
                pending[key]=new(){["name"]=name,["fields"]=fields,["updateTime"]=$"2026-11-01T00:00:{++sequence:00}Z"};
            }
            foreach(var entry in pending)docs[entry.Key]=entry.Value;
            return Reply(new{});
        }
        var keyPath=path.Split("/documents/")[1];
        if(request.Method!=HttpMethod.Get)throw new InvalidOperationException("Unexpected fixture method");
        if(!keyPath.Contains('/'))return Reply(new{documents=docs.Where(x=>x.Key.StartsWith(keyPath+"/")).Select(x=>x.Value).ToArray()});
        if(!docs.TryGetValue(keyPath,out var result))return new(HttpStatusCode.NotFound);
        if(keyPath.StartsWith("jindan_tasks/") && result["fields"]!["isPublic"]!["booleanValue"]!.GetValue<bool>()==false &&
            result["fields"]!["authorId"]!["stringValue"]!.ToString()!=person)return new(HttpStatusCode.Forbidden);
        return Reply(result);
    }
    public static async Task Run(Action<bool,string> check){
        var diag=System.IO.Directory.CreateTempSubdirectory("work-diag-").FullName;
        DiagnosticLog.Start(localDirectory:diag);
        var f=new ManagementServerChecks();
        using var cloud=new CloudReadService71(null,f);
        async Task Login(string who,bool privileged=false){f.person=who;f.admin=privileged;await cloud.ConnectBoardAsync("fixture","fixture",who,"fixture",default);}
        Task Save(params WorkChange[] changes)=>cloud.SaveManagedAsync(changes,default);
        Task<ManagementList> Read()=>cloud.ManagedListAsync(default);
        async Task Reject(Task call,string code){try{await call;throw new InvalidOperationException("unexpected success");}catch(CloudConnectionException e){check(e.Message==code,"management rejection "+code+" (received "+e.Message+")");}}
        await Login("member");
        var project=new WorkChange(WorkKind.Project,WorkAction.Create,"project","","","합성 시설","2026-10-01","2026-12-01","<b>현장 진단</b>");
        await Save(project);await Save(project);
        var row=(await Read()).Projects.Single();
        check(row.CanEdit&&row.Content==project.Content&&row.Author=="합성 작성자","legacy project format and idempotent create");
        var edit=project with{Action=WorkAction.Edit,Version=row.Version,Title="변경 시설"};
        f.offline=true;await Reject(Save(edit),"WORK_SAVE_FAILED");f.offline=false;await Save(edit);
        row=(await Read()).Projects.Single();check(row.Title==edit.Title&&row.Created!=row.Updated,"failed save retries same input; attribution retained");
        await Reject(Save(edit),"WORK_CONFLICT");
        await Reject(Task.Run(()=>Save(edit with{Action=WorkAction.Complete})),"WORK_INPUT_INVALID");
        check(!f.docs["jindan_projects/project"]["fields"]!.AsObject().ContainsKey("isCompleted"),"project documents contain legacy fields only");
        var process=new WorkChange(WorkKind.Process,WorkAction.Create,"phase","project","","현장 조사","2026-10-02","2026-11-01");
        await Reject(Save(process with{End="2026-09-30"}),"WORK_DATE_INVALID");await Save(process,process with{Id="phase2"});
        var phases=(await Read()).Processes;
        var update=process with{Action=WorkAction.Edit,Version=phases.Single(x=>x.Id==process.Id).Version,Title="현장 재조사"};await Save(update);
        await Login("other");
        row=(await Read()).Projects.Single();check(!row.CanEdit,"other member cannot edit project");
        await Reject(Save(edit with{Version=row.Version}),"WORK_FORBIDDEN");
        var others=(await Read()).Processes;
        await Reject(Save(update with{Version=others.Single(x=>x.Id=="phase").Version}),"WORK_FORBIDDEN");
        var batch=others.Select(p=>process with{Id=p.Id,Version=p.Version,Action=WorkAction.Complete}).ToArray();
        await Reject(Save(batch[0],batch[1] with{Version="old"}),"WORK_CONFLICT");check((await Read()).Processes.All(p=>!p.Completed),"stale batch commits no rows");
        f.race=true;await Reject(Save(batch),"WORK_CONFLICT");await Save(batch);
        check((await Read()).Processes.All(p=>p.Completed),"any active member can complete checked processes");
        await Login("admin",true);check((await Read()).Projects.Single().CanEdit,"admin project permission");
        await Login("member");await Save(project with{Id="otherProject"});
        await Reject(Save(update with{Parent="otherProject"}),"WORK_PROJECT_SCOPE");
        foreach(var p in (await Read()).Processes)await Save(process with{Id=p.Id,Action=WorkAction.Delete,Version=p.Version});
        await Save(project with{Action=WorkAction.Delete,Version=row.Version});
        var snapshot=await Read();check(snapshot.Processes.Count==0&&snapshot.Projects.Single().Id=="otherProject"&&f.docs["jindan_projects/project"]["fields"]!["deleted"]!["booleanValue"]!.GetValue<bool>(),"legacy tombstone preserved and hidden");
        await Reject(Task.Run(()=>Save(Enumerable.Repeat(project,501).ToArray())),"WORK_BATCH_LIMIT");
        var task=new TaskEdit("personal",new DateOnly(2026,11,28),"synthetic-task-marker",false,"");
        await cloud.SaveTaskAsync(task,default);await cloud.SaveTaskAsync(task,default);
        await cloud.SaveTaskAsync(task with{Id="shared",IsPublic=true},default);
        var own=await cloud.ReadTasksAsync(default);
        check(own.Count==2 && own.All(t=>t.CanEdit),"private and shared own tasks deduplicated across permitted queries");
        check(f.docs["jindan_tasks/personal"]["fields"]!.AsObject().Select(x=>x.Key).Order().SequenceEqual(
            new[]{"id","author","authorId","ownerUid","createdAt","updatedAt","deleted","date","content","isPublic"}.Order()),"task field set equals Electron schema");
        var shared=task with{Id="shared",Version=own.Single(t=>t.Id=="shared").Version,IsPublic=true};
        await Login("other",true);
        var visible=await cloud.ReadTasksAsync(default);
        check(visible.Count==1 && !visible.Single().CanEdit,"even an administrator sees only another member's public task");
        await Reject(cloud.SaveTaskAsync(task with{Version=own.Single(t=>!t.IsPublic).Version},default),"PROJECT_FILE_ACCESS_DENIED");
        await Reject(cloud.SaveTaskAsync(shared with{Delete=true},default),"WORK_FORBIDDEN");
        await Login("member");f.offline=true;
        await Reject(cloud.SaveTaskAsync(shared with{Content="저장 재시도"},default),"WORK_SAVE_FAILED");f.offline=false;
        await cloud.SaveTaskAsync(shared with{Content="저장 재시도"},default);
        await Reject(cloud.SaveTaskAsync(shared,default),"WORK_CONFLICT");
        var changed=(await cloud.ReadTasksAsync(default)).Single(t=>t.Id=="shared");
        check(changed.Content=="저장 재시도","task update retries without duplication");
        f.race=true;await Reject(cloud.SaveTaskAsync(shared with{Version=changed.Version,Delete=true},default),"WORK_CONFLICT");
        await cloud.SaveTaskAsync(shared with{Version=changed.Version,Delete=true},default);
        check((await cloud.ReadTasksAsync(default)).Count==1 && f.docs["jindan_tasks/shared"]["fields"]!["deleted"]!["booleanValue"]!.GetValue<bool>(),"task logical delete hides row");
        f.active=false;await Reject(Save(project with{Id="blocked"}),"FIREBASE_MEMBER_DISABLED");
        DiagnosticLog.Close();
        var all=string.Join("\n",System.IO.Directory.EnumerateFiles(diag,"*.jsonl").Select(System.IO.File.ReadAllText));
        var decoded=System.Text.RegularExpressions.Regex.Unescape(all);
        check(all.Contains("WORK_CONFLICT")&&all.Contains("process.complete")&&!decoded.Contains("합성 시설")&&!decoded.Contains("현장 재조사")&&!all.Contains("uid-member")&&!all.Contains("synthetic-task-marker"),"diagnostic events keep codes and omit document and identity values");
    }
}
