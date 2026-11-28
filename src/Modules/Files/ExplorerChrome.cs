using Jindan.Contracts.Drive;
using W=System.Windows.Controls;
using SW=System.Windows;
using I=System.Windows.Input;
using M=System.Windows.Media;
using static Jindan.Fluent.Shared.ProjectPanels;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    readonly Dictionary<string,W.Button> commands=[];
    readonly W.TextBlock counts=Text("");
    readonly W.TextBox address=new(){Visibility=SW.Visibility.Collapsed,VerticalContentAlignment=SW.VerticalAlignment.Center};
    readonly W.Border pathFrame=new(){Background=M.Brushes.White,BorderBrush=M.Brushes.LightSteelBlue,BorderThickness=new(1),CornerRadius=new(5),Padding=new(4,0,4,0)};
    readonly W.ScrollViewer inspector=new(){VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto};
    W.Button cancelTransfer=null!;
    string viewMode="자세히",pane="세부 정보 창";
    SW.GridLength previousRight=new(235);
    static W.TextBlock Glyph(string symbol)=>new(){Text=symbol,FontFamily=new M.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=16,VerticalAlignment=SW.VerticalAlignment.Center};
    W.Button Tool(W.Panel owner,string title,string icon,Func<Task> execute,bool label=false){
        var b=Action(title,"WorkspaceQuiet",async(_,_)=>await Safe(execute));
        var face=new W.StackPanel{Orientation=W.Orientation.Horizontal};
        face.Children.Add(Glyph(icon));if(label)face.Children.Add(new W.TextBlock{Text=title,Margin=new(6,0,0,0)});
        b.Content=face;b.ToolTip=title;b.Padding=new(7,6,7,6);b.Margin=new(1);
        SW.Automation.AutomationProperties.SetName(b,title);
        commands[title]=b;owner.Children.Add(b);return b;
    }
    W.Button BuildChrome(){
        SW.Media.TextOptions.SetTextRenderingMode(this,M.TextRenderingMode.ClearType);
        SW.Media.TextOptions.SetTextFormattingMode(this,M.TextFormattingMode.Display);
        var nav=new W.DockPanel{Margin=new(0,0,0,5)};
        var arrows=new W.StackPanel{Orientation=W.Orientation.Horizontal};W.DockPanel.SetDock(arrows,W.Dock.Left);nav.Children.Add(arrows);
        Tool(arrows,"뒤로","\uE72B",()=>Done(()=>History(-1)));Tool(arrows,"앞으로","\uE72A",()=>Done(()=>History(1)));
        Tool(arrows,"위로","\uE74A",()=>Done(Up));Tool(arrows,"새로 고침","\uE72C",Refresh);
        var find=new W.Grid{Width=180,Margin=new(8,0,0,0)};
        search.Width=double.NaN;search.Padding=new(27,4,3,4);find.Children.Add(search);
        var glass=Glyph("\uE721");glass.Margin=new(7,0,0,0);glass.IsHitTestVisible=false;find.Children.Add(glass);
        var hint=new W.TextBlock{Text="프로젝트 파일 검색",Margin=new(28,0,0,0),VerticalAlignment=SW.VerticalAlignment.Center,IsHitTestVisible=false};
        search.TextChanged+=(_,_)=>hint.Visibility=search.Text.Length==0?SW.Visibility.Visible:SW.Visibility.Collapsed;
        find.Children.Add(hint);W.DockPanel.SetDock(find,W.Dock.Right);nav.Children.Add(find);
        var scope=new W.ComboBox{ItemsSource=new[]{"현재 폴더","프로젝트 전체"},SelectedIndex=0,VerticalContentAlignment=SW.VerticalAlignment.Center,ToolTip="검색 범위"};
        W.DockPanel.SetDock(scope,W.Dock.Right);nav.Children.Add(scope);
        scope.SelectionChanged+=async(_,_)=>{if(scope.SelectedIndex!=1)return;await Safe(ShowProjectSearch);scope.SelectedIndex=0;};
        var path=new W.Grid();path.Children.Add(new W.ScrollViewer{Content=crumbs,HorizontalScrollBarVisibility=W.ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=W.ScrollBarVisibility.Disabled});path.Children.Add(address);
        pathFrame.Child=path;nav.Children.Add(pathFrame);Add(nav,0,0,5);
        pathFrame.MouseLeftButtonUp+=(_,e)=>{if(Ancestor<W.Button>(e.OriginalSource)==null && address.Visibility!=SW.Visibility.Visible){address.Text=string.Join("\\",PathNodes().Select(n=>n.Header));address.Visibility=SW.Visibility.Visible;address.Focus();address.SelectAll();}};
        address.LostKeyboardFocus+=(_,_)=>address.Visibility=SW.Visibility.Collapsed;
        address.KeyDown+=async(_,e)=>{if(e.Key==I.Key.Escape){list.Focus();e.Handled=true;}if(e.Key==I.Key.Enter){e.Handled=true;await Safe(NavigateAddress);}};
        var bar=new W.WrapPanel{Margin=new(0,2,0,6)};Add(bar,1,0,5);
        Tool(bar,"새 폴더","\uE8F4",NewFolder,true);
        Tool(bar,"잘라내기","\uE8C6",()=>Done(()=>Remember(true)),true);Tool(bar,"복사","\uE8C8",()=>Done(()=>Remember(false)),true);Tool(bar,"붙여넣기","\uE77F",Paste,true);
        Tool(bar,"이름 바꾸기","\uE8AC",()=>Done(BeginRename),true);Tool(bar,"삭제","\uE74D",Trash,true);
        void DropMenu(string title,string glyph,Func<W.ContextMenu> make){
            Tool(bar,title,glyph,()=>Done(()=>{var m=make();m.PlacementTarget=commands[title];m.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;m.IsOpen=true;}),true);
        }
        DropMenu("정렬 ▾","\uE8CB",()=>Choices(new[]{"Name","ModifiedTime","Type","Size"}.Select(k=>(ColumnTitle(k),(System.Action)(()=>ChangeSort(k))))));
        DropMenu("보기 ▾","\uE8A9",()=>Choices(new[]{"자세히","큰 아이콘","중간 아이콘","목록","세부 정보 창","미리 보기 창"}.Select(k=>(k,(System.Action)(()=>{if(k.EndsWith("창"))SetPane(k);else SetView(k);})))));
        DropMenu("더 보기","\uE712",MoreMenu);
        var connect=Tool(bar,"드라이브 연결","\uE753",async()=>{
            if(await ConnectAsync(workspace,Owner,lifetime.Token)){connection.Visibility=SW.Visibility.Collapsed;if(!root.IsSelected)Select(root);else await LoadFolder(root,true);}},true);
        var foot=new W.DockPanel{Margin=new(2,4,2,0)};
        var right=new W.StackPanel{Orientation=W.Orientation.Horizontal};right.Children.Add(transfer);
        if(workspace.WorkCacheDirectory!=null)Tool(right,"작업 캐시 관리","\uEEDA",ManageCache,true);
        cancelTransfer=Tool(right,"전송 취소","\uE711",()=>Done(()=>activeTransfer?.Cancel()));cancelTransfer.Visibility=SW.Visibility.Collapsed;
        Tool(right,"자세히","\uE8FD",()=>Done(()=>SetView("자세히")));Tool(right,"큰 아이콘","\uE8A9",()=>Done(()=>SetView("큰 아이콘")));
        W.DockPanel.SetDock(right,W.Dock.Right);foot.Children.Add(right);W.DockPanel.SetDock(counts,W.Dock.Left);foot.Children.Add(counts);foot.Children.Add(notice);Add(foot,3,0,5);
        return connect;
    }
    static W.ContextMenu Choices(IEnumerable<(string title,System.Action action)> items){var menu=new W.ContextMenu();foreach(var (title,act) in items){var item=new W.MenuItem{Header=title};item.Click+=(_,_)=>act();menu.Items.Add(item);}return menu;}
    W.ContextMenu MoreMenu()=>Choices(new (string,System.Action)[]{("휴지통",async()=>await Safe(OpenTrash)),("동기화",async()=>await Safe(Refresh)),("파일 올리기",async()=>await Safe(PickUpload)),("현재 폴더를 작업 사진 폴더로 지정",async()=>await Safe(SetPhotoFolder)),("날짜별로 정리",async()=>await Safe(OrganizePhotos)),("사진 정리 되돌리기",async()=>await Safe(UndoPhotoMoves)),("다운로드",async()=>await Safe(PickDownload)),("웹에서 열기",async()=>await Safe(WebOpen))});
    Stack<W.TreeViewItem> PathNodes(){var nodes=new Stack<W.TreeViewItem>();for(var n=current;n!=null;n=n.Parent as W.TreeViewItem)nodes.Push(n);return nodes;}
    async Task NavigateAddress(){
        var parts=address.Text.Replace('/','\\').Split('\\',StringSplitOptions.RemoveEmptyEntries);
        var n=root;int start=parts.FirstOrDefault()==root.Header.ToString()?1:0;
        foreach(var part in parts.Skip(start)){
            if(part is "." or "..")throw new InvalidDataException();
            SyncTree(n,await workspace.FilesAsync(n.Tag as string,lifetime.Token));
            n=n.Items.OfType<W.TreeViewItem>().Single(x=>Equals(x.Header,part));
        }
        Select(n);address.Visibility=SW.Visibility.Collapsed;list.Focus();
    }
    static string ColumnTitle(string key)=>key switch{"Size"=>"크기","ModifiedTime"=>"수정한 날짜","Type"=>"유형",_=>"이름"};
    void ChangeSort(string key){
        descending=sort==key&&!descending;sort=key;
        foreach(var col in columns.Columns){if(col.Header is W.GridViewColumnHeader h && h.Tag is string tag)h.Content=ColumnTitle(tag)+(tag==sort?(descending?"  ↓":"  ↑"):"");}
        Filter();
    }
    void UpdateChrome(){
        var items=Selected();bool any=items.Length>0,one=items.Length==1;
        foreach(var (key,b) in commands)b.IsEnabled=key switch{
            "뒤로"=>historyIndex>0,"앞으로"=>historyIndex+1<history.Count,"위로"=>current?.Parent is W.TreeViewItem,
            "복사" or "잘라내기" or "삭제"=>any,"이름 바꾸기"=>one,"새 폴더" or "붙여넣기"=>workspace.DriveConnected,_=>true};
        counts.Text=$"{list.Items.Count:N0}개 항목"+(any?$"  ·  {items.Length}개 선택됨  ·  {items.Sum(e=>e.Size):N0} B":"")+"    ";
    }
    void SetPane(string mode){
        if(pane==mode){pane="";previousRight=ColumnDefinitions[4].Width;ColumnDefinitions[4].MinWidth=0;ColumnDefinitions[4].Width=new(0);inspector.Visibility=SW.Visibility.Collapsed;}
        else{pane=mode;ColumnDefinitions[4].MinWidth=150;ColumnDefinitions[4].Width=previousRight;inspector.Visibility=SW.Visibility.Visible;}
        _=Safe(ShowDetails);
    }
    void SetView(string mode){viewMode=mode;SetTiles(mode!="자세히");}
    static W.GridSplitter Splitter()=>new(){Width=4,HorizontalAlignment=SW.HorizontalAlignment.Stretch,VerticalAlignment=SW.VerticalAlignment.Stretch,Background=M.Brushes.AliceBlue,ResizeDirection=W.GridResizeDirection.Columns,ResizeBehavior=W.GridResizeBehavior.PreviousAndNext};
}
