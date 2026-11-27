using System.Windows;
using Jindan.Contracts;
using Jindan.Startup;
using Jindan.Fluent.Shared;
using Jindan.Modules.Dashboard;
using Jindan.Modules.Processes;
using Jindan.Modules.Photos;
using Jindan.Modules.Tasks;
using Jindan.Modules.Files;
namespace Jindan.Fluent.Desktop;

public partial class MainWindow
{
    IProjectWorkspace? workspace;
    ProjectExplorer? explorer;
    void ClearWorkspace(){ explorer?.Dispose(); explorer=null; WorkspaceHost.Children.Clear(); workspace?.Dispose(); workspace=null; }
    void OpenProjectWorkspace()
    {
        ClearWorkspace();
        if(context.SelectedProject is {} project && context.ProjectFile is {} manifest && server is IProjectWorkspaceFactory factory)
        {
            try { workspace=factory.OpenWorkspace(project,manifest); }
            catch (Jindan.Contracts.Cloud.CloudConnectionException error) { DiagnosticLog.Caught("host",error); }
        }
        ShowWorkspace(false);
    }
    void OpenDashboard(object sender,RoutedEventArgs e) => ShowWorkspace(false);
    void OpenExplorer(object sender,RoutedEventArgs e) => ShowWorkspace(true);
    void ShowWorkspace(bool files)
    {
        WorkspaceHost.Children.Clear();
        if(workspace==null){WorkspaceHost.Children.Add(ProjectPanels.Text("프로젝트 연결 정보를 확인해 주세요."));return;}
        if(files && explorer==null){
            explorer=new ProjectExplorer(workspace,App.Installation is {} installed?System.IO.Path.Combine(installed,"modules","engine-worker"):null);
            explorer.SendSource+=OpenReportSource;
        }
        WorkspaceHost.Children.Add(files ? explorer! :
            new ProjectOverview(workspace,new PersonalTaskSection(),new ProcessSection(),new ProjectGallery()));
    }
}
