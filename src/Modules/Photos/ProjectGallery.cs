using W = System.Windows.Controls;
using Jindan.Contracts;
using Jindan.Fluent.Shared;
using static Jindan.Fluent.Shared.ProjectPanels;
using Jindan.Core;
using Jindan.Contracts.Drive;
using System.Windows.Media;
namespace Jindan.Modules.Photos;
public sealed class ProjectGallery : IProjectSection
{
    public System.Windows.FrameworkElement Create(IProjectWorkspace workspace,IReadOnlyList<WorkRecord> processes,DateOnly today)
    {
        var body=new W.StackPanel();
        body.Children.Add(Text("작업 사진",18));
        var status=Text(""); body.Children.Add(status);
        var strip=new W.WrapPanel();body.Children.Add(strip);
        var lifetime=new CancellationTokenSource(); var ct=lifetime.Token;
        async Task Load()
        {
            status.Text="프로젝트 폴더에서 사진을 찾는 중…";
            var folders=new Queue<string?>();folders.Enqueue(null);var seen=new HashSet<string>();
            var pictures=new List<DriveEntry>();
            int visited=0;
            while(folders.Count>0 && visited++<80)
            {
                var rows=await workspace.FilesAsync(folders.Dequeue(),ct);
                foreach(var row in rows.Where(r=>seen.Add(r.Id)))
                    if(row.IsFolder)folders.Enqueue(row.Id);else if(CanPreview(row))pictures.Add(row);
            }
            ct.ThrowIfCancellationRequested();
            foreach(var photo in pictures.OrderByDescending(p=>p.ModifiedTime).ThenBy(p=>p.Name).Take(8))
            {
                var thumb=await ImageAsync(workspace,photo,192,ct);ct.ThrowIfCancellationRequested();
                var button=Action(photo.Name,"WorkspaceQuiet",async(s,e)=>{
                    try
                    {
                        var image=await ImageAsync(workspace,photo,1400,ct);ct.ThrowIfCancellationRequested();
                        var viewer=new System.Windows.Window {Title=photo.Name,Owner=System.Windows.Window.GetWindow(body),
                            Width=850,Height=650,Content=new W.Image {Source=image,Stretch=Stretch.Uniform}};
                        viewer.ShowDialog();
                    }
                    catch(OperationCanceledException cancelled) when(ct.IsCancellationRequested) { DiagnosticLog.Caught("photos",cancelled); }
                    catch(Exception error) { DiagnosticLog.Caught("photos",error);status.Text="사진을 열지 못했습니다."; }
                });
                button.Content=new W.Image{Source=thumb,Width=160,Height=110,Stretch=Stretch.Uniform};
                button.ToolTip=photo.Name;strip.Children.Add(button);
            }
            status.Text=folders.Count>0?"처음 80개 폴더의 최근 사진":pictures.Count==0?"미리 볼 사진이 없습니다.":$"최근 사진 {strip.Children.Count}장";
        }
        var connect=Action("드라이브 연결","WorkspaceAction",async(s,e)=>{
            var button=(W.Button)s;button.IsEnabled=false;
            try { if(await ConnectAsync(workspace,System.Windows.Window.GetWindow(body),ct)){button.Visibility=System.Windows.Visibility.Collapsed;await Load();} }
            catch(OperationCanceledException cancelled) when(ct.IsCancellationRequested) { DiagnosticLog.Caught("photos",cancelled); }
            catch(Exception error){DiagnosticLog.Caught("photos",error); status.Text="드라이브 연결과 폴더 읽기 권한을 확인해 주세요.";}
            finally{button.IsEnabled=true;}
        });
        body.Children.Add(connect);body.Unloaded+=(_,_)=>lifetime.Cancel();
        body.Loaded+=async(_,_)=>{
            connect.Visibility=!workspace.DriveConnected && workspace.HasDriveRoot?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
            if(!workspace.DriveConnected){status.Text=workspace.HasDriveRoot?"드라이브를 연결하면 프로젝트 사진이 표시됩니다.":"프로젝트에 드라이브 폴더가 지정되지 않았습니다.";return;}
            try{await Load();}catch(OperationCanceledException cancelled) when(ct.IsCancellationRequested) { DiagnosticLog.Caught("photos",cancelled); }
            catch(Exception error){DiagnosticLog.Caught("photos",error);status.Text="사진을 불러오지 못했습니다.";}
        };
        return Card(body);
    }
            if(workspace.HasDriveRoot && !workspace.DriveConnected){
                try{await workspace.ConnectConfiguredAsync(false,ct);}catch(Exception error){DiagnosticLog.Caught("photos",error);}
            }
            if(ct.IsCancellationRequested)return;
}
