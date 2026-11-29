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
    static ReportAiException Invalid()=>new(AiError.InvalidMessage);
    internal async Task Take(string line,Func<string,Task> progress)
    {
        using var entry=JsonDocument.Parse(line,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=24});
        var root=entry.RootElement;
        var type=root.GetProperty("type").GetString();
        if(completed)throw Invalid();
        switch(type){
            case "thread.started" when !started: return;
            case "turn.started" when !started: started=true;await progress("proposing");return;
            case "item.started": case "item.completed":
                if(!started)throw Invalid();
                var item=root.GetProperty("item");
                switch(item.GetProperty("type").GetString()){
                    case "reasoning":return;
                    case "agent_message":
                        if(type=="item.completed")answer=item.GetProperty("text").GetString();
                        return;
                    default:throw Invalid();
                }
            case "turn.completed" when started && answer!=null: completed=true;return;
            case "turn.failed": case "error":
                throw new ReportAiException(CodexErrors.Classify(root));
            default:throw Invalid();
        }
    }
    internal AiAnswer Finish(int exitCode)
    {
        if(exitCode!=0)throw new ReportAiException(AiError.ExecutionFailed);
        if(!completed || answer==null)throw Invalid();
        try{return JsonSerializer.Deserialize<AiAnswer>(answer,Format)??throw Invalid();}
        catch(JsonException){throw Invalid();}
    }
}
