using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Jindan.Modules.Board;

internal sealed class BoardHtml : WebView2
{
    const string EditorUrl="https://board.jindan.invalid/editor";
    public string Html {get;private set;}
    public string Plain {get;private set;}="";
    public event Action? Changed;
    public bool Ready{get;private set;}
    public async Task ReadForSaveAsync()
    {
        if(!Ready)throw new InvalidOperationException("BOARD_EDITOR_UNAVAILABLE");
        using var value=JsonDocument.Parse(await CoreWebView2.ExecuteScriptAsync("({html:clean(article.innerHTML),text:article.innerText})"));
        Html=value.RootElement.GetProperty("html").GetString()!;
        Plain=value.RootElement.GetProperty("text").GetString()!;
    }
    public BoardHtml(string html,bool edit)
    {
        Html=html;
        var profile=Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan");
        CreationProperties=new(){UserDataFolder=Path.Combine(profile,"board-webview")};
        Loaded+=async(_,_)=>{
            if(CoreWebView2!=null)return;
            try{
                await EnsureCoreWebView2Async();
                var core=CoreWebView2??throw new InvalidOperationException();core.Settings.AreDevToolsEnabled=false;core.Settings.AreHostObjectsAllowed=false;
                core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDefaultScriptDialogsEnabled=false;
                using var input=typeof(BoardHtml).Assembly.GetManifestResourceStream(typeof(BoardHtml),"BoardEditor.html")!;
                using var bytes=new MemoryStream();input.CopyTo(bytes);var page=bytes.ToArray();
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(_,e)=>{
                    bool permitted=e.Request.Uri==EditorUrl&&e.Request.Method=="GET";
                    e.Response=core.Environment.CreateWebResourceResponse(permitted?new MemoryStream(page,false):Stream.Null,
                        permitted?200:403,permitted?"OK":"Forbidden","Content-Type: text/html; charset=utf-8");
                };
                core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=EditorUrl;
                core.NewWindowRequested+=(_,e)=>e.Handled=true;
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.ProcessFailed+=(_,_)=>Ready=false;
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.WebMessageReceived+=(_,e)=>{
                    if(e.Source!=EditorUrl)return;
                    using var json=JsonDocument.Parse(e.WebMessageAsJson);
                    if(!edit){
                        if(json.RootElement.TryGetProperty("openLink",out var href)&&Uri.TryCreate(href.GetString(),UriKind.Absolute,out var url)&&url.Scheme is "http" or "https")
                            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});}
                            catch(Exception ex){Jindan.Contracts.DiagnosticLog.Caught("board",ex);}
                        return;
                    }
                    Html=json.RootElement.GetProperty("html").GetString()!;Plain=json.RootElement.GetProperty("text").GetString()!;
                    Changed?.Invoke();
                };
                core.NavigationCompleted+=async(_,e)=>{
                    if(!e.IsSuccess)return;
                    try{
                        await core.ExecuteScriptAsync("openPost("+JsonSerializer.Serialize(html)+","+(edit?"true":"false")+")");
                        Plain=JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.querySelector('article').innerText"))??"";
                        Ready=true;
                    }catch(Exception ex){Jindan.Contracts.DiagnosticLog.Caught("board",ex);}
                };
                core.Navigate(EditorUrl);
            }catch(Exception ex){Jindan.Contracts.DiagnosticLog.Caught("board",ex);ToolTip="본문을 열 수 없습니다. WebView2 설치 상태를 확인하세요.";}
        };
    }
}
