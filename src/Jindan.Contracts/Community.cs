using Jindan.Contracts.Cloud;
namespace Jindan.Contracts;

public sealed record PostEdit(string Id,string Menu,string Version,string Title,string Content,IReadOnlyList<CloudAttachment> Attachments,bool Delete=false);
public interface ITeamBoard
{
    string DraftDirectory {get;}
    bool IsAdmin {get;}
    Task<bool> ImportAsync(string menu,CloudPost post,string authorId,IReadOnlyList<CloudComment> comments,CancellationToken ct);
    Task<IReadOnlyList<CloudPost>> PostsAsync(string menu,CancellationToken ct);
    Task<CloudPost?> PostAsync(string menu,string id,CancellationToken ct);
    Task<IReadOnlyList<CloudComment>> CommentsAsync(string post,CancellationToken ct);
    Task CommentAsync(string post,string requestId,string content,CancellationToken ct);
    Task SaveAsync(PostEdit edit,CancellationToken ct);
    IBoardUploads BeginUploads();
    Task DownloadAsync(string post,string attachment,Stream destination,CancellationToken ct);
}
public interface IBoardUploads
{
    Task<CloudAttachment> UploadAsync(string name,Stream source,CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
    void Accept();
}
public sealed record TeamMember(string Uid,string Login,string Name,string Position,bool Admin,bool Active,string Version);
public interface ITeamMembers
{
    bool IsAdmin {get;}
    string CurrentUid {get;}
    string DraftDirectory {get;}
    Task<IReadOnlyList<TeamMember>> MembersAsync(CancellationToken ct);
    Task SaveMemberAsync(TeamMember member,string initialPassword,CancellationToken ct);
    Task ActivateAsync(IReadOnlyList<TeamMember> members,bool active,CancellationToken ct);
    Task ChangePasswordAsync(string current,string next,CancellationToken ct);
}
