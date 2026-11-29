using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ReportStudio.Contracts;

namespace Jindan.Fluent.Desktop;

internal static class SubscriptionWindow
{
    internal static async Task<bool> ConnectAsync(Window owner,CodexReportEditAgent agent,CancellationToken ct,bool showConnected)
    {
        var state=await agent.CheckConnectionAsync(ct);
        if(state.Connected && !showConnected)return true;
        var panel=new StackPanel { Margin=new(18) };
        var message=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,12) };
        var buttons=new WrapPanel();
        var window=new Window{Owner=owner,Title="내 AI 구독",Width=430,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel};
        panel.Children.Add(message);panel.Children.Add(buttons);
        Button Button(string name){var b=new Button{Content=name,Padding=new(8,4,8,4),Margin=new(0,0,6,0)};buttons.Children.Add(b);return b;}
        var install=Button("공식 설치 안내");var check=Button("다시 확인");var login=Button("ChatGPT 로그인");var close=Button("닫기");
        void Refresh(){
            message.Text=state.Message+(state.Connected?"":"\n분석·재현·수동 편집은 계속 사용할 수 있습니다.");
            install.Visibility=state.Status is AiStatus.MissingCli or AiStatus.UnsupportedVersion?Visibility.Visible:Visibility.Collapsed;
            login.Visibility=state.Status==AiStatus.LoginRequired?Visibility.Visible:Visibility.Collapsed;
        }
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Query(bool signIn){
            buttons.IsEnabled=false;
            try{state=signIn?await agent.LoginAsync(lifetime.Token):await agent.CheckConnectionAsync(lifetime.Token);Refresh();}
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){ }
            catch(Exception){message.Text="연결을 확인할 수 없습니다. 다시 확인하세요.";}
            finally{buttons.IsEnabled=true;}
        }
        install.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("https://developers.openai.com/codex/cli"){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception){message.Text="https://developers.openai.com/codex/cli";}};
        check.Click+=async(_,_)=>await Query(false);login.Click+=async(_,_)=>await Query(true);
        close.Click+=(_,_)=>window.Close();window.Closed+=(_,_)=>lifetime.Cancel();
        using var cancel=ct.Register(()=>window.Dispatcher.BeginInvoke(new Action(()=>{if(window.IsVisible)window.Close();})));
        ct.ThrowIfCancellationRequested();Refresh();window.ShowDialog();return state.Connected;
    }
}
