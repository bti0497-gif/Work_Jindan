using Jindan.Contracts;
using Jindan.Fluent.Shared;
using System.IO;
using System.Text.Json;
using W=System.Windows.Controls;
using SW=System.Windows;

namespace Jindan.Modules.Members;

public sealed class TeamMembersWindow : CommunityDialog
{
    readonly ITeamMembers service;
    readonly W.DataGrid grid=Grid();
    readonly W.CheckBox inactive=new(){Content="비활성 회원 포함",VerticalAlignment=SW.VerticalAlignment.Center};
    IReadOnlyList<TeamMember> members=[];
    readonly W.Button edit,off,on;
    sealed record Row(TeamMember Member){
        public string Login=>Member.Login;public string Name=>Member.Name;public string Position=>Member.Position;
        public string Role=>Member.Admin?"관리자":"일반";public string State=>Member.Active?"활성":"비활성";
    }
    TeamMember[] Selected=>grid.SelectedItems.OfType<Row>().Select(x=>x.Member).ToArray();
    public TeamMembersWindow(ITeamMembers service):base("회원관리","members",820,500){
        this.service=service;
        Button("회원 추가",()=>Form(null));edit=Button("수정",()=>Form(Selected.Single()));
        off=Button("비활성화",()=>Activate(false));on=Button("활성화",()=>Activate(true));Button("새로 고침",LoadRows);
        Actions.Children.Add(inactive);inactive.Click+=(_,_)=>Display();
        foreach(var c in new[]{("아이디","Login"),("이름","Name"),("직책","Position"),("등급","Role"),("상태","State")})Column(grid,c.Item1,c.Item2,1);
        grid.SelectionMode=W.DataGridSelectionMode.Extended;Body.Children.Add(grid);grid.SelectionChanged+=(_,_)=>Buttons();
        Buttons();Loaded+=async(_,_)=>await Run(LoadRows);
    }
    async Task LoadRows(){
        if(!service.IsAdmin){Actions.IsEnabled=false;grid.ItemsSource=null;Notice.Text="관리자만 회원을 관리할 수 있습니다.";return;}
        members=await service.MembersAsync(Lifetime.Token);Display();
    }
    void Display(){grid.ItemsSource=members.Where(m=>m.Active || inactive.IsChecked==true).Select(m=>new Row(m)).ToArray();Buttons();}
    void Buttons(){var rows=Selected;edit.IsEnabled=rows.Length==1;off.IsEnabled=rows.Length>0&&rows.All(m=>m.Active&&m.Uid!=service.CurrentUid);on.IsEnabled=rows.Length>0&&rows.All(m=>!m.Active);}
    async Task Form(TeamMember? m){var f=new MemberEntryWindow(service,m){Owner=this};if(f.ShowDialog()==true)await LoadRows();}
    async Task Activate(bool active){
        var rows=Selected;if(rows.Length==0)return;
        if(SW.MessageBox.Show(this,$"선택한 회원 {rows.Length}명을 {(active?"활성화":"비활성화")}할까요?","회원관리",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        await service.ActivateAsync(rows,active,Lifetime.Token);await LoadRows();
    }
}

public sealed class MemberEntryWindow : CommunityDialog
{
    public MemberEntryWindow(ITeamMembers service,TeamMember? member):base(member==null?"회원 추가":"회원 수정","members",460,440){
        var original=member??new("","","","사원",false,true,"");
        var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("member:"+original.Uid)));
        var path=Path.Combine(service.DraftDirectory,key+".member.json");
        var initial=original;
        if(File.Exists(path)&&JsonSerializer.Deserialize<TeamMember>(File.ReadAllBytes(path)) is {} draft){
            if(draft.Version==original.Version || SW.MessageBox.Show($"최신 정보: {original.Name} / {original.Position}\n보관한 입력: {draft.Name} / {draft.Position}\n초안을 불러올까요?","변경 내용 비교",SW.MessageBoxButton.YesNo)==SW.MessageBoxResult.Yes)
                initial=original with{Login=draft.Login,Name=draft.Name,Position=draft.Position,Admin=draft.Admin};
        }
        var panel=new W.StackPanel();Body.Children.Add(panel);
        W.TextBox Field(string label,string value){panel.Children.Add(ProjectPanels.Text(label));var b=new W.TextBox{Text=value};panel.Children.Add(b);return b;}
        var login=Field("아이디",initial.Login);login.IsReadOnly=member!=null;
        var name=Field("이름",initial.Name);var position=Field("직책",initial.Position);
        var admin=new W.CheckBox{Content="관리자 권한",IsChecked=initial.Admin,IsEnabled=member?.Uid!=service.CurrentUid};panel.Children.Add(admin);
        var password=new W.PasswordBox();
        if(member==null){panel.Children.Add(ProjectPanels.Text("초기 비밀번호"));panel.Children.Add(password);}
        TeamMember Input()=>original with{Login=login.Text.Trim(),Name=name.Text.Trim(),Position=position.Text.Trim(),Admin=admin.IsChecked==true};
        bool saved=false;
        var save=ProjectPanels.Action("저장","WorkspaceAction",async(_,_)=>{
            var input=Input();
            if(await Run(async()=>{ManagementDialog.Persist(path,input);await service.SaveMemberAsync(input,password.Password,Lifetime.Token);File.Delete(path);})){
                saved=true;password.Clear();DialogResult=true;
            }
        });Actions.Children.Add(save);
        Closing+=(_,_)=>{if(!Busy&&!saved&&Input()!=original)ManagementDialog.Persist(path,Input());};
        Closed+=(_,_)=>password.Clear();
    }
}
public sealed class OwnPasswordWindow : CommunityDialog
{
    public OwnPasswordWindow(ITeamMembers service):base("내 비밀번호 변경","members",430,330){
        var panel=new W.StackPanel();Body.Children.Add(panel);
        W.PasswordBox Field(string label){panel.Children.Add(ProjectPanels.Text(label));var b=new W.PasswordBox();panel.Children.Add(b);return b;}
        var current=Field("현재 비밀번호");var next=Field("새 비밀번호 (4자 이상)");var confirm=Field("새 비밀번호 확인");
        Actions.Children.Add(ProjectPanels.Action("변경","WorkspaceAction",async(_,_)=>{
            if(next.Password!=confirm.Password||next.Password.Length<4){Notice.Text="새 비밀번호와 확인 입력을 확인하세요.";return;}
            if(await Run(()=>service.ChangePasswordAsync(current.Password,next.Password,Lifetime.Token))){SW.MessageBox.Show(this,"비밀번호를 변경했습니다.");DialogResult=true;}
        }));
        Closed+=(_,_)=>{current.Clear();next.Clear();confirm.Clear();};
    }
}
