using W = System.Windows.Controls;
using SW = System.Windows;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer : W.Grid, IDisposable
{
    readonly IProjectWorkspace workspace;
    readonly string previewEngine;
    readonly W.TreeView tree=new();
    readonly W.ListView list=new(){SelectionMode=W.SelectionMode.Extended};
    readonly W.StackPanel details=new(), crumbs=new(){Orientation=W.Orientation.Horizontal};
    readonly W.TextBox search=new(){Width=145,ToolTip="현재 폴더에서 이름 검색"};
    readonly W.TextBlock notice=Text(""), transfer=Text("");
    readonly W.TreeViewItem root;
    readonly W.GridView columns=new();
    readonly CancellationTokenSource lifetime=new();
    readonly List<W.TreeViewItem> history=[];
    IReadOnlyList<DriveEntry> rows=[];
    CancellationTokenSource? listing,selection;
    readonly W.Button connection;
    W.TreeViewItem? current;
    int historyIndex=-1;
    bool replay,tiles;
    string sort=""; bool descending;
    public bool HasPendingTransfers => pendingTransfers>0;
    string? Folder => current?.Tag as string;
    SW.Window Owner => SW.Window.GetWindow(this);

    public ProjectExplorer(IProjectWorkspace workspace,string? previewEngine=null)
    {
        this.previewEngine=previewEngine??Path.Combine(AppContext.BaseDirectory,"report-studio");
        this.workspace=workspace; Theme(this); Background=System.Windows.Media.Brushes.White; Margin=new SW.Thickness(12);
        root=new(){Header=workspace.Project.Fields.GetValueOrDefault("title","프로젝트"),IsExpanded=true};
        tree.Items.Add(root);
        foreach(var height in new[]{SW.GridLength.Auto,SW.GridLength.Auto,new SW.GridLength(1,SW.GridUnitType.Star),SW.GridLength.Auto})
            RowDefinitions.Add(new(){Height=height});
        foreach(var width in new[]{new SW.GridLength(180),new SW.GridLength(1,SW.GridUnitType.Star),new SW.GridLength(220)})
            ColumnDefinitions.Add(new(){Width=width});
        var bar=new W.WrapPanel();
        W.Button Button(string title,Func<Task> act) {
            var b=Action(title,"WorkspaceAction",async(_,_)=>await Safe(act));bar.Children.Add(b);return b;
        }
        Button("뒤로",()=>Done(()=>History(-1)));Button("앞으로",()=>Done(()=>History(1)));
        Button("위로",()=>Done(Up)); Button("새 폴더",NewFolder);Button("파일 올리기",PickUpload);
        Button("다운로드",PickDownload);Button("동기화",Refresh);
        Button("보기 전환",()=>Done(()=>SetTiles(!tiles)));
        connection=Button("드라이브 연결",async()=>{
            if(await ConnectAsync(workspace,Owner,lifetime.Token)){connection!.Visibility=SW.Visibility.Collapsed;if(!root.IsSelected)Select(root);else await LoadFolder(root,true); }
        });
        bar.Children.Add(Text("  검색 "));bar.Children.Add(search);Add(bar,0,0,3);
        Add(new W.ScrollViewer{Content=crumbs,HorizontalScrollBarVisibility=W.ScrollBarVisibility.Auto,VerticalScrollBarVisibility=W.ScrollBarVisibility.Disabled},1,0,3);
        list.View=columns;
        Column("이름","Name",250); Column("수정일","ModifiedTime",120); Column("크기","Size",88);
        tree.SelectedItemChanged+=async(_,e)=>{if(e.NewValue is W.TreeViewItem folder && workspace.DriveConnected)await Safe(()=>LoadFolder(folder));};
        search.TextChanged+=(_,_)=>Filter();
        list.SelectionChanged+=async(_,_)=>await Safe(ShowDetails);
        list.MouseDoubleClick+=async(_,e)=>{if(RowAt(e.OriginalSource)!=null && !Editing) await Safe(OpenSelected);};
        WireInput();
        Add(tree,2,0);Add(list,2,1);details.Margin=new SW.Thickness(14,0,0,0);
        Add(new W.ScrollViewer{Content=details,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto},2,2);
        var foot=new W.DockPanel();var cancel=Action("전송 취소","WorkspaceAction",(_,_)=>activeTransfer?.Cancel());
        W.DockPanel.SetDock(cancel,W.Dock.Right);foot.Children.Add(cancel);
        W.DockPanel.SetDock(transfer,W.Dock.Right);foot.Children.Add(transfer);foot.Children.Add(notice);Add(foot,3,0,3);
        Loaded+=(_,_)=>{
            connection.Visibility=workspace.HasDriveRoot&&!workspace.DriveConnected?SW.Visibility.Visible:SW.Visibility.Collapsed;
            if(!workspace.DriveConnected)notice.Text=workspace.HasDriveRoot?"드라이브 연결을 선택하세요.":"프로젝트에 드라이브 폴더가 없습니다.";
            if(current==null)root.IsSelected=true;
        };
    }
    static Task Done(System.Action action){action();return Task.CompletedTask;}
    void Add(SW.UIElement e,int row,int column,int span=1){SetColumn(e,column);SetRow(e,row);SetColumnSpan(e,span);Children.Add(e);}
    async Task Safe(Func<Task> action){
        try {await action();}
        catch(OperationCanceledException){if(!lifetime.IsCancellationRequested)notice.Text="작업을 취소했습니다.";}
        catch(Exception error){DiagnosticLog.Caught("files",error);notice.Text=Message(error);if(workspace.HasDriveRoot&&!workspace.DriveConnected)connection.Visibility=SW.Visibility.Visible;}
    }
    static string Message(Exception e)=>e.Message switch {
        "DRIVE_NAME_TAKEN"=>"같은 폴더에 같은 이름이 있습니다.",
        "DRIVE_INVALID_NAME"=>"이름을 입력하고 금지 문자와 끝의 공백·마침표를 제거하세요.",
        "DRIVE_PROTECTED" or "DRIVE_FOLDER_SCOPE"=>"프로젝트 밖이나 보호된 폴더는 변경할 수 없습니다.",
        "DRIVE_MOVE_INVALID"=>"같은 위치 또는 자기 하위 폴더로 이동할 수 없습니다.",
        "GOOGLE_AUTH_CANCELLED" or "DRIVE_WRITE_SCOPE"=>"쓰기 동의가 필요합니다. 읽기는 계속 사용할 수 있습니다.",
        "GOOGLE_SIGN_IN_REQUIRED" or "CLOUD_SIGN_IN_REQUIRED"=>"드라이브에 다시 연결하세요.",
        "CLOUD_ACCESS_DENIED"=>"이 항목을 변경할 권한이 없습니다.",
        _=>"작업을 마치지 못했습니다. 연결과 항목 상태를 확인하세요."
    };
    void Column(string caption,string property,int width){
        var h=new W.GridViewColumnHeader{Content=caption}; h.Click+=(_,_)=>{descending=sort==property&&!descending;sort=property;Filter();};
        columns.Columns.Add(new(){Header=h,Width=width,DisplayMemberBinding=new System.Windows.Data.Binding(property){StringFormat=property=="ModifiedTime"?"{0:yyyy-MM-dd}":property=="Size"?"{0:N0}":null}});
    }
    void Filter(){
        var filtered=rows.Where(r=>r.Name.Contains(search.Text,StringComparison.CurrentCultureIgnoreCase));
        if(sort.Length>0){
            Func<DriveEntry,IComparable?> key=sort switch {"Size"=>e=>e.Size,"ModifiedTime"=>e=>e.ModifiedTime,_=>e=>e.Name};
            filtered=descending?filtered.OrderByDescending(key):filtered.OrderBy(key);
        }
        list.ItemsSource=filtered.ToArray();
    }
    async Task LoadFolder(W.TreeViewItem folder,bool force=false){
        if(lifetime.IsCancellationRequested)return;
        listing?.Cancel();using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);listing=op;
        if(current!=folder){
            if(!replay){history.RemoveRange(historyIndex+1,history.Count-historyIndex-1);history.Add(folder);historyIndex++;}
            current=folder;rows=[];search.Clear();Filter();
        }
        BuildPath();notice.Text="폴더를 여는 중…";
        void Log(string phase,int count=0,string? code=null)=>DiagnosticLog.Write("files","drive.list",phase,code,ctx:new(){["items"]=count,["bytes"]=0L},assembly:typeof(ProjectExplorer).Assembly);
        Log("start");
        try {
            var result=await (force?workspace.RefreshFilesAsync(folder.Tag as string,op.Token):workspace.FilesAsync(folder.Tag as string,op.Token)).WaitAsync(op.Token);
            op.Token.ThrowIfCancellationRequested();
            rows=result;SyncTree(folder,rows);folder.IsExpanded=true;Filter();notice.Text=$"{rows.Count}개";Log("success",rows.Count);
        }catch(OperationCanceledException){Log("cancelled",code:"CANCELLED");throw;}
        catch(Exception error){Log("failure",code:error.Message);throw;}
        finally{if(listing==op)listing=null;}
    }
    void SyncTree(W.TreeViewItem folder,IReadOnlyList<DriveEntry> entries){
        var children=entries.Where(x=>x.IsFolder).ToDictionary(x=>x.Id);
        foreach(var old in folder.Items.OfType<W.TreeViewItem>().ToArray()){
            if(children.Remove((string)old.Tag,out var entry))old.Header=entry.Name;
            else folder.Items.Remove(old);
        }
        foreach(var child in children.Values)folder.Items.Add(new W.TreeViewItem{Header=child.Name,Tag=child.Id});
    }
    void BuildPath(){
        crumbs.Children.Clear();var path=new Stack<W.TreeViewItem>();
        for(var n=current;n!=null;n=n.Parent as W.TreeViewItem)path.Push(n);
        foreach(var n in path)crumbs.Children.Add(Action(n.Header+"  ›","WorkspaceAction",(_,_)=>Select(n)));
    }
    void Select(W.TreeViewItem n){n.IsSelected=true;n.BringIntoView();}
    void History(int delta){
        int target=historyIndex+delta;
        while(target>=0 && target<history.Count && !history[target].IsDescendantOf(tree))target+=delta;
        if(target<0||target>=history.Count)return;
        replay=true;try{historyIndex=target;Select(history[target]);}finally{replay=false;}
    }
    void Up(){if(current?.Parent is W.TreeViewItem parent)Select(parent);}
    Task Refresh()=>current==null?Task.CompletedTask:LoadFolder(current,true);
    DriveEntry[] Selected()=>list.SelectedItems.OfType<DriveEntry>().ToArray();
    async Task ShowDetails(){
        selection?.Cancel();details.Children.Clear();var selected=Selected();
        if(selected.Length!=1){if(selected.Length>1)details.Children.Add(Text($"{selected.Length}개 선택됨",18));return;}
        var file=selected[0];using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);selection=op;
        try{
            details.Children.Add(Text(file.Name,18));details.Children.Add(Text(file.IsFolder?"폴더":file.MimeType));
            if(!file.IsFolder)details.Children.Add(Text($"크기   {file.Size:N0} 바이트"));
            details.Children.Add(Text($"수정일   {file.ModifiedTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"정보 없음"}"));
            details.Children.Add(Text($"수정한 사람   {file.ModifiedBy??"정보 없음"}"));
            if(!file.IsFolder)details.Children.Add(Action("내 PC에서 열기","WorkspaceAction",async(_,_)=>await Safe(()=>LocalOpen(file))));
            var image=CanPreview(file)?await ImageAsync(workspace,file,520,op.Token):file.MimeType=="application/pdf"?await PdfFirstPage.Render(workspace,file,previewEngine,op.Token):null;
            if(image!=null && !op.IsCancellationRequested)details.Children.Add(new W.Image{Source=image,MaxHeight=300});
        }catch(OperationCanceledException) when(op.IsCancellationRequested){}
        catch(Exception error){DiagnosticLog.Caught("files",error);if(!op.IsCancellationRequested)details.Children.Add(Text("미리보기를 열 수 없습니다."));}
        finally{if(selection==op)selection=null;}
    }
    public void Dispose(){lifetime.Cancel();activeTransfer?.Cancel();}
}
