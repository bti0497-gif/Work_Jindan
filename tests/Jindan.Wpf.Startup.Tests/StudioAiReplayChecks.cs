using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Jindan.Fluent.Desktop;
using ReportStudio.Contracts;
using ReportStudio.Launch;

internal static class StudioAiReplayChecks
{
    internal const string Project = "Local captured report replay";
    private sealed record Fixture(AiRequest Request, string[] ImageFiles);

    private static Fixture Load(string dir) =>
        JsonSerializer.Deserialize<Fixture>(File.ReadAllBytes(Path.Combine(dir, "fixture.json")), JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("The replay fixture is empty.");

    private static byte[][] Images(string dir, Fixture fixture) =>
        fixture.ImageFiles.Select(file =>
        {
            if (file != Path.GetFileName(file) || !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Use local PNG fixture files.");
            return File.ReadAllBytes(Path.Combine(dir, file));
        }).ToArray();

    internal static async Task RunAsync(string fixtureDirectory, Action<bool, string> check, bool liveDevelopment = false)
    {
        var local = StudioDevelopmentFiles.Read(null) ?? throw new InvalidOperationException("Use the matching Studio Debug checkout.");
        var dir = Path.GetFullPath(fixtureDirectory);
        var fixture = Load(dir);
        check(fixture.Request is { Kind: AiJob.HarnessReview, Attachments.Length: 2, Scope.Length: 1 } &&
            fixture.Request.Evidence.Length == 2 && fixture.Request.Evidence.All(e => e.Region != null),
            "captured harness request has two bound image regions");
        var context = new StudioContext("synthetic", "project:studio-ai-replay", Project, local.Root, local.Node, dir);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(liveDevelopment ? 150 : 35));
        var runner = new Replay(fixture, Images(dir, fixture));
        IStudioAiRunner executor = runner;
        if (liveDevelopment)
        {
            var cli = StudioDevelopmentCodex.Read(null, localSession: true);
            if (cli?.Profile == null)
                throw new InvalidOperationException("Build with the approved development profile.");
            var agent = new CodexReportEditAgent("studio-local-development", cli);
            await agent.WarmDevelopmentCliAsync(limit.Token);
            executor = new CodexRunner(agent);
        }
        using var child = await StudioHost.StartAsync(Environment.ProcessPath!, typeof(StudioAiReplayChecks).Assembly.Location,
            context, () => true, limit.Token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var service = StudioAiHost.ServeAsync(child.ProcessId, () => true, executor, lifetime.Token);
        try
        {
            await child.WaitForExitAsync(limit.Token);
            check(child.ExitCode == 0 && (runner.Completed || liveDevelopment),
                liveDevelopment ? "the approved two-PNG request returns a valid answer through the local Debug subscription"
                    : "two captured PNGs traverse the v2 pipe and the CLI transcript parser");
        }
        finally
        {
            await lifetime.CancelAsync();
            await service;
        }
    }

    internal static async Task<int> RequestAsync(StudioClient studio, CancellationToken ct)
    {
        var dir = studio.Context.DataRoot;
        var fixture = Load(dir);
        var reply = await studio.RequestAsync(fixture.Request, Images(dir, fixture), null, ct);
        return reply.Binding == fixture.Request.Binding && reply.Answer.Decisions.Single().TargetItemId == fixture.Request.IssueId ? 0 : 3;
    }

    private sealed class Replay(Fixture fixture, byte[][] expected) : IStudioAiRunner
    {
        internal bool Completed { get; private set; }
        public Task<AiStatus> StatusAsync(CancellationToken ct) => Task.FromResult(AiStatus.Connected);

        public async Task<AiAnswer> RunAsync(AiRequest request, IReadOnlyList<byte[]> images, Func<string, Task> progress, CancellationToken ct)
        {
            if (request.Binding != fixture.Request.Binding || request.IssueId != fixture.Request.IssueId ||
                request.Rule != fixture.Request.Rule || !request.Scope.SequenceEqual(fixture.Request.Scope) ||
                !request.Evidence.SequenceEqual(fixture.Request.Evidence) || images.Count != 2 ||
                !images.Zip(expected).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)))
                throw new InvalidDataException("The captured request changed on the v2 pipe.");

            object[] events =
            [
                new { type = "thread.started" },
                new { type = "item.completed", item = new { type = "error", message = AiRunnerChecks.RetiredFlagNotice } },
                new { type = "item.completed", item = new { type = "error", message = AiRunnerChecks.RetiredFlagNotice } },
                new { type = "turn.started" },
                new { type = "item.completed", item = new { type = "agent_message",
                    text = JsonSerializer.Serialize(new AiAnswer([new(request.IssueId!, "uncertain", ["source", "draft"],
                        "Local replay response", "medium")], [], []), CodexEvents.Format) } },
                new { type = "turn.completed" }
            ];
            string jsonl = string.Join("\n", events.Select(item => JsonSerializer.Serialize(item))) + "\n";
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(jsonl));
            var command = "$null=[Console]::In.ReadToEnd();[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);" +
                $"[Console]::Out.Write([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encoded}')))";
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) }) start.ArgumentList.Add(arg);
            var answer = await CodexRunner.Execute(start, "", progress, ct);
            Completed = true;
            return answer;
        }
    }
}
