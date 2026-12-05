using Jindan.Startup;

namespace Jindan.Fluent.Desktop;

internal static class StudioLocalDevelopmentLogin
{
    internal static IStartupServer? Open(string? installation, string[] args)
    {
#if STUDIO_LOCAL_DEVELOPMENT
        if (installation is null && args is ["--studio-local-development"] &&
            StudioDevelopmentFiles.Read(installation) is not null)
            return new LocalSession();
#endif
        return null;
    }

#if STUDIO_LOCAL_DEVELOPMENT
    private sealed class LocalSession : IStartupServer, IStudioLocalDevelopmentSignIn
    {
        private static readonly IReadOnlyList<ProjectChoice> Projects = Array.AsReadOnly(new[]
        {
            new ProjectChoice("studio-local-development", "보고서 스튜디오 로컬 개발", "", "", "로컬 시험용 프로젝트")
        });

        public StartupMember? Member { get; private set; }
        public bool IsAuthenticated => Member is not null;

        public void SignInLocally(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Member = new("studio-local-development", "로컬 개발");
        }

        public Task SignInAsync(string id, string password, CancellationToken ct) =>
            Task.FromException(new InvalidOperationException("STUDIO_LOCAL_LOGIN_ONLY"));

        public Task<IReadOnlyList<ProjectChoice>> ListProjectsAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return IsAuthenticated ? Task.FromResult(Projects)
                : Task.FromException<IReadOnlyList<ProjectChoice>>(new UnauthorizedAccessException());
        }

        public Task<ProjectChoice> CreateProjectAsync(string requestId, NewProject input, CancellationToken ct) =>
            Task.FromException<ProjectChoice>(new InvalidOperationException("STUDIO_LOCAL_PROJECT_READ_ONLY"));

        public void Disconnect() => Member = null;
        public void Dispose() => Disconnect();
    }
#endif
}
