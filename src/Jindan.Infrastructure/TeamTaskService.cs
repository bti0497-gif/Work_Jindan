using System.Globalization;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;

namespace Jindan.Infrastructure.Cloud;

public sealed partial class CloudReadService71
{
    const string TaskCollection = "jindan_tasks";

    public async Task<IReadOnlyList<TeamTask>> ReadTasksAsync(CancellationToken ct)
    {
        DiagnosticLog.Write("tasks","task.list","start");
        try
        {
            var rows=await LoadTasks(ct);
            DiagnosticLog.Write("tasks","task.list","success",ctx:new(){["items"]=rows.Count});
            return rows;
        }
        catch (OperationCanceledException) { DiagnosticLog.Write("tasks","task.list","cancelled","CANCELLED"); throw; }
        catch (Exception e)
        {
            DiagnosticLog.Write("tasks","task.list","failure",e is Jindan.Contracts.Cloud.CloudConnectionException ? e.Message : "CLOUD_REQUEST_FAILED");
            throw;
        }
    }

    Task<IReadOnlyList<TeamTask>> LoadTasks(CancellationToken ct) =>
        Run<IReadOnlyList<TeamTask>>("task.list", async token =>
        {
            await CheckMember(token);
            var result = new Dictionary<string, TeamTask>();
            // The rules require a visibility predicate on every query, including the first page.
            async Task ReadVisible(string field, object value)
            {
                string cursor = "";
                const int limit = 50;
                while (true)
                {
                    var query = new Dictionary<string, object> {
                        ["from"] = new[] { new { collectionId = TaskCollection } },
                        ["where"] = new { fieldFilter = new { field = new { fieldPath = field }, op = "EQUAL", value } },
                        ["limit"] = limit, ["orderBy"] = new[] { new { field = new { fieldPath = "__name__" }, direction = "ASCENDING" } }
                    };
                    if (cursor.Length > 0) query["startAt"] = new { values = new[] { new { referenceValue = cursor } }, before = false };
                    var rows = await JsonAsync(Firestore(boardProject) + ":runQuery", boardToken, new { structuredQuery = query }, token);
                    int count = 0;
                    string previous = cursor;
                    foreach (var hit in rows.EnumerateArray())
                    {
                        if (!hit.TryGetProperty("document", out var doc)) continue;
                        cursor = Text(doc, "name"); count++;
                        var fields = doc.GetProperty("fields");
                        bool own = Field(fields, "authorId") == Member75.PersonId;
                        bool shared = Boolean77(fields, "isPublic");
                        if (Boolean77(fields, "deleted") || (!own && !shared)) continue;
                        var id = cursor.Split('/')[^1];
                        Require(DateOnly.TryParseExact(Field(fields, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var date), "WORK_DATE_INVALID");
                        result[id] = new(id, date, Field(fields, "content"), shared, Field(fields, "author"), own, Text(doc, "updateTime"));
                    }
                    if (count < limit) break;
                    Require(cursor != previous && cursor.Length > 0, "CLOUD_PAGE_INVALID");
                }
            }
            await ReadVisible("authorId", String77(Member75.PersonId));
            await ReadVisible("isPublic", new { booleanValue = true });
            return result.Values.OrderBy(t => t.Date).ThenBy(t => t.Id).ToArray();
        }, ct);

    public Task SaveTaskAsync(TaskEdit edit, CancellationToken ct)
    {
        string operation = edit.Delete ? "task.delete" : edit.Version.Length == 0 ? "task.create" : "task.edit";
        return Run(operation, async token =>
        {
            void Log(string phase, string? code = null) => DiagnosticLog.Write("tasks", operation, phase, code, ctx: new() { ["items"] = 1 });
            Log("start");
            try
            {
                await CheckMember(token);
                RequireProjectId77(edit.Id);
                Require(edit.Delete ? edit.Version.Length > 0 : !string.IsNullOrWhiteSpace(edit.Content) && edit.Content.EnumerateRunes().Count() <= 20000, "WORK_INPUT_INVALID");
                var doc = await OptionalDocument77(TaskCollection, edit.Id, token);
                string date = edit.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                bool creating = edit.Version.Length == 0;
                if (doc is {} current)
                {
                    var existing = current.GetProperty("fields");
                    Require(Field(existing, "authorId") == Member75.PersonId, "WORK_FORBIDDEN");
                    if (creating && !Boolean77(existing, "deleted") && Field(existing,"ownerUid")==Member75.Uid &&
                        Field(existing,"date")==date && Field(existing,"content")==edit.Content && Boolean77(existing,"isPublic")==edit.IsPublic)
                    { Log("success"); return true; }
                    Require(!creating && !Boolean77(existing, "deleted") && Text(current, "updateTime") == edit.Version, "WORK_CONFLICT");
                }
                else Require(creating, "WORK_CONFLICT");
                var now = DateTimeOffset.UtcNow.ToString("O");
                var fields = new Dictionary<string,object> { ["updatedAt"] = String77(now) };
                if (edit.Delete) fields["deleted"] = new { booleanValue = true };
                else
                {
                    fields["date"] = String77(date); fields["content"] = String77(edit.Content);
                    fields["isPublic"] = new { booleanValue = edit.IsPublic };
                }
                if (creating)
                {
                    fields["id"] = String77(edit.Id); fields["author"] = String77(Member75.Name);
                    fields["ownerUid"] = String77(Member75.Uid); fields["authorId"] = String77(Member75.PersonId);
                    fields["createdAt"] = String77(now); fields["deleted"] = new { booleanValue = false };
                }
                var write = new Dictionary<string,object> {
                    ["update"] = new { name = $"projects/{boardProject}/databases/(default)/documents/{TaskCollection}/{edit.Id}", fields },
                    ["currentDocument"] = creating ? (object)new { exists = false } : new { updateTime = edit.Version }
                };
                if (!creating) write["updateMask"] = new { fieldPaths = fields.Keys.ToArray() };
                await CommitWork([write], token);
                Log("success"); return true;
            }
            catch (OperationCanceledException) { Log("cancelled", "CANCELLED"); throw; }
            catch (Exception e) { Log("failure", e is Jindan.Contracts.Cloud.CloudConnectionException ? e.Message : "CLOUD_REQUEST_FAILED"); throw; }
        }, ct);
    }
}
