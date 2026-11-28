using System.Text;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    string boardApiKey="";
    public bool IsTeamAdmin => Status.BoardConnected && member75?.Role=="admin";
    public string CurrentUid => Member75.Uid;

    async Task<T> Community<T>(string module,string operation,int count,Func<CancellationToken,Task<T>> action,CancellationToken ct)
    {
        void Log(string phase,string? code=null)=>DiagnosticLog.Write(module,operation,phase,code,ctx:new(){["items"]=count});
        Log("start");
        try {var result=await Run(operation,action,ct);Log("success");return result;}
        catch(OperationCanceledException){Log("cancelled","CANCELLED");throw;}
        catch(Exception e){Log("failure",e is CloudConnectionException?e.Message:"CLOUD_REQUEST_FAILED");throw;}
    }
    object CommunityWrite(string collection,string id,Dictionary<string,object> fields,string version)
    {
        RequireProjectId77(id);
        var write=new Dictionary<string,object>{
            ["update"]=new{name=$"projects/{boardProject}/databases/(default)/documents/{collection}/{id}",fields},
            ["currentDocument"]=version==""?(object)new{exists=false}:new{updateTime=version}};
        if(version!="")write["updateMask"]=new{fieldPaths=fields.Keys.ToArray()};
        return write;
    }
    static string Now()=>DateTimeOffset.UtcNow.ToString("O");
    static object AttachmentsValue(IEnumerable<CloudAttachment> files)=>new{arrayValue=new{values=files.Select(f=>
        new{mapValue=new{fields=new{id=String77(f.Id),name=String77(f.Name),size=new{integerValue=f.Size.ToString(System.Globalization.CultureInfo.InvariantCulture)},mimeType=String77(f.MimeType)}}}).ToArray()}};
    public Task SaveBoardPostAsync(PostEdit edit,CancellationToken ct)=>Community("board",edit.Delete?"board.delete":"board.save",1,async token=>{
        await CheckMember(token);RequireProjectId77(edit.Id);
        Require(edit.Menu is "전체게시판" or "본사공지","BOARD_MENU_INVALID");
        var doc=await OptionalDocument77("jindan_board_posts",edit.Id,token);
        if(doc is {} existing){
            var f=existing.GetProperty("fields");
            Require(Field(f,"ownerUid")==Member75.Uid || IsTeamAdmin,"WORK_FORBIDDEN");
            Require(Field(f,"menu")==edit.Menu,"WORK_CONFLICT");
            if(edit.Delete&&Boolean77(f,"deleted"))return true;
            Require(!Boolean77(f,"deleted"),"WORK_CONFLICT");
            if(edit.Version!=Text(existing,"updateTime")){
                Require(!edit.Delete&&Field(f,"title")==edit.Title.Trim()&&Field(f,"content")==edit.Content&&BoardAttachments(f).SequenceEqual(edit.Attachments),"WORK_CONFLICT");
                return true;
            }
        }else Require(edit.Version=="" && !edit.Delete,"WORK_CONFLICT");
        var now=Now();var fields=new Dictionary<string,object>{["updatedAt"]=String77(now)};
        if(edit.Delete)fields["deleted"]=new{booleanValue=true};
        else{
            Require(!string.IsNullOrWhiteSpace(edit.Title)&&edit.Title.Length<=300&&!string.IsNullOrWhiteSpace(edit.Content)&&Encoding.UTF8.GetByteCount(edit.Content)<=600000,"WORK_INPUT_INVALID");
            Require(edit.Attachments.Count<=10 && edit.Attachments.All(f=>f.Size>=0 && f.Name.Length>0),"BOARD_SCHEMA_INVALID");
            foreach(var f in edit.Attachments)Jindan.Infrastructure.Drive.DriveBoundary.Id(f.Id);
            fields["attachments"]=AttachmentsValue(edit.Attachments);fields["title"]=String77(edit.Title.Trim());fields["content"]=String77(edit.Content);
            if(doc==null){
                foreach(var (k,v) in new[]{("id",edit.Id),("menu",edit.Menu),("createdAt",now),("ownerUid",Member75.Uid),("authorId",Member75.PersonId),("author",Member75.Name)})
                    fields[k]=String77(v);
                fields["deleted"]=new{booleanValue=false};
            }
        }
        await CommitWork([CommunityWrite("jindan_board_posts",edit.Id,fields,edit.Version)],token,distinguishRejection:true);
        return true;
    },ct);
    public Task<bool> ImportBoardPostAsync(string menu,CloudPost post,string authorId,IReadOnlyList<CloudComment> comments,CancellationToken ct)=>Community("board","board.save",1,async token=>{
        await Admin(token);Require(menu is "전체게시판" or "본사공지","BOARD_MENU_INVALID");RequireProjectId77(post.Id);
        if((await OptionalDocument77("jindan_board_posts",post.Id,token)).HasValue)return false;
        Require(!string.IsNullOrWhiteSpace(post.Title)&&post.Title.Length<=300&&!string.IsNullOrWhiteSpace(post.Content)&&Encoding.UTF8.GetByteCount(post.Content)<=600000&&post.Attachments.Count<=10&&comments.Count<500,"WORK_INPUT_INVALID");
        foreach(var file in post.Attachments)Jindan.Infrastructure.Drive.DriveBoundary.Id(file.Id);
        var now=Now();var fields=new Dictionary<string,object>{["deleted"]=new{booleanValue=false},["attachments"]=AttachmentsValue(post.Attachments)};
        foreach(var (k,v) in new[]{("id",post.Id),("menu",menu),("title",post.Title),("content",post.Content),("createdAt",post.CreatedAt.Length>0?post.CreatedAt:now),("updatedAt",now),("author",post.Author.Length>0?post.Author:Member75.Name),("authorId",authorId.Length>0?authorId:Member75.PersonId),("ownerUid",Member75.Uid),("migratedBy",Member75.Uid)})fields[k]=String77(v);
        var writes=new List<object>{CommunityWrite("jindan_board_posts",post.Id,fields,"")};
        foreach(var comment in comments){
            Require(comment.Content.Length is >0 and <=10000,"WORK_INPUT_INVALID");
            var cf=new Dictionary<string,object>();
            foreach(var (k,v) in new[]{("id",comment.Id),("postId",post.Id),("ownerUid",Member75.Uid),("author",comment.Author==""?Member75.Name:comment.Author),("content",comment.Content),("createdAt",comment.CreatedAt==""?now:comment.CreatedAt)})cf[k]=String77(v);
            writes.Add(CommunityWrite("jindan_board_comments",comment.Id,cf,""));
        }
        await CommitWork(writes,token);return true;
    },ct);
    public Task AddBoardCommentAsync(string post,string id,string content,CancellationToken ct)=>Community("board","board.comment",1,async token=>{
        await CheckMember(token);RequireProjectId77(post);RequireProjectId77(id);
        Require(!string.IsNullOrWhiteSpace(content)&&content.Length<=10000,"WORK_INPUT_INVALID");
        var parent=await OptionalDocument77("jindan_board_posts",post,token);
        Require(parent.HasValue&&!Boolean77(parent.Value.GetProperty("fields"),"deleted"),"WORK_CONFLICT");
        var prior=await OptionalDocument77("jindan_board_comments",id,token);
        if(prior is {} previous){
            var f=previous.GetProperty("fields");
            Require(Field(f,"ownerUid")==Member75.Uid&&Field(f,"content")==content.Trim()&&Field(f,"postId")==post,"WORK_CONFLICT");return true;
        }
        var fields=new Dictionary<string,object>();
        foreach(var (k,v) in new[]{("id",id),("postId",post),("createdAt",Now()),("ownerUid",Member75.Uid),("author",(Member75.Name+" "+Member75.Position).Trim()),("content",content.Trim())})
            fields[k]=String77(v);
        await CommitWork([CommunityWrite("jindan_board_comments",id,fields,"")],token);return true;
    },ct);
    public async Task EnsureBoardAttachmentAsync(string post,string id,CancellationToken ct){
        await Run("board.list",async token=>{
            await CheckMember(token);RequireProjectId77(post);
            var doc=await OptionalDocument77("jindan_board_posts",post,token);Require(doc.HasValue,"BOARD_SELECTION_REQUIRED");
            var f=doc!.Value.GetProperty("fields");
            Require(!Boolean77(f,"deleted")&&f.TryGetProperty("attachments",out var a)&&a.GetProperty("arrayValue").TryGetProperty("values",out var list)&&
                list.EnumerateArray().Any(x=>Field(x.GetProperty("mapValue").GetProperty("fields"),"id")==id),"BOARD_SELECTION_REQUIRED");return true;
        },ct);
    }

    async Task Admin(CancellationToken ct){await CheckMember(ct);Require(IsTeamAdmin,"WORK_FORBIDDEN");}
}
