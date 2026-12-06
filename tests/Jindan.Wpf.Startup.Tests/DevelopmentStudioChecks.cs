using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Fluent.Desktop;
using Jindan.Startup;
using ReportStudio.Contracts;
using ReportStudio.Launch;

internal static class DevelopmentStudioChecks
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private sealed class Replay : IStudioAiRunner
    {
        internal int Requests { get; private set; }
        internal int Decisions { get; private set; }
        public void ObserveRequest(string phase,AiJob? job,AiError? error,int items,long elapsedMs,AiRequestStage? stage=null)
        {
            if (phase=="success" && job==AiJob.HarnessReview) Decisions=items;
        }
        public Task<AiStatus> StatusAsync(CancellationToken ct) => Task.FromResult(AiStatus.Connected);
        public async Task<AiAnswer> RunAsync(AiRequest request, IReadOnlyList<byte[]> images, Func<string, Task> progress, CancellationToken ct)
        {
            if (request.Kind != AiJob.HarnessReview || request.IssueId != "synthetic-issue" ||
                request.Evidence.First().Excerpt != "synthetic-only" ||
                !request.Attachments.Select(image => image.Purpose).SequenceEqual(["source", "draft"]) ||
                images.Count != 2 || images.Any(image => !image.AsSpan().SequenceEqual(Png)))
                throw new InvalidDataException("Unexpected synthetic harness request.");
            Requests++;
            await progress("proposing");
            return new([new("item-A", "uncertain", ["source"], "합성 검토", "medium")], [], []);
        }
    }

    internal static async Task Run(Action<bool, string> check)
    {
        using var timing = JsonDocument.Parse("""
            {"schema":"jindan-diag/1","time":"2026-12-05T00:00:00Z","app":"studio","runId":"3d3c9118-9354-45d3-8444-519e5ff08438",
             "seq":1,"module":"worker","appVersion":"1.0","moduleVersion":"1.0","event":"worker.run","phase":"info","elapsedMs":50,
             "code":null,"error":null,"repeat":1,"flow":null,"ctx":{"operation":"restore","stage":"fit-figures",
                "observations":8,"prepareMs":4,"sourceMs":5,"draftMs":20,"pixelMs":5,"witnessMs":5}}
            """);
        check(DiagnosticLog.IsTransferable(timing.RootElement), "the host accepts Studio's numeric phase timings in a diagnostic bundle");
        var local = StudioDevelopmentFiles.Read(null) ?? throw new InvalidOperationException("Build with a Studio Debug checkout.");
        check(File.Exists(local.Entry) && File.Exists(local.Node) && StudioDevelopmentFiles.Read("installed-fixture") == null &&
            Path.GetRelativePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), local.SessionsDirectory) ==
                Path.Combine("Deojon", "Jindan", "studio-development-sessions"),
            "Debug host binds the verified Studio build and keeps installed resolution separate");
        await LocalLoginAsync(check);
        var runtime = Environment.ProcessPath!;
        using var admission = new CancellationTokenSource(TimeSpan.FromSeconds(115));
        if (StudioDevelopmentCodex.Read(null) is { } cli)
        {
            var member = new CodexReportEditAgent("studio-development-fixture", cli);
            var calls = 0;
            var cold = await cli.IsVerifiedAsync(ct => ++calls == 1
                ? Task.FromException<bool>(new OperationCanceledException())
                : member.CheckVersionAsync(cli.Executable,ct), admission.Token);
            check(cold && calls == 2 && await cli.IsVerifiedAsync(_ => Task.FromResult(false),admission.Token),
                "a timed out admission is retried once and subsequent admission reuses its exact binary verification");
            check(await member.IsSupportedAsync(cli.Executable, admission.Token) && StudioDevelopmentCodex.Read("installed-fixture") == null &&
                !CodexRunner.IsSupported(StudioDevelopmentCodex.Version),
                "only the Debug opt-in admits the probed CLI binary and installed resolution stays separate");
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var context = new StudioContext("synthetic", "project:studio-dev", "개발 연결 합성 시험", local.Root, local.Node,
            Path.GetFullPath(Path.Combine("artifacts", "studio-development-check", Guid.NewGuid().ToString("N"))));
        using var child = await StudioHost.StartAsync(runtime, typeof(DevelopmentStudioChecks).Assembly.Location, context, () => true, limit.Token);
        var replay = new Replay();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var server = StudioAiHost.ServeAsync(child.ProcessId, () => true, replay, lifetime.Token);
        try
        {
            await child.WaitForExitAsync(limit.Token);
            check(child.ExitCode == 0 && replay.Requests == 1, "parent-bound Studio connection completes one harness.review v2 request with two PNGs");
            check(replay.Decisions == 1, "a successful advisory answer records its decision even with zero operations");
        }
        finally
        {
            await lifetime.CancelAsync();
            await server;
        }
        await ReopenAsync(check, local, runtime, limit.Token);
    }

    private static async Task LocalLoginAsync(Action<bool, string> check)
    {
        const string flag = "--studio-local-development";
        check(StudioLocalDevelopmentLogin.Open(null, []) is null &&
            StudioLocalDevelopmentLogin.Open("installed-fixture", [flag]) is null &&
            StudioLocalDevelopmentLogin.Open(null, [flag, "--another-option"]) is null,
            "only the explicit standalone Debug argument opens local login");
        using var session = StudioLocalDevelopmentLogin.Open(null, [flag])
            ?? throw new InvalidOperationException("The development login is missing.");
        check(session is not IProjectFileServer && !session.IsAuthenticated && session.Member is null,
            "local login starts signed out and exposes no company project file service");
        try
        {
            await session.ListProjectsAsync(default);
            throw new InvalidOperationException("A signed out session listed projects.");
        }
        catch (UnauthorizedAccessException) { }
        var login = (IStudioLocalDevelopmentSignIn)session;
        login.SignInLocally(default);
        check(session.IsAuthenticated && session.Member?.Id == "studio-local-development" &&
            (await session.ListProjectsAsync(default)).Single().Id == "studio-local-development",
            "password-free login selects only the synthetic local project");
        try
        {
            await session.CreateProjectAsync("synthetic", new("synthetic", default, default, ""), default);
            throw new InvalidOperationException("The local session created a project.");
        }
        catch (InvalidOperationException error) when (error.Message == "STUDIO_LOCAL_PROJECT_READ_ONLY") { }
        session.Disconnect();
        check(!session.IsAuthenticated && session.Member is null, "disconnect revokes the in-memory local session");
    }

    internal static async Task ProbeLocalProfileAsync(Action<bool, string> check)
    {
        var configured = StudioDevelopmentCodex.Read(null, localSession: true)
            ?? throw new InvalidOperationException("The development CLI is missing.");
        if (configured.Profile is not { } profile)
            throw new InvalidOperationException("Build with the approved development profile.");
        var local = new CodexReportEditAgent("studio-local-development", configured);
        var ordinary = new CodexReportEditAgent("ordinary-synthetic", StudioDevelopmentCodex.Read(null));
        var localProcess = new ProcessStartInfo(configured.Executable);
        var ordinaryProcess = new ProcessStartInfo(configured.Executable);
        local.SetMemberEnvironment(localProcess);
        ordinary.SetMemberEnvironment(ordinaryProcess);
        check(localProcess.Environment["CODEX_HOME"] == profile &&
            ordinaryProcess.Environment["CODEX_HOME"] != profile &&
            StudioDevelopmentCodex.Read("installed-fixture", localSession: true) is null,
            "the approved profile is scoped to the explicit local Debug session");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(115));
        var warmup = Stopwatch.StartNew();
        await local.WarmDevelopmentCliAsync(timeout.Token);
        var coldMs = warmup.ElapsedMilliseconds;
        var checkClock = Stopwatch.StartNew();
        var connection = await local.CheckConnectionAsync(timeout.Token);
        check(connection.Status == AiStatus.Connected, $"the local Debug CLI reports a connected subscription (warmup {coldMs} ms, status {checkClock.ElapsedMilliseconds} ms)");
    }

    private static async Task ReopenAsync(Action<bool, string> check, StudioDevelopmentFiles local, string runtime,
        CancellationToken limit)
    {
        var sessions = new ReportStudioSessions();
        var root = Path.GetFullPath(Path.Combine("artifacts", "studio-development-check", Guid.NewGuid().ToString("N")));
        var context = new StudioContext("synthetic", "project:studio-reopen", "다시 열기 합성 시험", local.Root, local.Node, root);
        var entry = typeof(DevelopmentStudioChecks).Assembly.Location;
        try
        {
            await sessions.RunAsync(async session => session.Host = await StudioHost.StartAsync(runtime,
                Path.Combine(root, "missing.dll"), context, () => true, limit));
            throw new InvalidOperationException("Missing Studio entry was accepted.");
        }
        catch (FileNotFoundException) { check(sessions.Current == null, "a failed Studio startup releases the launch slot"); }

        int[] exitCodes = [0, 22, 2, 0];
        for (var index = 0; index < exitCodes.Length; index++)
        {
            var expected = exitCodes[index];
            var fixture = context with { DataRoot = Path.Combine(root, $"reopen-{expected}") };
            Task? completion = null;
            await sessions.RunAsync(async session =>
            {
                completion = session.Closed;
                var authorized = 1;
                bool Authorized() => Volatile.Read(ref authorized) == 1;
                var child = await StudioHost.StartAsync(runtime, entry, fixture, Authorized, limit);
                session.Host = child;
                if (expected == 22) Volatile.Write(ref authorized, 0);
                var serviceLifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Token, limit);
                var service = Task.Delay(Timeout.Infinite, serviceLifetime.Token);
                try { await child.WaitForExitAsync(limit); }
                finally { await ReportStudioSessions.StopServicesAsync(serviceLifetime, service); }
                check(child.ExitCode == expected && service.IsCanceled, $"Studio launch {index + 1} closes ({expected}) and cancels its service");
            });
            check(sessions.Current == null && completion?.IsCompletedSuccessfully == true,
                $"Studio launch {index + 1} releases the parent slot for another open");
        }
    }

    internal static async Task<int> ReplayAsync(string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var studio = await StudioClient.ConnectAsync(args);
        if (studio.Context.ProjectName == StudioAiReplayChecks.Project)
            return await StudioAiReplayChecks.RequestAsync(studio, limit.Token);
        switch (Path.GetFileName(studio.Context.DataRoot))
        {
            case "reopen-0": return 0;
            case "reopen-2": return 2;
            case "reopen-22": return await studio.WatchHostAsync(limit.Token) == "hostRequested" ? 22 : 3;
        }
        for (var retry = 0; retry < 3; retry++)
        {
            var caps = await studio.CapabilitiesAsync(limit.Token);
            if (caps is not { Status: AiStatus.Connected, MaxImages: >= 2 } || !caps.Jobs.Contains(AiJob.HarnessReview)) continue;
            var sha = Convert.ToHexStringLower(SHA256.HashData(Png));
            var binding = new AiBinding(Guid.NewGuid(), "doc", "chapter", 1, 0, sha, sha, sha);
            var region = new AiRegion("source", 1, 10, 10, 20, 20, 0, sha);
            var attachment = new AiPng("source", "source", Png.Length, 1, 1, sha);
            var request = new AiRequest(2, AiJob.HarnessReview, binding, "Inspect synthetic issue",
                ["item-A"], [], [new("source", "synthetic-only") { Region = region },
                    new("draft", "synthetic-candidate") { Region = region with { Space = "draft" } }],
                [attachment, attachment with { EvidenceId = "draft", Purpose = "draft" }])
                { IssueId = "synthetic-issue", Rule = "fixture" };
            var result = await studio.RequestAsync(request, [Png, Png], null, limit.Token);
            return result.Binding == binding && result.Answer.Decisions.Single().Verdict == "uncertain" ? 0 : 2;
        }
        return 3;
    }
}
