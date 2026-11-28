using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Jindan.Contracts;

namespace Jindan.Fluent.Shared;

public sealed class WorkEntryDialog : Window
{
    readonly TextBox title=new(),source=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=145};
    readonly DatePicker start=new(),end=new();
    readonly RichTextBox rich=new(){Height=145,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBlock status=ProjectPanels.Text("");
    readonly string path;
    WorkChange baseline;
    bool richChanged,saving,done;
    static readonly Regex Tags=new(@"(<[^>]*>)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static bool RichSupported(string html)=>Tags.Matches(html).All(m=>Regex.IsMatch(m.Value,@"^</?(b|strong|i|em|u|p|div|br)\s*/?>$",RegexOptions.IgnoreCase));
    internal static FlowDocument Display(string html){
        var doc=new FlowDocument();var p=new Paragraph{Margin=new(0)};doc.Blocks.Add(p);
        int b=0,i=0,u=0;bool boundary=false;
        foreach(var piece in Tags.Split(html)){
            if(piece.StartsWith('<')&&piece.EndsWith('>')){
                var tag=piece.Trim('<','>',' ').TrimEnd('/').ToLowerInvariant();
                switch(tag){
                    case "b":case "strong":b++;break;case "/b":case "/strong":b=Math.Max(0,b-1);break;
                    case "i":case "em":i++;break;case "/i":case "/em":i=Math.Max(0,i-1);break;
                    case "u":u++;break;case "/u":u=Math.Max(0,u-1);break;
                    case "br":p.Inlines.Add(new LineBreak());break;
                    case "div":case "p":if(p.Inlines.Count>0)boundary=true;break;
                    case "/div":case "/p":boundary=true;break;
                }
            }else if(piece.Length>0){
                if(boundary){p=new Paragraph{Margin=new(0)};doc.Blocks.Add(p);boundary=false;}
                var run=new Run(WebUtility.HtmlDecode(piece)){FontWeight=b>0?FontWeights.Bold:FontWeights.Normal,FontStyle=i>0?FontStyles.Italic:FontStyles.Normal};
                if(u>0)run.TextDecorations=TextDecorations.Underline;p.Inlines.Add(run);
            }
        }
        return doc;
    }
    static string Html(FlowDocument doc){
        string InlineHtml(Inline element){
            if(element is LineBreak)return "<br>";
            if(element is Span span)return string.Concat(span.Inlines.Select(InlineHtml));
            if(element is not Run run)return "";
            string s=WebUtility.HtmlEncode(run.Text);
            if(run.FontWeight>=FontWeights.Bold)s="<b>"+s+"</b>";
            if(run.FontStyle==FontStyles.Italic)s="<i>"+s+"</i>";
            if(run.TextDecorations?.Count>0 || run.Parent is Underline)s="<u>"+s+"</u>";
            return s;
        }
        return string.Concat(doc.Blocks.OfType<Paragraph>().Select(p=>"<div>"+string.Concat(p.Inlines.Select(InlineHtml))+"</div>"));
    }
    public WorkEntryDialog(IWorkManagement service,WorkChange initial,Func<WorkChange,Task> save,Func<Exception,string> error){
        bool project=initial.Kind==WorkKind.Project;
        Title=(project?"프로젝트":"공정")+(initial.Action==WorkAction.Create?" 추가":" 상세 · 수정");
        Width=570;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        path=DraftPath(service,initial);baseline=initial;
        if(File.Exists(path)){
            var draft=JsonSerializer.Deserialize<WorkChange>(File.ReadAllBytes(path))??throw new InvalidDataException();
            if(draft.Version==initial.Version){baseline=draft;status.Text="저장된 입력 초안을 복구했습니다.";}
            else if(MessageBox.Show("서버에 새 버전이 있습니다.\n최신 제목: "+initial.Title+"\n최신 기간: "+initial.Start+" – "+initial.End+"\n최신 주요 내용: "+initial.Content+"\n\n이 버전을 기준으로 이전 초안을 불러올까요?","초안 비교",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                baseline=draft with{Version=initial.Version};
        }
        var panel=new StackPanel{Margin=new(20)};ProjectPanels.Theme(this);Content=panel;
        void Field(string label,Control control){panel.Children.Add(ProjectPanels.Text(label));panel.Children.Add(control);}
        title.Text=baseline.Title;Field(project?"프로젝트 명":"공정 명칭",title);
        start.SelectedDate=DateTime.TryParse(baseline.Start,out var first)?first:null;end.SelectedDate=DateTime.TryParse(baseline.End,out var last)?last:null;
        var dates=new WrapPanel();panel.Children.Add(dates);
        foreach(var (label,picker) in new[]{("시작일",start),("종료일",end)}){dates.Children.Add(ProjectPanels.Text(label));dates.Children.Add(picker);picker.Margin=new(6,5,18,5);}
        bool useRich=project&&RichSupported(baseline.Content);
        if(project){
            if(useRich){
                var tools=new WrapPanel();panel.Children.Add(ProjectPanels.Text("주요 내용"));panel.Children.Add(tools);
                foreach(var (label,command) in new[]{("굵게",EditingCommands.ToggleBold),("기울임",EditingCommands.ToggleItalic),("밑줄",EditingCommands.ToggleUnderline)})
                    tools.Children.Add(new Button{Content=label,Command=command,CommandTarget=rich,Padding=new(9,3,9,3)});
                rich.Document=Display(baseline.Content);rich.TextChanged+=(_,_)=>richChanged=true;panel.Children.Add(rich);
            }else{source.Text=baseline.Content;Field("주요 내용 · 기존 HTML 원문",source);}
        }
        WorkChange Input()=>baseline with{Title=title.Text.Trim(),Start=start.SelectedDate?.ToString("yyyy-MM-dd")??"",End=end.SelectedDate?.ToString("yyyy-MM-dd")??"",
            Content=project?(useRich?(richChanged?Html(rich.Document):baseline.Content):source.Text):""};
        panel.Children.Add(status);
        var controls=new WrapPanel();panel.Children.Add(controls);
        controls.Children.Add(ProjectPanels.Action("저장","WorkspaceAction",async(_,_)=>{
            var edit=Input();
            if(edit.Title.Length==0||start.SelectedDate==null||end.SelectedDate==null||start.SelectedDate>end.SelectedDate){status.Text="이름과 기간을 확인하세요. 시작일은 종료일보다 늦을 수 없습니다.";return;}
            saving=true;panel.IsEnabled=false;
            try{ManagementDialog.Persist(path,edit);await save(edit);File.Delete(path);done=true;}
            catch(Exception ex){DiagnosticLog.Caught(project?"projects":"processes",ex);status.Text=error(ex);}
            finally{saving=false;panel.IsEnabled=true;}
            if(done)Close();
        }));
        controls.Children.Add(ProjectPanels.Action("닫기","WorkspaceQuiet",(_,_)=>Close()));
        Closing+=(_,e)=>{
            if(saving){e.Cancel=true;return;}
            if(!done && Input()!=initial){
                var answer=MessageBox.Show(this,"입력을 초안으로 보관할까요?","편집 닫기",MessageBoxButton.YesNoCancel);
                if(answer==MessageBoxResult.Cancel)e.Cancel=true;
                else if(answer==MessageBoxResult.Yes)ManagementDialog.Persist(path,Input());else File.Delete(path);
            }
        };
    }
    internal static string DraftPath(IWorkManagement service,WorkChange initial){
        string identity=initial.Kind+"|"+initial.Parent+"|"+(initial.Action==WorkAction.Create?"new":initial.Id);
        return Path.Combine(service.DraftDirectory,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))+".draft.json");
    }
    public static FrameworkElement Preview(string html)=>new FlowDocumentScrollViewer{Document=Display(html),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsToolBarVisible=false,MinHeight=65,MaxHeight=150};
}
