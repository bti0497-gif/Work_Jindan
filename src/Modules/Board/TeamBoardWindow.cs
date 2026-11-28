using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Fluent.Shared;
using W=System.Windows.Controls;
using SW=System.Windows;
namespace Jindan.Modules.Board;

public sealed class TeamBoardWindow : CommunityDialog
{
    readonly ITeamBoard service;
    readonly W.ComboBox menus=new(){Width=115,ItemsSource=new[]{"전체게시판","본사공지"},SelectedIndex=0};
    readonly W.TextBox search=new(){Width=150,ToolTip="제목 또는 작성자 검색"};
    readonly W.DataGrid grid=Grid();readonly W.TextBlock pageText=ProjectPanels.Text("");
    readonly W.Button prev,next,open,edit,remove;
    IReadOnlyList<CloudPost> rows=[];int page=1;string MenuName=>menus.SelectedItem as string??"전체게시판";
    CloudPost? Item=>grid.SelectedItem as CloudPost;
    readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    public TeamBoardWindow(ITeamBoard service):base("전체게시판","board",940,550){
        this.service=service;Actions.Children.Add(menus);Actions.Children.Add(ProjectPanels.Text("검색"));Actions.Children.Add(search);
        Button("글쓰기",()=>Edit(null));open=Button("보기",View);edit=Button("수정",()=>Edit(Item));remove=Button("삭제",Remove);Button("새로 고침",Refresh);
        if(service.IsAdmin)Button("기존 글 가져오기",Import);
        var paging=new W.WrapPanel();W.DockPanel.SetDock(paging,W.Dock.Bottom);Body.Children.Add(paging);
        prev=ProjectPanels.Action("이전","WorkspaceQuiet",(_,_)=>{page--;Display();});next=ProjectPanels.Action("다음","WorkspaceQuiet",(_,_)=>{page++;Display();});
        paging.Children.Add(prev);paging.Children.Add(pageText);paging.Children.Add(next);
        Column(grid,"제목","Title",4);Column(grid,"작성자","Author",1);Column(grid,"등록 시각","CreatedAt",2);Body.Children.Add(grid);
        search.TextChanged+=(_,_)=>{page=1;Display();};menus.SelectionChanged+=async(_,_)=>{page=1;rows=[];Display();await Run(Refresh);};
        grid.SelectionChanged+=(_,_)=>Buttons();grid.MouseDoubleClick+=async(_,_)=>await Run(View);
        Loaded+=async(_,_)=>{await Run(Refresh);timer.Start();};Closed+=(_,_)=>timer.Stop();
        timer.Tick+=async(_,_)=>{if(IsActive&&!Busy)await Run(Refresh);};Display();
    }
    async Task Import(){
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="기존 게시판 JSON|*.json"};if(dialog.ShowDialog(this)!=true)return;
        using var stream=File.OpenRead(dialog.FileName);if(stream.Length>32*1024*1024)throw new InvalidDataException();
        using var json=await JsonDocument.ParseAsync(stream,cancellationToken:Lifetime.Token);
        var table=json.RootElement;
        if(table.ValueKind==JsonValueKind.Object&&!table.TryGetProperty("id",out _))table=table.TryGetProperty("jindan_db_"+MenuName,out var stored)?stored:table.GetProperty(MenuName);
        using var nested=table.ValueKind==JsonValueKind.String?JsonDocument.Parse(table.GetString()!):null;
        if(nested!=null)table=nested.RootElement;
        var rows=table.ValueKind==JsonValueKind.Object&&table.TryGetProperty("id",out _)?new[]{table}:table.EnumerateArray().ToArray();
        if(SW.MessageBox.Show(this,$"{MenuName}에 {rows.Length}개를 가져올까요? 같은 ID의 글은 건너뜁니다.","기존 게시글",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        string Read(JsonElement row,string key)=>row.TryGetProperty(key,out var v)?v.ToString():"";
        int added=0,skipped=0;
        foreach(var row in rows){
            var id=Read(row,"id");if(id==""||id.Contains('/')||Read(row,"deleted").Equals("true",StringComparison.OrdinalIgnoreCase)){skipped++;continue;}
            var attachments=new List<CloudAttachment>();if(row.TryGetProperty("attachments",out var files))
                foreach(var f in files.EnumerateArray())attachments.Add(new(Read(f,"id"),Read(f,"name"),long.TryParse(Read(f,"size"),out var size)?size:0,Read(f,"mimeType") is {Length:>0} mime?mime:Read(f,"type")));
            var comments=new List<CloudComment>();if(row.TryGetProperty("comments",out var cs)){
                int i=0;foreach(var c in cs.EnumerateArray()){var cid=id+"_"+i++;if(Read(c,"content").Trim().Length>0)comments.Add(new(cid,Read(c,"content"),Read(c,"author"),Read(c,"createdAt")));}}
            var post=new CloudPost(id,Read(row,"title"),Read(row,"content"),Read(row,"author"),"",attachments){CreatedAt=Read(row,"createdAt")};
            if(await service.ImportAsync(MenuName,post,Read(row,"authorId"),comments,Lifetime.Token))added++;else skipped++;
        }
        await Refresh();Notice.Text=$"가져옴 {added}개 · 건너뜀 {skipped}개";
    }
    async Task Refresh(){rows=await service.PostsAsync(MenuName,Lifetime.Token);Display();}
    void Buttons(){open.IsEnabled=Item!=null;edit.IsEnabled=remove.IsEnabled=Item?.CanEdit==true;}
    void Display(){
        var selected=Item?.Id;
        var visible=rows.Where(r=>r.Title.Contains(search.Text,StringComparison.OrdinalIgnoreCase)||r.Author.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).ToArray();
        int pages=Math.Max(1,(visible.Length+9)/10);page=Math.Clamp(page,1,pages);var slice=visible.Skip((page-1)*10).Take(10).ToArray();
        grid.ItemsSource=slice;grid.SelectedItem=slice.FirstOrDefault(x=>x.Id==selected);
        pageText.Text=$"{page} / {pages}쪽";prev.IsEnabled=page>1;next.IsEnabled=page<pages;Buttons();
    }
    async Task Edit(CloudPost? item){var w=new BoardEntryWindow(service,MenuName,item){Owner=this};if(w.ShowDialog()==true)await Refresh();}
    async Task View(){if(Item is not {} post)return;new BoardPostWindow(service,MenuName,post){Owner=this}.ShowDialog();await Refresh();}
    async Task Remove(){
        if(Item is not {CanEdit:true} p||SW.MessageBox.Show(this,"게시글을 삭제할까요?","게시판",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        await service.SaveAsync(new(p.Id,MenuName,p.Version,p.Title,p.Content,p.Attachments,true),Lifetime.Token);await Refresh();
    }
}

public sealed class BoardPostWindow : CommunityDialog
{
    readonly ITeamBoard service;CloudPost post;
    readonly W.TextBox comment=new(){AcceptsReturn=true,MaxHeight=80,MinHeight=30};
    readonly W.ListBox replies=new(){MaxHeight=140};readonly W.ListBox files=new(){DisplayMemberPath="Name",MaxHeight=90};
    BoardHtml body;readonly W.DockPanel content=new();readonly string menu;
    sealed record CommentDraft(string Request,string Text);
    readonly string commentPath;
    string requestId=Guid.NewGuid().ToString("N"),pendingText="";
    readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    public BoardPostWindow(ITeamBoard service,string menu,CloudPost post):base(post.Title,"board",810,650){
        this.service=service;this.post=post;this.menu=menu;Body.Children.Add(content);
        var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(post.Id)));
        commentPath=Path.Combine(service.DraftDirectory,"reply-"+key+".json");
        if(File.Exists(commentPath)&&JsonSerializer.Deserialize<CommentDraft>(File.ReadAllBytes(commentPath)) is {} draft){
            requestId=draft.Request;comment.Text=pendingText=draft.Text;
        }
        var metadata=ProjectPanels.Text(post.Author+"    "+post.CreatedAt);W.DockPanel.SetDock(metadata,W.Dock.Top);content.Children.Add(metadata);
        var lower=new W.StackPanel();W.DockPanel.SetDock(lower,W.Dock.Bottom);content.Children.Add(lower);
        lower.Children.Add(ProjectPanels.Text("첨부"));lower.Children.Add(files);files.ItemsSource=post.Attachments;
        Button("첨부 열기",()=>Download(true));Button("내려받기",()=>Download(false));
        Button("새로 고침",Refresh);lower.Children.Add(ProjectPanels.Text("댓글"));lower.Children.Add(replies);lower.Children.Add(comment);
        var send=ProjectPanels.Action("댓글 등록","WorkspaceAction",async(_,_)=>await Run(async()=>{
            if(comment.Text.Trim()!=pendingText){pendingText=comment.Text.Trim();requestId=Guid.NewGuid().ToString("N");}
            ManagementDialog.Persist(commentPath,new CommentDraft(requestId,pendingText));
            await service.CommentAsync(post.Id,requestId,pendingText,Lifetime.Token);comment.Clear();pendingText="";File.Delete(commentPath);await Refresh();
        }));lower.Children.Add(send);
        body=new BoardHtml(post.Content,false);content.Children.Add(body);
        Loaded+=async(_,_)=>{await Run(Refresh);timer.Start();};Closed+=(_,_)=>{timer.Stop();body.Dispose();
            if(comment.Text.Trim().Length>0)ManagementDialog.Persist(commentPath,new CommentDraft(comment.Text.Trim()==pendingText?requestId:Guid.NewGuid().ToString("N"),comment.Text.Trim()));
            else if(File.Exists(commentPath))File.Delete(commentPath);
        };
        timer.Tick+=async(_,_)=>{if(IsActive&&!Busy)await Run(Refresh);};
    }
    async Task Refresh(){
        var latest=await service.PostAsync(menu,post.Id,Lifetime.Token);
        if(latest==null){body.Visibility=SW.Visibility.Collapsed;files.ItemsSource=null;replies.ItemsSource=null;Notice.Text="삭제된 게시글입니다.";return;}
        if(latest.Version!=post.Version){content.Children.Remove(body);body.Dispose();body=new BoardHtml(latest.Content,false);content.Children.Add(body);post=latest;Title=latest.Title;files.ItemsSource=latest.Attachments;}
        replies.ItemsSource=(await service.CommentsAsync(post.Id,Lifetime.Token)).Select(c=>$"{c.Author}   {c.CreatedAt}\n{c.Content}").ToArray();
    }
    async Task Download(bool launch){
        if(files.SelectedItem is not CloudAttachment file){Notice.Text="첨부를 먼저 선택하세요.";return;}
        string name=Path.GetFileName(file.Name);if(name is "" or "." or ".."||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)name="첨부파일";
        string path;
        if(launch){var dir=Directory.CreateTempSubdirectory("jindan-board-open-");path=Path.Combine(dir.FullName,name);}
        else{var d=new Microsoft.Win32.SaveFileDialog{FileName=name};if(d.ShowDialog(this)!=true)return;path=d.FileName;}
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".part";
        try{await using(var dest=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))await service.DownloadAsync(post.Id,file.Id,dest,Lifetime.Token);
            File.Move(tmp,path,true);}finally{File.Delete(tmp);}
        if(launch){
            var allowed=new[]{".pdf",".hwp",".hwpx",".xlsx",".docx",".pptx",".txt",".png",".jpg",".jpeg"};
            if(allowed.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
            else Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={ "/select,",path }});
        }
    }
}

