using System.Text.Json;
using Jindan.Contracts;
namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    public Task<int> PersonalTaskCountAsync(DateOnly day, CancellationToken ct) => Run("project.list",async token =>
    {
        await CheckMember(token);
        var actor = Member75;
        var date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        object EqualsField(string name,string value) => new { fieldFilter = new { field = new { fieldPath=name }, op="EQUAL", value=new { stringValue=value } } };
        var query = new { structuredQuery = new { from=new[] {new {collectionId="jindan_tasks"}},
            select=new {fields=new[] {new {fieldPath="deleted"}}},
            where=new {compositeFilter=new {op="AND", filters=new[] {EqualsField("authorId",actor.PersonId),EqualsField("date",date)} }} } };
        var response=await JsonAsync(Firestore(boardProject)+":runQuery", boardToken, query, token);
        return response.EnumerateArray().Count(r=> r.TryGetProperty("document",out var doc) &&
            (!doc.TryGetProperty("fields",out var fields) || !Boolean77(fields,"deleted")));
    },ct);

    public Task<IReadOnlyList<WorkRecord>> ReadProcessesAsync(string projectId, CancellationToken ct) =>
        Run<IReadOnlyList<WorkRecord>>("project.list", async token =>
        {
            await CheckMember(token);
            RequireProjectId77(projectId);
            var project = await OptionalDocument77("jindan_projects", projectId, token);
            Require(project.HasValue && !Boolean77(project.Value.GetProperty("fields"), "deleted"), "PROJECT_NOT_AVAILABLE");
            var query = new { structuredQuery = new {
                from = new[] { new { collectionId = "jindan_processes" } },
                where = new { fieldFilter = new { field = new { fieldPath = "projectId" }, op = "EQUAL", value = new { stringValue = projectId } } }
            } };
            var response = await JsonAsync(Firestore(boardProject) + ":runQuery", boardToken, query, token);
            var rows = new List<WorkRecord>();
            foreach (var hit in response.EnumerateArray())
            {
                if (!hit.TryGetProperty("document", out var doc)) continue;
                var fields = doc.GetProperty("fields");
                if (Boolean77(fields, "deleted") || Field(fields, "projectId") != projectId) continue;
                rows.Add(new(Text(doc,"name").Split('/')[^1], "processes", projectId, "", 1, false, new() {
                    ["title"] = Field(fields,"title"), ["startDate"] = Field(fields,"startDate"),
                    ["endDate"] = Field(fields,"endDate"), ["isCompleted"] = Boolean77(fields,"isCompleted") ? "true" : "false" }));
            }
            return rows.OrderBy(r => r.Fields["startDate"]).ThenBy(r => r.Fields["title"]).ToArray();
        }, ct);
}
