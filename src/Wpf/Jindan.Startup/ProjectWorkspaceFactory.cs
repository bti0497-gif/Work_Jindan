using Jindan.Contracts;
using Jindan.Contracts.ProjectFiles;
namespace Jindan.Startup;

public interface IProjectWorkspaceFactory
{
    IProjectWorkspace OpenWorkspace(ProjectChoice choice, ProjectFile77 manifest);
}
