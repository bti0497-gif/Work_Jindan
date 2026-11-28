using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    const string Projects="jindan_projects", Processes="jindan_processes";
    static string Collection(WorkKind kind)=>kind==WorkKind.Project?Projects:Processes;

    ManagedWork ManagementRow(JsonElement doc,WorkKind kind){
        var f=doc.GetProperty("fields");
        string Get(string key)=>Field(f,key);
        bool ownPerson=Get("authorId")==Member75.PersonId;
        bool edit=kind==WorkKind.Project ? ownPerson||Get("ownerUid")==Member75.Uid||Member75.Role=="admin" : ownPerson;
        return new(Text(doc,"name").Split('/')[^1],Get("projectId"),Get("title"),Get("startDate"),Get("endDate"),Get("content"),
            Get("author"),Get("createdAt"),Get("updatedAt"),Text(doc,"updateTime"),kind==WorkKind.Process && Boolean77(f,"isCompleted"),edit);
    }
    public Task<ManagementList> ManagedListAsync(CancellationToken ct)=>Run("project.list",async token=>{
        await CheckMember(token);
        async Task<ManagedWork[]> Read(string collection,WorkKind kind)=>(await Documents(collection,token,entireWorkList:true))
            .Where(d=>!Boolean77(d.GetProperty("fields"),"deleted")).Select(d=>ManagementRow(d,kind)).ToArray();
        var projects=await Read(Projects,WorkKind.Project);
        var processes=await Read(Processes,WorkKind.Process);
        var ids=projects.Select(p=>p.Id).ToHashSet();
        return new ManagementList(projects.OrderByDescending(p=>p.Created).ToArray(),processes.Where(p=>ids.Contains(p.Parent)).OrderBy(p=>p.Start).ToArray());
    },ct);

    public Task SaveManagedAsync(IReadOnlyList<WorkChange> batch,CancellationToken ct){
        Require(batch.Count<=500,"WORK_BATCH_LIMIT");
        Require(batch.All(c=>Enum.IsDefined(c.Kind)&&Enum.IsDefined(c.Action)&&(c.Kind!=WorkKind.Project||(c.Parent==""&&c.Action!=WorkAction.Complete))) && batch.Count>0 && batch.Select(c=>(c.Kind,c.Action,c.Parent)).Distinct().Count()==1 &&
            batch.Select(c=>c.Id).Distinct().Count()==batch.Count,"WORK_INPUT_INVALID");
        var first=batch[0];string module=first.Kind==WorkKind.Project?"projects":"processes";
        string operation=(first.Kind==WorkKind.Project?"project.":"process.")+first.Action.ToString().ToLowerInvariant();
        return Run(operation,async token=>{
            void Log(string phase,string? code=null)=>DiagnosticLog.Write(module,operation,phase,code,ctx:new(){["items"]=batch.Count});
            Log("start");
            try{
                await CheckMember(token);
                if(first.Kind==WorkKind.Process){
                    RequireProjectId77(first.Parent);
                    var parent=await OptionalDocument77(Projects,first.Parent,token);
                    Require(parent.HasValue && !Boolean77(parent.Value.GetProperty("fields"),"deleted"),"PROJECT_NOT_AVAILABLE");
                }
                var writes=new List<object>();
                foreach(var change in batch)await PrepareWorkWrite(change,writes,token);
                Require(writes.Count<=500,"WORK_BATCH_LIMIT");
                if(writes.Count>0)await CommitWork(writes,token);
                Log("success");return true;
            }catch(OperationCanceledException){Log("cancelled","CANCELLED");throw;}
            catch(Exception error){Log("failure",error is CloudConnectionException?error.Message:"CLOUD_REQUEST_FAILED");throw;}
        },ct);
    }

    async Task PrepareWorkWrite(WorkChange c,List<object> writes,CancellationToken ct){
        RequireProjectId77(c.Id);
        var collection=Collection(c.Kind);var current=await OptionalDocument77(collection,c.Id,ct);
        string now=DateTimeOffset.UtcNow.ToString("O");
        string Name(string table)=>$"projects/{boardProject}/databases/(default)/documents/{table}/{c.Id}";
        var fields=new Dictionary<string,object>();
        void Set(string key,string value)=>fields[key]=String77(value);
        if(c.Action is WorkAction.Create or WorkAction.Edit){
            Require(!string.IsNullOrWhiteSpace(c.Title)&&c.Title.EnumerateRunes().Count()<=300&&c.Content.EnumerateRunes().Count()<=600000,"WORK_INPUT_INVALID");
            Require(DateOnly.TryParseExact(c.Start,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)&&
                DateOnly.TryParseExact(c.End,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var end)&&start<=end,"WORK_DATE_INVALID");
            Set("title",c.Title.Trim());Set("startDate",c.Start);Set("endDate",c.End);
            if(c.Kind==WorkKind.Project)Set("content",c.Content);
        }
        if(c.Action==WorkAction.Create){
            if(current is {} existing){
                var row=ManagementRow(existing,c.Kind);
                Require(!Boolean77(existing.GetProperty("fields"),"deleted") && Field(existing.GetProperty("fields"),"ownerUid")==Member75.Uid &&
                    row.Parent==c.Parent&&row.Title==c.Title.Trim()&&row.Start==c.Start&&row.End==c.End&&row.Content==c.Content,"WORK_CONFLICT");return;
            }
            Set("id",c.Id);Set("author",Member75.Name);Set("authorId",Member75.PersonId);Set("ownerUid",Member75.Uid);
            Set("createdAt",now);Set("updatedAt",now);fields["deleted"]=new{booleanValue=false};
            if(c.Kind==WorkKind.Process){Set("projectId",c.Parent);fields["isCompleted"]=new{booleanValue=false};}
            writes.Add(new{update=new{name=Name(collection),fields},currentDocument=new{exists=false}});return;
        }
        Require(current.HasValue,"WORK_CONFLICT");
        var doc=current!.Value;var old=ManagementRow(doc,c.Kind);
        Require(old.Parent==c.Parent,"WORK_PROJECT_SCOPE");
        bool toggle=c.Action==WorkAction.Complete;
        Require(old.CanEdit || c.Kind==WorkKind.Process&&toggle,"WORK_FORBIDDEN");
        if(Boolean77(doc.GetProperty("fields"),"deleted")){Require(c.Action==WorkAction.Delete,"WORK_CONFLICT");return;}
        Require(c.Version.Length>0 && old.Version==c.Version,"WORK_CONFLICT");
        if(toggle)fields["isCompleted"]=new{booleanValue=true};
        else if(c.Action==WorkAction.Delete)fields["deleted"]=new{booleanValue=true};
        Set("updatedAt",now);
        writes.Add(new{update=new{name=Name(collection),fields},updateMask=new{fieldPaths=fields.Keys.ToArray()},currentDocument=new{updateTime=c.Version}});
    }
    async Task CommitWork(List<object> writes,CancellationToken ct,bool distinguishRejection=false){
        using var req=new HttpRequestMessage(HttpMethod.Post,Firestore(boardProject)+":commit"){Content=JsonContent.Create(new{writes})};
        req.Headers.Authorization=new("Bearer",boardToken);
        using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.IsSuccessStatusCode)return;
        string code=response.StatusCode switch{HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed=>"WORK_CONFLICT",HttpStatusCode.Forbidden=>"WORK_FORBIDDEN",_=>"WORK_SAVE_FAILED"};
        if(response.StatusCode==HttpStatusCode.BadRequest){
            using var bytes=new MemoryStream();using var stream=await response.Content.ReadAsStreamAsync(ct);await CopyBounded(stream,bytes,65536,ct);
            if(bytes.Length>0){using var json=JsonDocument.Parse(bytes.ToArray());if(json.RootElement.TryGetProperty("error",out var error)&&Text(error,"status") is "FAILED_PRECONDITION" or "ABORTED" or "ALREADY_EXISTS")code="WORK_CONFLICT";}
        }
        if(distinguishRejection && code=="WORK_SAVE_FAILED" && (int)response.StatusCode is >=400 and <500 && response.StatusCode!=HttpStatusCode.RequestTimeout)
            code="BOARD_SAVE_REJECTED";
        throw new CloudConnectionException(code);
    }
}
