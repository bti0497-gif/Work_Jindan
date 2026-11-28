using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Modules.Board;
using Jindan.Modules.Members;

internal static partial class ProjectWorkspaceChecks
{
    sealed class CommunityFixture : ITeamBoard, ITeamMembers
    {
        public bool IsAdmin {get;set;}=true;
        public int Cleaned,Accepted;
        public bool RejectPost=true;
        CloudPost? saved;
        sealed class Upload(CommunityFixture owner):IBoardUploads{
            int pending;
            public Task<CloudAttachment> UploadAsync(string name,Stream stream,CancellationToken ct){
                pending++;return Task.FromResult(new CloudAttachment(Guid.NewGuid().ToString("N"),name,stream.Length,"text/plain"));
            }
            public void Accept(){owner.Accepted+=pending;pending=0;}
            public Task RollbackAsync(CancellationToken ct){owner.Cleaned+=pending;pending=0;return Task.CompletedTask;}
        }
        public string CurrentUid=>"synthetic-admin";
        public string DraftDirectory {get;}=Directory.CreateTempSubdirectory("community-ui-").FullName;
        public TeamMember Member=>new("fixture","sample","시험 팀원","대리",false,true,"1");
        public CloudPost Post=>new("post","점검 일정 공유","<p><b>현장 점검 일정</b></p><p>팀별 준비 사항을 확인해 주세요.</p>","시험 팀원","",[new("att","점검 목록.pdf",1572,"application/pdf")]){Version="1",CreatedAt="2026-11-28",CanEdit=true};
        public Task<IReadOnlyList<CloudPost>> PostsAsync(string menu,CancellationToken ct)=>Task.FromResult<IReadOnlyList<CloudPost>>([Post]);
        public Task<CloudPost?> PostAsync(string menu,string id,CancellationToken ct)=>Task.FromResult<CloudPost?>(id==Post.Id?Post:saved?.Id==id?saved:null);
        public Task<IReadOnlyList<CloudComment>> CommentsAsync(string post,CancellationToken ct)=>Task.FromResult<IReadOnlyList<CloudComment>>([new("a","준비 사항을 확인했습니다.","시험 담당","2026-11-28")]);
        public Task<IReadOnlyList<TeamMember>> MembersAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<TeamMember>>([Member]);
        public Task CommentAsync(string post,string id,string content,CancellationToken ct)=>throw new NotSupportedException();
        public Task SaveAsync(PostEdit edit,CancellationToken ct){
            if(RejectPost)throw new CloudConnectionException("BOARD_SAVE_REJECTED");
            saved=new(edit.Id,edit.Title,edit.Content,"시험 작성자","",edit.Attachments){Version="2",CanEdit=true};
            throw new CloudConnectionException("CLOUD_REQUEST_FAILED");
        }
        public Task DownloadAsync(string post,string id,Stream stream,CancellationToken ct)=>throw new NotSupportedException();
        public IBoardUploads BeginUploads()=>new Upload(this);
        public Task<bool> ImportAsync(string menu,CloudPost post,string author,IReadOnlyList<CloudComment> comments,CancellationToken ct)=>throw new NotSupportedException();
        public Task SaveMemberAsync(TeamMember m,string initial,CancellationToken ct)=>throw new NotSupportedException();
        public Task ActivateAsync(IReadOnlyList<TeamMember> members,bool active,CancellationToken ct)=>throw new NotSupportedException();
        public Task ChangePasswordAsync(string current,string next,CancellationToken ct)=>throw new NotSupportedException();
    }
    public static void CommunityScreens(Action<bool,string> check)
    {
        var fixture=new CommunityFixture();
        var folder=Directory.CreateDirectory("artifacts/community-wpf-1128").FullName;
        static void Pump(Window w,Func<bool> done){
            var elapsed=Stopwatch.StartNew();
            do{w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();
                if(done())return;Thread.Sleep(12);
            }while(elapsed.Elapsed<TimeSpan.FromSeconds(25));
            throw new TimeoutException("Synthetic board view initialization");
        }
        void Capture(Window w,string name){
            if(!w.IsVisible)w.Show();Pump(w,()=>true);
            var content=(FrameworkElement)w.Content;var bounds=new Rect(content.RenderSize);
            var web=All<WebView2>(w).SingleOrDefault();BitmapFrame? frame=null;
            if(web!=null){
                Pump(w,()=>(bool)web.GetType().GetProperty("Ready")!.GetValue(web)!);
                using var png=new MemoryStream();var task=web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
                Pump(w,()=>task.IsCompleted);task.GetAwaiter().GetResult();png.Position=0;
                frame=BitmapFrame.Create(png,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            }
            var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){
                dc.DrawRectangle(Brushes.White,null,bounds);dc.DrawRectangle(new VisualBrush(content){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds},null,bounds);
                if(frame!=null)dc.DrawImage(frame,new Rect(web!.TranslatePoint(new Point(),content),web.RenderSize));
            }
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width),(int)Math.Ceiling(bounds.Height),96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        var list=new TeamBoardWindow(fixture);Capture(list,"01-board-list");
        check(All<DataGrid>(list).Single().Items.Count==1,"board list displays synthetic post");list.Close();
        var detail=new BoardPostWindow(fixture,"전체게시판",fixture.Post);Capture(detail,"02-board-detail");
        All<TextBox>(detail).Single(x=>x.AcceptsReturn).Text="준비 자료를 추가하겠습니다.";Capture(detail,"03-comments");
        check(All<ListBox>(detail).Any(l=>l.Items.OfType<string>().Any(v=>v.Contains("확인했습니다"))),"board detail renders comment list");detail.Close();
        var write=new BoardEntryWindow(fixture,"전체게시판",null);write.Show();Pump(write,()=>true);
        All<TextBox>(write).First().Text="현장 점검 자료";
        var editor=All<WebView2>(write).Single();Pump(write,()=>(bool)editor.GetType().GetProperty("Ready")!.GetValue(editor)!);
        var input=editor.CoreWebView2.ExecuteScriptAsync("article.innerHTML='<b>점검 일정</b>과 자료를 첨부합니다.';article.dispatchEvent(new Event('input'));");
        Pump(write,()=>input.IsCompleted);input.GetAwaiter().GetResult();
        var attachment=Path.Combine(fixture.DraftDirectory,"점검 자료.txt");File.WriteAllText(attachment,"fixture");
        write.GetType().GetMethod("AddFiles",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(write,[new[]{attachment}]);
        Capture(write,"04-board-write");write.Close();
        check(Directory.GetFiles(fixture.DraftDirectory,"board-*.json").Length==1,"closing edited post preserves local draft with attachment");
        var retry=new BoardEntryWindow(fixture,"전체게시판",null);
        retry.ContentRendered+=async(_,_)=>{
            var web=All<WebView2>(retry).Single();
            // Wait in the UI message loop while the native editor initializes.
            Pump(retry,()=>(bool)web.GetType().GetProperty("Ready")!.GetValue(web)!);
            var save=All<Button>(retry).Single(b=>Equals(b.Content,"저장"));
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(retry,()=>fixture.Cleaned==1&&save.IsEnabled);
            check(retry.IsVisible&&Directory.GetFiles(fixture.DraftDirectory,"board-*.json").Length==1,"definite Firestore rejection rolls back this upload and preserves compose draft");
            fixture.RejectPost=false;
            await Dispatcher.Yield(DispatcherPriority.Background);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        check(retry.ShowDialog()==true && fixture.Accepted==1 && fixture.Cleaned==1 && !Directory.EnumerateFiles(fixture.DraftDirectory,"board-*.json").Any(),
            "retry after reopening keeps attachment and accepts a verified lost Firestore response");
        var members=new TeamMembersWindow(fixture);Capture(members,"05-members-list");check(All<DataGrid>(members).Single().Items.Count==1,"admin can list members in WPF");members.Close();
        var member=new MemberEntryWindow(fixture,fixture.Member);Capture(member,"06-member-edit");member.Close();
        var password=new OwnPasswordWindow(fixture);Capture(password,"07-password");check(All<PasswordBox>(password).All(x=>x.Password.Length==0),"password screenshot contains only empty masked controls");password.Close();
        fixture.IsAdmin=false;var denied=new TeamMembersWindow(fixture);Capture(denied,"08-denied");
        check(All<DataGrid>(denied).Single().Items.Count==0 && All<TextBlock>(denied).Any(t=>t.Text.Contains("관리자만")),"non-admin denial has no member rows");denied.Close();
        Directory.Delete(fixture.DraftDirectory,true);
    }
}
