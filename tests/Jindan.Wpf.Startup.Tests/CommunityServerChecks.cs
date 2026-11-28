using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Infrastructure.Cloud;

internal sealed partial class ManagementServerChecks
{
    bool communityMode,failProfile,secondaryRemoved,lostProfile;
    string? newCredential;
    static string Digest(string s)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    async Task<HttpResponseMessage?> CommunityRequest(HttpRequestMessage r,string path,CancellationToken ct){
        if(path.Contains("accounts:signInWithPassword")){
            var j=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!;
            if(j["password"]!.ToString()!=Digest("work-jindan:password:v1:"+person+":fixture"))return new(HttpStatusCode.BadRequest);
        }
        if(path.Contains("accounts:signUp")){
            var body=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!;
            if(body["password"]!.ToString()!=Digest("work-jindan:password:v1:new-login:synthetic-initial"))throw new InvalidDataException();
            return Reply(new{localId="uid-new",idToken="secondary"});
        }
        if(path.Contains("accounts:delete")){
            secondaryRemoved=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!["idToken"]!.ToString()=="secondary";return Reply(new{});
        }
        if(path.Contains("accounts:update")){
            var b=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!;newCredential=b["password"]!.ToString();return Reply(new{localId="uid-"+person,idToken="fresh",expiresIn="3600"});
        }
        if(path.EndsWith("/jindan_members")&&!admin)return new(HttpStatusCode.Forbidden);
        if(path.EndsWith("/jindan_members/uid-new")){
            if(!admin)return new(HttpStatusCode.Forbidden);
            return docs.TryGetValue("jindan_members/uid-new",out var row)?Reply(row):new(HttpStatusCode.NotFound);
        }
        if(path.EndsWith("documents:runQuery")){
            var query=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!["structuredQuery"]!;
            var collection=query["from"]![0]!["collectionId"]!.ToString();var filter=query["where"]!["fieldFilter"]!;
            var field=filter["field"]!["fieldPath"]!.ToString();var expected=filter["value"]!;
            return Reply(docs.Where(d=>d.Key.StartsWith(collection+"/")&&JsonNode.DeepEquals(d.Value["fields"]![field],expected)).Select(d=>new{document=d.Value}));
        }
        if(path.EndsWith("documents:commit")){
            var ws=JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!["writes"]!.AsArray();
            foreach(var w in ws){
                var u=w!["update"]!;var key=u["name"]!.ToString().Split("/documents/")[1];var fields=u["fields"]!.AsObject();
                if(key.StartsWith("jindan_members/")){
                    if(!admin||failProfile||fields.Any(f=>f.Key.Contains("password",StringComparison.OrdinalIgnoreCase)))return new(HttpStatusCode.Forbidden);
                    if(lostProfile){
                        lostProfile=false;docs[key]=new(){["name"]=u["name"]!.ToString(),["fields"]=fields.DeepClone(),["updateTime"]="v-lost"};
                        throw new HttpRequestException();
                    }
                }
                if(key.StartsWith("jindan_board_posts/")&&docs.TryGetValue(key,out var old)&&!admin&&old["fields"]!["ownerUid"]!["stringValue"]!.ToString()!="uid-"+person)
                    return new(HttpStatusCode.Forbidden);
            }
        }
        return null;
    }
    public static async Task CommunityTests(Action<bool,string> check){
        var logs=Directory.CreateTempSubdirectory("community-private-").FullName;
        DiagnosticLog.Start(localDirectory:logs);
        var f=new ManagementServerChecks{communityMode=true};using var cloud=new CloudReadService71(handler:f);
        async Task Login(string name,bool admin){f.person=name;f.admin=admin;await cloud.ConnectBoardAsync("fixture","fake",name,"fixture",default);}
        async Task Deny(Task task,string code){try{await task;throw new Exception("unexpected success");}catch(CloudConnectionException e){check(e.Message==code,"community refused operation with "+code);}}
        await Login("writer",false);
        var edit=new PostEdit("entry","전체게시판","","합성 글","<b>본문</b>",[new("attachment","시험.pdf",64,"application/pdf")]);
        await cloud.SaveBoardPostAsync(edit,default);var post=(await cloud.ListBoardAsync(edit.Menu,default)).Single();
        check(post.CanEdit && post.Version.Length>0 && post.Attachments.SequenceEqual(edit.Attachments),"board round trip retains HTML, ACL and Drive metadata");
        await cloud.AddBoardCommentAsync(post.Id,"c","의견",default);await cloud.AddBoardCommentAsync(post.Id,"c","의견",default);
        check((await cloud.ListCommentsAsync(post.Id,default)).Count==1,"lost-response comment retry creates one comment");
        await cloud.EnsureBoardAttachmentAsync(post.Id,"attachment",default);await Deny(cloud.EnsureBoardAttachmentAsync(post.Id,"foreign",default),"BOARD_SELECTION_REQUIRED");
        await Login("reader",false);await Deny(cloud.SaveBoardPostAsync(edit with{Version=post.Version,Title="변경"},default),"WORK_FORBIDDEN");
        await Deny(cloud.MembersAsync(default),"WORK_FORBIDDEN");
        using(var raw=new HttpClient(f,false)){using var res=await raw.GetAsync("https://fixture.invalid/documents/jindan_members");check(res.StatusCode==HttpStatusCode.Forbidden,"fake Firestore member collection independently rejects non-admin list");}
        await Login("boss",true);var changed=edit with{Version=post.Version,Title="관리자 수정"};f.offline=true;
        await Deny(cloud.SaveBoardPostAsync(changed,default),"WORK_SAVE_FAILED");f.offline=false;await cloud.SaveBoardPostAsync(changed,default);
        await Deny(cloud.SaveBoardPostAsync(edit with{Version=post.Version},default),"WORK_CONFLICT");
        var latest=(await cloud.ListBoardAsync(edit.Menu,default)).Single();await cloud.SaveBoardPostAsync(changed with{Version=latest.Version,Delete=true},default);
        check((await cloud.ListBoardAsync(edit.Menu,default)).Count==0 && f.docs.ContainsKey("jindan_board_posts/entry"),"logical delete hides board post");
        var legacy=post with{Id="import",CanEdit=false};
        check(await cloud.ImportBoardPostAsync("본사공지",legacy,"former",[new("old-comment","기존 댓글","시험 담당","2025-01-01")],default) &&
            !await cloud.ImportBoardPostAsync("본사공지",legacy,"former",[],default),"admin import preserves a post and skips a duplicate ID");
        check((await cloud.ListBoardAsync("본사공지",default)).Single().Content==legacy.Content &&
            (await cloud.ListCommentsAsync("import",default)).Single().Content=="기존 댓글","legacy post HTML and comments round trip");
        var newMember=new TeamMember("","new-login","시험 회원","팀장",false,true,"");
        f.failProfile=true;await Deny(cloud.SaveMemberAsync(newMember,"synthetic-initial",default),"WORK_FORBIDDEN");f.failProfile=false;
        check(f.secondaryRemoved&&cloud.CurrentUid=="uid-boss","rejected profile deletes only the secondary account");
        f.secondaryRemoved=false;f.lostProfile=true;await cloud.SaveMemberAsync(newMember,"synthetic-initial",default);
        check(!f.secondaryRemoved&&cloud.CurrentUid=="uid-boss","lost committed profile response preserves new account and admin session");
        var m=(await cloud.MembersAsync(default)).Single();await cloud.SaveMemberAsync(m with{Name="새 이름",Position="담당",Admin=true},"",default);
        await Deny(cloud.ActivateMembersAsync([m],false,default),"WORK_CONFLICT");
        m=(await cloud.MembersAsync(default)).Single();await cloud.ActivateMembersAsync([m],false,default);
        m=(await cloud.MembersAsync(default)).Single();check(!m.Active&&m.Admin&&m.Name=="새 이름","member edits and deactivation retained");
        await cloud.ActivateMembersAsync([m],true,default);check((await cloud.MembersAsync(default)).Single().Active,"reactivate a disabled account");
        await Deny(cloud.ChangeOwnPasswordAsync("wrong","synthetic-next",default),"CLOUD_REQUEST_REJECTED");
        await cloud.ChangeOwnPasswordAsync("fixture","synthetic-next",default);check(f.newCredential==Digest("work-jindan:password:v1:boss:synthetic-next"),"own password change reauthenticates and applies Electron transform");
        DiagnosticLog.Close();
        var lines=Directory.GetFiles(logs,"*.jsonl").SelectMany(File.ReadLines).ToArray();
        var output=string.Join("\n",lines.Select(line=>System.Text.Json.JsonSerializer.Serialize(JsonNode.Parse(line),new System.Text.Json.JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping})));
        check(lines.Length>0&&new[]{"합성 글","시험 회원","시험.pdf","synthetic-initial","synthetic-next","@work-jindan.internal",f.newCredential!}.All(v=>!output.Contains(v,StringComparison.Ordinal)),"community diagnostics omit identity, document content, filenames and credentials");
        Directory.Delete(logs,true);
    }
}
