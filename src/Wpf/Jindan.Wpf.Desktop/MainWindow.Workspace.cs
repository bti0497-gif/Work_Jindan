using System.Windows;
using Jindan.Contracts;
using Jindan.Startup;
using Jindan.Fluent.Shared;
using Jindan.Modules.Dashboard;
using Jindan.Modules.Processes;
using Jindan.Modules.Projects;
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
        MembersMenu.IsEnabled=workspace?.Members.IsAdmin==true;
        ShowWorkspace(false);
    }
    void OpenBoard(object sender,RoutedEventArgs e){if(workspace!=null)new Jindan.Modules.Board.TeamBoardWindow(workspace.Board){Owner=this}.ShowDialog();}
    void OpenMembers(object sender,RoutedEventArgs e){if(workspace?.Members.IsAdmin==true)new Jindan.Modules.Members.TeamMembersWindow(workspace.Members){Owner=this}.ShowDialog();}
    void OwnPassword(object sender,RoutedEventArgs e){if(workspace!=null)new Jindan.Modules.Members.OwnPasswordWindow(workspace.Members){Owner=this}.ShowDialog();}
    void ManageTasks(object sender,RoutedEventArgs e){
        if(workspace==null)return;
        var dialog=new TeamTaskWindow(workspace.TeamTasks){Owner=this};
        dialog.Saved+=()=>{if(WorkspaceHost.Children.OfType<ProjectOverview>().Any())ShowWorkspace(false);};
        dialog.ShowDialog();
    }
    void ManageProjects(object sender,RoutedEventArgs e){
        if(workspace!=null)OpenManagement(new ProjectManagement(workspace.Management, id =>
            id!=CurrentProject?.Id || (reportStudio==null && explorer?.HasEditingFiles!=true && explorer?.HasPendingTransfers!=true)));
    }
    void ManageProcesses(object sender,RoutedEventArgs e)=>OpenProcesses();
    void OpenProcesses(){if(workspace!=null)OpenManagement(new ProcessManagement(workspace.Management));}
    void OpenManagement(ManagementDialog dialog){
        dialog.Owner=this;
        dialog.Saved+=()=>{
            if(workspace==null||context.SelectedProject==null)return;
            if(workspace.Project.Fields.GetValueOrDefault("deleted")=="true")return;
            context.RefreshProject(workspace.Project);
            AppTitle.Title=Title=$"더죤환경기술 · {context.SelectedProject!.Name}";
            if(WorkspaceHost.Children.OfType<ProjectOverview>().Any())ShowWorkspace(false);
        };
        dialog.ShowDialog();
        if(workspace?.Project.Fields.GetValueOrDefault("deleted")=="true")RunStartup(true);
    }
    void OpenDashboard(object sender,RoutedEventArgs e) => ShowWorkspace(false);
    void OpenExplorer(object sender,RoutedEventArgs e) => ShowWorkspace(true);
    void ShowWorkspace(bool files)
    {
        WorkspaceHost.Children.Clear();
        if(workspace==null)
        {
            WorkspaceHost.Children.Add(ProjectPanels.Text(server is IStudioLocalDevelopmentSignIn
                ? "로컬 프로젝트가 열렸습니다. 위 메뉴에서 보고서 스튜디오를 선택해 주세요."
                : "프로젝트 연결 정보를 확인해 주세요."));
            return;
        }
        if(files && explorer==null){
            explorer=new ProjectExplorer(workspace,App.Installation is {} installed?System.IO.Path.Combine(installed,"modules","engine-worker"):null);
            explorer.SendSource+=OpenReportSource;
        }
        WorkspaceHost.Children.Add(files ? explorer! :
            new ProjectOverview(workspace,new PersonalTaskSection(),new ProcessSection(OpenProcesses),new ProjectGallery()));
    }
}
