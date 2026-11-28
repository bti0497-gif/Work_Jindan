using System.Text.Json;
using Jindan.Contracts;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    static TeamMember Profile(JsonElement d){
        var f=d.GetProperty("fields");return new(Text(d,"name").Split('/')[^1],Field(f,"person_id"),Field(f,"name"),Field(f,"position"),
            f.TryGetProperty("userLevel",out var role)&&Text(role,"integerValue")=="0",Boolean77(f,"isActive"),Text(d,"updateTime"));
    }
    public Task<IReadOnlyList<TeamMember>> MembersAsync(CancellationToken ct)=>Community<IReadOnlyList<TeamMember>>("members","member.list",0,async token=>{
        await Admin(token);return (await Documents("jindan_members",token,true)).Select(Profile).OrderBy(m=>m.Name).ToArray();
    },ct);
    async Task ChangeMemberFields(TeamMember m,Dictionary<string,object> fields,List<object> writes,CancellationToken ct)
    {
        RequireProjectId77(m.Uid);
        var doc=await OptionalDocument77("jindan_members",m.Uid,ct);Require(doc.HasValue && Text(doc.Value,"updateTime")==m.Version && m.Version!="","WORK_CONFLICT");
        var old=Profile(doc!.Value);
        Require(old.Login==m.Login && (m.Uid!=Member75.Uid || old.Admin==m.Admin&&old.Active==m.Active),"WORK_FORBIDDEN");
        fields["updatedAt"]=String77(Now());writes.Add(CommunityWrite("jindan_members",m.Uid,fields,m.Version));
    }
    public Task ActivateMembersAsync(IReadOnlyList<TeamMember> members,bool active,CancellationToken ct)=>Community("members","member.activate",members.Count,async token=>{
        await Admin(token);Require(members.Count is >0 and <=500 && members.Select(m=>m.Uid).Distinct().Count()==members.Count,"WORK_BATCH_LIMIT");
        var writes=new List<object>();
        foreach(var m in members)await ChangeMemberFields(m with{Active=active},new(){["isActive"]=new{booleanValue=active}},writes,token);
        await CommitWork(writes,token);return true;
    },ct);
    string AuthUrl(string op)=>"https://identitytoolkit.googleapis.com/v1/accounts:"+op+"?key="+Uri.EscapeDataString(boardApiKey);
    static object Credentials(string login,string raw)=>new{email="id-"+Hash("work-jindan:id:v1:"+login)+"@work-jindan.internal",
        password=Hash("work-jindan:password:v1:"+login+":"+raw),returnSecureToken=true};
    public Task SaveMemberAsync(TeamMember m,string initial,CancellationToken ct)=>Community("members","member.save",1,async token=>{
        await Admin(token);Require(!string.IsNullOrWhiteSpace(m.Name)&&!string.IsNullOrWhiteSpace(m.Login),"WORK_INPUT_INVALID");
        var fields=new Dictionary<string,object>{["name"]=String77(m.Name.Trim()),["position"]=String77(m.Position),["userLevel"]=new{integerValue=m.Admin?"0":"2"},["isActive"]=new{booleanValue=m.Active}};
        if(m.Uid!=""){
            var writes=new List<object>();await ChangeMemberFields(m,fields,writes,token);await CommitWork(writes,token);return true;
        }
        Require(m.Version=="" && m.Active && initial.Length>0,"WORK_INPUT_INVALID");
        var secondary=await JsonAsync(AuthUrl("signUp"),null,Credentials(m.Login.Trim(),initial),token);
        var uid=Text(secondary,"localId");RequireProjectId77(uid);Require(uid!=Member75.Uid,"WORK_FORBIDDEN");
        fields["uid"]=String77(uid);fields["person_id"]=String77(m.Login.Trim());fields["updatedAt"]=fields["createdAt"]=String77(Now());
        try{await CommitWork([CommunityWrite("jindan_members",uid,fields,"")],token);}
        catch{
            // A lost commit response must not delete an account whose profile was committed.
            var stored=await OptionalDocument77("jindan_members",uid,token);
            if(stored.HasValue && Profile(stored.Value).Login==m.Login.Trim())return true;
            if(!stored.HasValue)await JsonAsync(AuthUrl("delete"),null,new{idToken=Text(secondary,"idToken")},token);
            throw;
        }
        return true;
    },ct);
    public Task ChangeOwnPasswordAsync(string current,string next,CancellationToken ct)=>Community("members","member.password",1,async token=>{
        await CheckMember(token);Require(current.Length>0&&next.Length>=4,"WORK_INPUT_INVALID");
        var verified=await JsonAsync(AuthUrl("signInWithPassword"),null,Credentials(Member75.PersonId,current),token);
        Require(Text(verified,"localId")==Member75.Uid,"WORK_FORBIDDEN");
        var updated=await JsonAsync(AuthUrl("update"),null,new{idToken=Text(verified,"idToken"),password=Hash("work-jindan:password:v1:"+Member75.PersonId+":"+next),returnSecureToken=true},token);
        Require(Text(updated,"idToken").Length>0 && Text(updated,"localId")==Member75.Uid,"FIREBASE_RESPONSE_INVALID");
        boardToken=Text(updated,"idToken");boardExpiry=Expiry(updated);return true;
    },ct);
}
