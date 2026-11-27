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
    public event Action<DriveEntry>? SendSource;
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
        root=new(){HeaderTemplate=FolderTemplate(),Header=workspace.Project.Fields.GetValueOrDefault("title","프로젝트"),IsExpanded=true};
        tree.Items.Add(root);
        foreach(var height in new[]{SW.GridLength.Auto,SW.GridLength.Auto,new SW.GridLength(1,SW.GridUnitType.Star),SW.GridLength.Auto})
            RowDefinitions.Add(new(){Height=height});
        foreach(var width in new[]{new SW.GridLength(185),new SW.GridLength(4),new SW.GridLength(1,SW.GridUnitType.Star),new SW.GridLength(4),new SW.GridLength(235)})
            ColumnDefinitions.Add(new(){Width=width});
        ColumnDefinitions[0].MinWidth=110;ColumnDefinitions[2].MinWidth=170;ColumnDefinitions[4].MinWidth=150;
        connection=BuildChrome();list.View=columns;
        Column("이름","Name",205);Column("수정한 날짜","ModifiedTime",132);Column("유형","Type",100);Column("크기","Size",78);
        list.ItemContainerStyle=RowStyle();
        tree.SelectedItemChanged+=async(_,e)=>{if(e.NewValue is W.TreeViewItem folder && workspace.DriveConnected)await Safe(()=>LoadFolder(folder));};
        search.TextChanged+=(_,_)=>Filter();
        list.SelectionChanged+=async(_,_)=>await Safe(ShowDetails);
        list.MouseDoubleClick+=async(_,e)=>{if(RowAt(e.OriginalSource)!=null && !Editing) await Safe(OpenSelected);};
        WireInput();SetupEditing();
        var navigation=new W.DockPanel();
        var trashButton=Action("휴지통","WorkspaceAction",async(_,_)=>await Safe(OpenTrash));
        W.DockPanel.SetDock(trashButton,W.Dock.Bottom);navigation.Children.Add(trashButton);navigation.Children.Add(tree);
        Add(navigation,2,0);Add(Splitter(),2,1);Add(list,2,2);Add(Splitter(),2,3);
        details.Margin=new(12,0,0,0);inspector.Content=details;Add(inspector,2,4);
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
        var h=new W.GridViewColumnHeader{Content=caption,Tag=property};h.Click+=(_,_)=>ChangeSort(property);
        var column=new W.GridViewColumn{Header=h,Width=width};
        if(property=="Name")column.CellTemplate=ExplorerAppearance.FileTemplate(18,false,false);
        else column.DisplayMemberBinding=ExplorerAppearance.Field(property switch{"Type"=>"type","ModifiedTime"=>"date",_=>"size"});
        columns.Columns.Add(column);
    }
    static SW.DataTemplate FolderTemplate()=> (SW.DataTemplate)SW.Markup.XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel Orientation='Horizontal'><TextBlock FontFamily='Segoe MDL2 Assets' Text='&#xE8B7;' Foreground='#A56B05' Margin='2,0,6,0'/><TextBlock Text='{Binding}'/></StackPanel></DataTemplate>");
    static SW.Style RowStyle(){
        var style=new SW.Style(typeof(W.ListViewItem));style.Setters.Add(new SW.Setter(W.Control.PaddingProperty,new SW.Thickness(3,4,3,4)));
        foreach(var (prop,color) in new[]{(SW.UIElement.IsMouseOverProperty,"#ECF5FF"),(W.ListViewItem.IsSelectedProperty,"#CCE6FF")}){
            var t=new SW.Trigger{Property=prop,Value=true};t.Setters.Add(new SW.Setter(W.Control.BackgroundProperty,new System.Windows.Media.BrushConverter().ConvertFromString(color)));style.Triggers.Add(t);}
        return style;
    }
    void Filter(){
        var filtered=rows.Where(r=>r.Name.Contains(search.Text,StringComparison.CurrentCultureIgnoreCase));
        if(sort.Length>0){
            Func<DriveEntry,IComparable?> key=sort switch {"Type"=>e=>ExplorerAppearance.Description(e).Type,"Size"=>e=>e.Size,"ModifiedTime"=>e=>e.ModifiedTime,_=>e=>e.Name};
            filtered=descending?filtered.OrderByDescending(key):filtered.OrderBy(key);
        }
        list.ItemsSource=filtered.ToArray();UpdateChrome();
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
            rows=result;SyncTree(folder,rows);folder.IsExpanded=true;Filter();notice.Text="";Log("success",rows.Count);
        }catch(OperationCanceledException){Log("cancelled",code:"CANCELLED");throw;}
        catch(Exception error){Log("failure",code:error.Message);throw;}
        finally{if(listing==op)listing=null;}
    }
    void SyncTree(W.TreeViewItem folder,IReadOnlyList<DriveEntry> entries){
        foreach(var placeholder in folder.Items.OfType<W.TextBlock>().ToArray())folder.Items.Remove(placeholder);
        var children=entries.Where(x=>x.IsFolder).ToDictionary(x=>x.Id);
        foreach(var old in folder.Items.OfType<W.TreeViewItem>().ToArray()){
            if(children.Remove((string)old.Tag,out var entry))old.Header=entry.Name;
            else folder.Items.Remove(old);
        }
        foreach(var child in children.Values){
            var item=new W.TreeViewItem{HeaderTemplate=FolderTemplate(),Header=child.Name,Tag=child.Id};
            var placeholder=new W.TextBlock{Text="불러오는 중…"};item.Items.Add(placeholder);
            item.Expanded+=async(sender,args)=>{
                if(args.OriginalSource!=item || !item.Items.Contains(placeholder))return;
                await Safe(async()=>{var contents=await workspace.FilesAsync(child.Id,lifetime.Token);item.Items.Remove(placeholder);SyncTree(item,contents);});
            };
            folder.Items.Add(item);
        }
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
        UpdateChrome();selection?.Cancel();conflictButton=null;details.Children.Clear();if(pane=="")return;var selected=Selected();
        if(selected.Length!=1){if(selected.Length>1)details.Children.Add(Text($"{selected.Length}개 선택됨",18));return;}
        var file=selected[0];using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);selection=op;
        try{
            details.Children.Add(Text(file.Name,18));details.Children.Add(Text(ExplorerAppearance.Description(file).Type));
            if(!file.IsFolder)details.Children.Add(Text($"크기   {file.Size:N0} 바이트"));
            if(file.ModifiedTime is {} time && time!=DateTimeOffset.UnixEpoch)details.Children.Add(Text($"수정일   {file.ModifiedTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"정보 없음"}"));
            details.Children.Add(Text($"수정한 사람   {file.ModifiedBy??"정보 없음"}"));
            if(!file.IsFolder)details.Children.Add(Action("내 PC에서 열기","WorkspaceAction",async(_,_)=>await Safe(()=>LocalOpen(file))));
            if(ReportDrivePicker.Accepts(file) && SendSource!=null) details.Children.Add(Action("보고서 스튜디오에서 열기","WorkspaceAction",(_,_)=>SendSource(file)));
            if(!file.IsFolder && working!=null && !file.MimeType.StartsWith("application/vnd.google-apps.",StringComparison.Ordinal)){details.Children.Add(Action("버전 · 편집 상태","WorkspaceAction",async(_,_)=>await Safe(async()=>{
                await ShowVersions(file);})));
                if(EditStatus(file)!=""){
                    var finish=Action("편집 마치기","WorkspaceAction",async(_,_)=>await Safe(async()=>{
                        if(await working.Finish(file.Id,lifetime.Token))await ShowDetails();
                    }));finish.ToolTip="연결 프로그램에서 저장하고 닫은 후 선택하세요.";details.Children.Add(finish);
                }
                conflictButton=Action("충돌 해결","WorkspaceAction",async(_,_)=>await Safe(async()=>{await working.Flush(true,true,lifetime.Token);}));
                conflictButton.Tag=file.Id;conflictButton.Visibility=EditStatus(file)=="충돌"?SW.Visibility.Visible:SW.Visibility.Collapsed;details.Children.Add(conflictButton);}
            var image=CanPreview(file)?await ImageAsync(workspace,file,520,op.Token):file.MimeType=="application/pdf"?await PdfFirstPage.Render(workspace,file,previewEngine,op.Token):null;
            if(!op.IsCancellationRequested)details.Children.Insert(0,new W.Image{Source=image??ExplorerAppearance.Description(file).Icon,MaxHeight=pane=="미리 보기 창"?480:205,Margin=new(0,8,0,8)});
        }catch(OperationCanceledException) when(op.IsCancellationRequested){}
        catch(Exception error){DiagnosticLog.Caught("files",error);if(!op.IsCancellationRequested)details.Children.Add(Text("미리보기를 열 수 없습니다."));}
        finally{if(selection==op)selection=null;}
    }
    public void Dispose(){editTimer.Stop();lifetime.Cancel();activeTransfer?.Cancel();working?.Dispose();}
}
