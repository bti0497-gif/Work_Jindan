using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReportStudio.Contracts;

namespace Jindan.Fluent.Desktop;

internal static class CodexErrors
{
    // Only the normalized code crosses the pipe. Never return raw CLI diagnostics.
    internal static AiError Classify(JsonElement error)
    {
        string text=error.ToString();
        bool Has(string value)=>text.Contains(value,StringComparison.OrdinalIgnoreCase);
        if(Has("usage_limit_reached") || Has("insufficient_quota") || Has("usage limit") || Has("quota exceeded"))return AiError.Quota;
        if(Has("rate_limit") || Has("rate limit") || Has("429"))return AiError.RateLimited;
        if(Has("unauthorized") || Has("401") || Has("authentication") || Has("login required"))return AiError.LoginRequired;
        if(Has("model_not_found") || Has("model") && (Has("not supported") || Has("not available") ||
            Has("cannot be used") || Has("does not exist") || Has("do not have access")))return AiError.ModelUnavailable;
        if(Has("timeout") || Has("timed out"))return AiError.Timeout;
        return AiError.ExecutionFailed;
    }

}

internal sealed class CodexEvents
{
    internal static readonly JsonSerializerOptions Format=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations=true, RespectRequiredConstructorParameters=true, AllowDuplicateProperties=false };
    bool started, completed;
    string? answer;
    static ReportAiException Invalid(AiRequestStage stage)=>new(AiError.InvalidMessage) { Stage=stage };

    private static bool IsRetiredFlagNotice(JsonElement item) =>
        item.TryGetProperty("message", out var message) && message.ValueKind==JsonValueKind.String &&
        message.GetString()!.ReplaceLineEndings("\n").Trim()==
            "Codex is ignoring 1 unrecognized configuration setting. Check for typos or deprecated settings.\n  session-flags: `multi_agent_v2` is ignored.";

    internal async Task Take(string line,Func<string,Task> progress)
    {
        using var entry=JsonDocument.Parse(line,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=24});
        var root=entry.RootElement;
        var type=root.GetProperty("type").GetString();
        if(completed)throw Invalid(AiRequestStage.CliEventOrder);
        switch(type){
            case "thread.started" when !started: return;
            case "turn.started" when !started: started=true;await progress("proposing");return;
            case "item.started": case "item.completed":
                var item=root.GetProperty("item");
                var kind=item.GetProperty("type").GetString();
                if(!started){
                    // 0.173.0 emits this obsolete flag notice as an error item before turn.started.
                    // Ignore only the exact retired flag. A completed model turn is still required.
                    if(type=="item.completed" && kind=="error"){
                        if(IsRetiredFlagNotice(item))return;
                        throw new ReportAiException(CodexErrors.Classify(item)) { Stage=AiRequestStage.CliStartup };
                    }
                    throw Invalid(AiRequestStage.CliEventOrder);
                }
                switch(kind){
                    case "reasoning":return;
                    case "agent_message":
                        if(type=="item.completed")answer=item.GetProperty("text").GetString();
                        return;
                    case "error":throw new ReportAiException(CodexErrors.Classify(item)) { Stage=AiRequestStage.CliModelError };
                    default:throw Invalid(AiRequestStage.CliToolItem);
                }
            case "turn.completed" when started && answer!=null: completed=true;return;
            case "turn.failed": case "error":
                throw new ReportAiException(CodexErrors.Classify(root)) { Stage=started?AiRequestStage.CliModelError:AiRequestStage.CliStartup };
            default:throw Invalid(AiRequestStage.CliEventOrder);
        }
    }
    internal AiAnswer Finish(int exitCode)
    {
        if(exitCode!=0)throw new ReportAiException(AiError.ExecutionFailed) { Stage=AiRequestStage.CliExit };
        if(!completed || answer==null)throw Invalid(AiRequestStage.CliEventOrder);
        try{return JsonSerializer.Deserialize<AiAnswer>(answer,Format)??throw Invalid(AiRequestStage.CliAnswer);}
        catch(JsonException){throw Invalid(AiRequestStage.CliAnswer);}
    }
}