public sealed class BoardEntryWindow : CommunityDialog
{
    sealed record Draft(PostEdit Post,string[] Local);
    readonly ITeamBoard service;readonly string path;readonly BoardHtml html;
    readonly W.TextBox title=new(){MaxLength=300};
    readonly W.ListBox files=new(){MaxHeight=100};
    readonly List<CloudAttachment> retained;readonly List<string> local;
    PostEdit baseline;bool saved;
    public BoardEntryWindow(ITeamBoard service,string menu,CloudPost? post):base(post==null?"게시글 쓰기":"게시글 수정","board",790,590){
        this.service=service;
        var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(menu+"|"+(post?.Id??"new"))));
        path=Path.Combine(service.DraftDirectory,"board-"+key+".json");
        baseline=new(post?.Id??Guid.NewGuid().ToString("N"),menu,post?.Version??"",post?.Title??"",post?.Content??"",post?.Attachments??[]);
        Draft? draft=File.Exists(path)?JsonSerializer.Deserialize<Draft>(File.ReadAllBytes(path)):null;
        if(draft!=null && draft.Post.Version!=baseline.Version && SW.MessageBox.Show($"최신 제목: {baseline.Title}\n보관한 제목: {draft.Post.Title}\n최신 글을 기준으로 초안을 검토할까요?","변경 내용 비교",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)draft=null;
        var input=draft?.Post??baseline;
        baseline=baseline with{Id=input.Id};retained=input.Attachments.ToList();local=draft?.Local.ToList()??[];
        var header=new W.StackPanel();W.DockPanel.SetDock(header,W.Dock.Top);Body.Children.Add(header);header.Children.Add(ProjectPanels.Text("제목"));title.Text=input.Title;header.Children.Add(title);
        var footer=new W.StackPanel();W.DockPanel.SetDock(footer,W.Dock.Bottom);Body.Children.Add(footer);footer.Children.Add(ProjectPanels.Text("첨부파일 (최대 10개)"));footer.Children.Add(files);
        html=new BoardHtml(input.Content,true);Body.Children.Add(html);DisplayFiles();
        Button("첨부 추가",()=>{var d=new Microsoft.Win32.OpenFileDialog{Multiselect=true};if(d.ShowDialog(this)==true)AddFiles(d.FileNames);return Task.CompletedTask;});
        Button("첨부 제외",()=>{int i=files.SelectedIndex;if(i>=retained.Count&&i>=0)local.RemoveAt(i-retained.Count);else if(i>=0)retained.RemoveAt(i);DisplayFiles();return Task.CompletedTask;});
        Actions.Children.Add(ProjectPanels.Action("저장","WorkspaceAction",async(_,_)=>{if(await Run(Save)){saved=true;DialogResult=true;}}));
        Closing+=(_,_)=>{if(!Busy&&!saved && (title.Text!=baseline.Title||html.Html!=baseline.Content||local.Count>0||!retained.SequenceEqual(baseline.Attachments)))Persist();};
        Closed+=(_,_)=>html.Dispose();
    }
    internal void AddFiles(IEnumerable<string> paths){var all=paths.ToArray();if(retained.Count+local.Count+all.Length>10)throw new InvalidOperationException("BOARD_SCHEMA_INVALID");local.AddRange(all);DisplayFiles();}
    void DisplayFiles()=>files.ItemsSource=retained.Select(f=>f.Name).Concat(local.Select(Path.GetFileName)).ToArray();
    PostEdit Input()=>baseline with{Title=title.Text.Trim(),Content=html.Html,Attachments=retained.ToArray()};
    void Persist()=>ManagementDialog.Persist(path,new Draft(Input(),local.ToArray()));
    async Task Save(){
        await html.ReadForSaveAsync();
        if(string.IsNullOrWhiteSpace(html.Plain)||title.Text.Trim().Length==0)throw new InvalidOperationException("WORK_INPUT_INVALID");
        Persist();var uploads=service.BeginUploads();var added=new List<CloudAttachment>();bool submitting=false;
        try{
            foreach(var file in local){using var input=File.OpenRead(file);added.Add(await uploads.UploadAsync(Path.GetFileName(file),input,Lifetime.Token));}
            var edit=Input() with{Attachments=retained.Concat(added).ToArray()};
            submitting=true;await service.SaveAsync(edit,Lifetime.Token);uploads.Accept();File.Delete(path);
        }catch(Exception e){
            if(!submitting || e.Message is "BOARD_SAVE_REJECTED" or "WORK_CONFLICT" or "WORK_FORBIDDEN" or "WORK_INPUT_INVALID" or "BOARD_SCHEMA_INVALID"){
                await uploads.RollbackAsync(Lifetime.Token);throw;
            }
            // Keep uploaded IDs across retries when the commit response is lost.
            retained.AddRange(added);local.Clear();DisplayFiles();Persist();
            var existing=await service.PostAsync(baseline.Menu,baseline.Id,Lifetime.Token);
            if(existing!=null&&Matches(existing,Input())){uploads.Accept();File.Delete(path);return;}
            throw;
        }
    }
    static bool Matches(CloudPost p,PostEdit edit)=>p.CanEdit&&p.Title==edit.Title&&p.Content==edit.Content&&p.Attachments.SequenceEqual(edit.Attachments);
}
