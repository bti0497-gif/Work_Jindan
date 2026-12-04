using Jindan.Contracts;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

// The main dispatcher owns the slot. Revocation is also read by the pipe services.
internal sealed class ReportStudioSessions
{
    internal Session? Current { get; private set; }

    internal async Task RunAsync(Func<Session, Task> run)
    {
        if (Current != null) throw new InvalidOperationException("Report Studio already has a session.");
        using var session = new Session();
        Current = session;
        try { await run(session); }
        finally
        {
            try { session.Host?.Dispose(); }
            finally
            {
                Current = null;
                session.Complete();
            }
        }
    }

    internal sealed class Session : IDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; }
        internal Task Closed => closed.Task;
        internal StudioHost? Host { get; set; }

        internal Session() => Token = stop.Token;
        internal void Cancel()
        {
            try { stop.Cancel(); }
            catch (AggregateException error) { DiagnosticLog.Caught("report-studio", error); }
        }
        internal void Complete() => closed.TrySetResult();
        public void Dispose() => stop.Dispose();
    }

    internal static async Task StopServicesAsync(CancellationTokenSource lifetime, params Task[] services)
    {
        // Bound the wait for services after the Studio process has exited. A pending
        // picker, runner, or cancellation callback must not hold the launch slot.
        var drain = DrainAsync();
        try { await drain.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException error) { DiagnosticLog.Caught("report-studio", error); }

        async Task DrainAsync()
        {
            try { await lifetime.CancelAsync(); }
            catch (Exception error) { DiagnosticLog.Caught("report-studio", error); }
            try { await Task.WhenAll(services); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) { DiagnosticLog.Caught("report-studio", error); }
            finally { lifetime.Dispose(); }
        }
    }
}
