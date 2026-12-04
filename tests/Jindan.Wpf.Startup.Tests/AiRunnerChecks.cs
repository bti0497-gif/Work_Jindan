using System.Diagnostics;
using System.IO;
using Jindan.Fluent.Desktop;
using ReportStudio.Contracts;

internal static class AiRunnerChecks
{
    internal const string RetiredFlagNotice = "Codex is ignoring 1 unrecognized configuration setting. Check for typos or deprecated settings.\n  session-flags: `multi_agent_v2` is ignored.";

    public static async Task Run(Action<bool,string> check)
    {
        Task Stage(string _) => Task.CompletedTask;
        var parser=new CodexEvents();
        var notice=System.Text.Json.JsonSerializer.Serialize(new { type="item.completed", item=new { type="error", message=RetiredFlagNotice } });
        await parser.Take("""{"type":"thread.started"}""",Stage);
        await parser.Take(notice,Stage);
        await parser.Take(notice,Stage);
        await parser.Take("""{"type":"turn.started"}""",Stage);
        await parser.Take("""{"type":"item.completed","item":{"type":"agent_message","text":"{\"decisions\":[],\"operations\":[],\"questions\":[]}"}}""",Stage);
        try{parser.Finish(0);check(false,"truncated turn");}catch(ReportAiException e){check(e.Code==AiError.InvalidMessage,"final item without completed turn rejected");}
        await parser.Take("""{"type":"turn.completed"}""",Stage);
        check(parser.Finish(0).Operations.Length==0,"schema-shaped response from complete CLI turn");
        var unexpected=notice.Replace("multi_agent_v2","shell_tool",StringComparison.Ordinal);
        try{await new CodexEvents().Take(unexpected,Stage);check(false,"unexpected startup notice");}
        catch(ReportAiException ex){check(ex.Stage==AiRequestStage.CliStartup,"unknown startup errors remain blocked and retain their stage");}
        var toolTurn=new CodexEvents();
        await toolTurn.Take("""{"type":"turn.started"}""",Stage);
        try{await toolTurn.Take("""{"type":"item.completed","item":{"type":"command_execution"}}""",Stage);check(false,"unexpected tool item");}
        catch(ReportAiException ex){check(ex.Stage==AiRequestStage.CliToolItem,"tool output is rejected after startup");}
        foreach(var (raw,expected) in new[]{("usage_limit_reached",AiError.Quota),("429",AiError.RateLimited),
            ("unauthorized",AiError.LoginRequired),("timeout",AiError.Timeout),("model is not supported",AiError.ModelUnavailable)}){
            try{await new CodexEvents().Take("{\"type\":\"error\",\"message\":\""+raw+"\"}",Stage);check(false,"error code");}
            catch(ReportAiException ex){check(ex.Code==expected,"normalized "+expected);}
        }
        var malformed=new CodexEvents();await malformed.Take("""{"type":"turn.started"}""",Stage);
        await malformed.Take("""{"type":"item.completed","item":{"type":"agent_message","text":"{\"decisions\":[],\"operations\":[],\"questions\":[],\"reportReady\":true}"}}""",Stage);
        await malformed.Take("""{"type":"turn.completed"}""",Stage);
        try{malformed.Finish(0);check(false,"forged approval state");}catch(ReportAiException ex){check(ex.Code==AiError.InvalidMessage,"extra final answer fields rejected");}
        try{await new CodexEvents().Take("{\"type\":",Stage);check(false,"truncated JSONL");}
        catch(System.Text.Json.JsonException){check(true,"truncated CLI JSON rejected");}
        check(!CodexRunner.IsSupported("codex-cli fixture-unknown"),"unknown version blocked");
        var prefix = Directory.CreateTempSubdirectory("cli-install-fixture-");
        try
        {
            var arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
            var npmNative = Path.Combine(prefix.FullName, "node_modules", "@openai", "codex", "node_modules", "@openai",
                arm ? "codex-win32-arm64" : "codex-win32-x64", "vendor",
                arm ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc", "codex", "codex.exe");
            File.WriteAllText(Path.Combine(prefix.FullName, "codex.cmd"), "");
            check(CodexReportEditAgent.FindNativeCli(prefix.FullName) == null, "CLI shim alone is unavailable");
            Directory.CreateDirectory(Path.GetDirectoryName(npmNative)!);
            File.WriteAllBytes(npmNative, []);
            check(CodexReportEditAgent.FindNativeCli(prefix.FullName) == npmNative, "runtime recheck discovers native CLI after npm installation");
        }
        finally { prefix.Delete(true); }
        var path=Path.Combine(Path.GetTempPath(),"ai-tree-"+Guid.NewGuid().ToString("N"));
        var shell=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var job=new ProcessStartInfo(shell){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        job.Environment["SYNTHETIC_PID_FILE"]=path;
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",
            "$child=Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -ArgumentList '-NoProfile -Command Start-Sleep 30' -PassThru; [IO.File]::WriteAllText($env:SYNTHETIC_PID_FILE,[string]$child.Id); Start-Sleep 30"})job.ArgumentList.Add(arg);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var running=CodexRunner.Execute(job,"",Stage,timeout.Token);
        try{
            while(!File.Exists(path))await Task.Delay(30,timeout.Token);
            using var child=Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(path,timeout.Token)));
            await timeout.CancelAsync();
            try{await running;check(false,"cancelled run");}catch(OperationCanceledException){ }
            using var grace=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await child.WaitForExitAsync(grace.Token);check(true,"CLI cancellation reaps owned grandchild");
        }finally{await timeout.CancelAsync();try{await running;}catch(OperationCanceledException){}File.Delete(path);}
    }
}
