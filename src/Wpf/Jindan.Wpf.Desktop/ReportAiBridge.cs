using DiagnosticLog = Jindan.Contracts.DiagnosticLog;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

internal static class ReportAiBridge
{
    private sealed record Request(string Operation, string? Text, string? Instruction, string? Previous);
    private sealed record Reply(bool Connected, string Message, string? Replacement = null);
    private const string Offline = "메인폼의 설정에서 AI 구독을 연결하세요. 기본 분석·재현·수동 편집은 계속 사용할 수 있습니다.";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    // The client sends one request and closes the pipe when the user cancels.
    private static async Task WatchCallerAsync(NamedPipeServerStream pipe, CancellationTokenSource turn, CancellationToken ct)
    {
        try { await pipe.ReadExactlyAsync(new byte[1], ct); }
        catch (OperationCanceledException caughtFailure) when (ct.IsCancellationRequested) { DiagnosticLog.Caught("host", caughtFailure); return; }
        catch (IOException caughtFailure) { DiagnosticLog.Caught("host", caughtFailure); }
        await turn.CancelAsync();
    }

    internal static async Task ServeAsync(int child, Func<bool> authorized, IReportSubscription? agent, CancellationToken ct)
    {
        string name = $"jindan-report-ai-v1-{Environment.ProcessId}-{child}";
        try
        {
            while (!ct.IsCancellationRequested && authorized())
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) || pid != child || !authorized()) continue;
                using var turn = CancellationTokenSource.CreateLinkedTokenSource(ct);
                turn.CancelAfter(TimeSpan.FromMinutes(3));
                try
                {
                    var length = await StudioProtocol.ReadAsync<int>(pipe, turn.Token);
                    if (length is <= 0 or > 131072) continue;
                    var bytes = new byte[length];
                    await pipe.ReadExactlyAsync(bytes, turn.Token);
                    var request = JsonSerializer.Deserialize<Request>(bytes);
                    if (!authorized()) continue;
                    Reply reply = new(false, Offline);
                    if (agent != null && request?.Operation == "status")
                    {
                        var state = await agent.CheckConnectionAsync(turn.Token);
                        reply = new(state.Connected, state.Connected ? state.Message : Offline);
                    }
                    else if (agent != null && request is { Operation: "propose", Text: { Length: > 0 and <= 6000 },
                        Instruction: { Length: > 0 and <= 2000 } } && request.Previous?.Length is not > 4000)
                    {
                        using var watch = CancellationTokenSource.CreateLinkedTokenSource(turn.Token);
                        var caller = WatchCallerAsync(pipe, turn, watch.Token);
                        try
                        {
                            var result = await agent.ProposeAsync(request.Text, request.Instruction, request.Previous, turn.Token);
                            reply = new(true, result.Message, result.Replacement);
                        }
                        catch (Exception caughtFailure) when (!turn.IsCancellationRequested)
                        {
                            DiagnosticLog.Caught("host", caughtFailure);
                            reply = new(false, "메인폼에서 AI 응답을 받지 못했습니다. 계정 상태를 확인하세요.");
                        }
                        finally { await watch.CancelAsync(); await caller; }
                    }
                    if (!authorized()) continue;
                    await SendAsync(pipe, reply, turn.Token);
                }
                catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or InvalidDataException) { DiagnosticLog.Caught("host", ex); }
            }
        }
        catch (OperationCanceledException caughtFailure) when (ct.IsCancellationRequested) { DiagnosticLog.Caught("host", caughtFailure); }
    }

    private static async Task SendAsync(NamedPipeServerStream pipe, Reply reply, CancellationToken ct)
    {
        var output = JsonSerializer.SerializeToUtf8Bytes(reply);
        await StudioProtocol.WriteAsync(pipe, output.Length, ct);
        await pipe.WriteAsync(output, ct);
    }
}
