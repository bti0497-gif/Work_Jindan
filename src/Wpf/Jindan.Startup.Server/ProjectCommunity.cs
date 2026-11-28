using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Infrastructure.Cloud;
using Jindan.Infrastructure.Drive;

namespace Jindan.Startup.Server;

internal sealed partial class ProjectWorkspace
{
    readonly CloudReadService71 boardDrive=new(){GrantVault=vault};
    readonly SemaphoreSlim boardConnecting=new(1);
    public ITeamBoard Board=>this;
    public ITeamMembers Members=>this;
    public bool IsAdmin=>authorized()&&server.IsTeamAdmin;
    public string CurrentUid=>server.CurrentUid;
    public Task<bool> ImportAsync(string menu,CloudPost post,string authorId,IReadOnlyList<CloudComment> comments,CancellationToken ct){RequireSession();return server.ImportBoardPostAsync(menu,post,authorId,comments,ct);}
    public Task<IReadOnlyList<CloudPost>> PostsAsync(string menu,CancellationToken ct){RequireSession();return server.ListBoardAsync(menu,ct);}
    public Task<CloudPost?> PostAsync(string menu,string id,CancellationToken ct){RequireSession();return server.GetBoardPostAsync(menu,id,ct);}
    public Task<IReadOnlyList<CloudComment>> CommentsAsync(string post,CancellationToken ct){RequireSession();return server.ListCommentsAsync(post,ct);}
    public Task CommentAsync(string post,string id,string content,CancellationToken ct){RequireSession();return server.AddBoardCommentAsync(post,id,content,ct);}
    public Task SaveAsync(PostEdit edit,CancellationToken ct){RequireSession();return server.SaveBoardPostAsync(edit,ct);}
    public Task<IReadOnlyList<TeamMember>> MembersAsync(CancellationToken ct){RequireSession();return server.MembersAsync(ct);}
    public Task SaveMemberAsync(TeamMember m,string pwd,CancellationToken ct){RequireSession();return server.SaveMemberAsync(m,pwd,ct);}
    public Task ActivateAsync(IReadOnlyList<TeamMember> rows,bool active,CancellationToken ct){RequireSession();return server.ActivateMembersAsync(rows,active,ct);}
    public Task ChangePasswordAsync(string current,string next,CancellationToken ct){RequireSession();return server.ChangeOwnPasswordAsync(current,next,ct);}
    async Task ConnectBoardDrive(CancellationToken ct){
        RequireSession();await boardConnecting.WaitAsync(ct);
        try{
            if(boardDrive.Status.DriveConnected)return;
            var host=new DirectoryInfo(AppContext.BaseDirectory);
            var root=host.Name=="host"&&host.Parent?.Name=="modules"?host.Parent.Parent!.FullName:
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan");
            var folder=Path.Combine(root,"config");
            var rootFile=Path.Combine(folder,"board-drive-root.id");
            if(!File.Exists(rootFile))throw new CloudConnectionException("BOARD_ROOT_MISSING");
            var rootId=(await File.ReadAllTextAsync(rootFile,ct)).Trim();DriveBoundary.Id(rootId);
            using var stream=File.OpenRead(Path.Combine(folder,"project-drive.json"));
            using var json=await JsonDocument.ParseAsync(stream,cancellationToken:ct);
            var config=json.RootElement;
            await boardDrive.ConnectProjectDriveAsync(config.GetProperty("client_id").GetString()!,config.GetProperty("client_secret").GetString()!,rootId,true,ct);
            RequireSession();
        }finally{boardConnecting.Release();}
    }
    public IBoardUploads BeginUploads()=>new SessionUploads(this,boardDrive.BoardUploads());
    sealed class SessionUploads(ProjectWorkspace workspace,IBoardUploads uploads):IBoardUploads{
        public async Task<CloudAttachment> UploadAsync(string name,Stream file,CancellationToken ct){
            await workspace.ConnectBoardDrive(ct);workspace.RequireSession();return await uploads.UploadAsync(name,file,ct);
        }
        public Task RollbackAsync(CancellationToken ct){workspace.RequireSession();return uploads.RollbackAsync(ct);}
        public void Accept()=>uploads.Accept();
    }
    async Task ITeamBoard.DownloadAsync(string post,string attachment,Stream destination,CancellationToken ct){
        RequireSession();await server.EnsureBoardAttachmentAsync(post,attachment,ct);
        await ConnectBoardDrive(ct);await boardDrive.BoardDownloadAsync(attachment,destination,ct);
    }
}
