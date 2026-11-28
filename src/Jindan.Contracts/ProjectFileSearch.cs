namespace Jindan.Contracts.Drive;

public sealed record ProjectSearchFilter(string Name,string Kind="",DateTime? From=null,DateTime? Through=null,string Editor="")
{
    public static bool Contains(string? value,string query){
        static string Compact(string s)=>string.Concat(s.Where(c=>!char.IsWhiteSpace(c)));
        return Compact(value??"").Contains(Compact(query),StringComparison.OrdinalIgnoreCase);
    }
    public bool Matches(DriveEntry file){
        string ext=Path.GetExtension(file.Name).ToLowerInvariant();
        var kind=file.IsFolder?"폴더":ext switch{
            ".pdf"=>"PDF",".hwp" or ".hwpx"=>"한글",".xlsx" or ".xls" or ".xlsm"=>"엑셀",
            ".dwg" or ".dxf" or ".dwt"=>"CAD",_ when file.MimeType.StartsWith("image/")=>"이미지",_=>"기타"};
        var modified=file.ModifiedTime?.LocalDateTime.Date;
        return Contains(file.Name,Name) && Contains(file.ModifiedBy,Editor) && (Kind is "" or "전체" || Kind==kind) &&
            (From==null||modified>=From.Value.Date) && (Through==null||modified<=Through.Value.Date);
    }
}
public sealed record ProjectSearchHit(DriveEntry File,string Location,IReadOnlyList<string> ParentIds);
public static class ProjectFileSearch
{
    public static async Task<IReadOnlyList<ProjectSearchHit>> Find(IProjectWorkspace workspace,ProjectSearchFilter query,CancellationToken ct){
        var pending=new Queue<(string? Id,string Location,string[] Parents)>();
        pending.Enqueue((null,workspace.Project.Fields.GetValueOrDefault("title","프로젝트"),[]));
        var seen=new HashSet<string>();var hits=new List<ProjectSearchHit>();
        while(pending.TryDequeue(out var folder)){
            ct.ThrowIfCancellationRequested();
            var entries=await workspace.SearchFolderAsync(folder.Id,query.Name,ct);
            foreach(var entry in entries){
                ct.ThrowIfCancellationRequested();
                if(!seen.Add(entry.Id))continue;
                if(query.Matches(entry))hits.Add(new(entry,folder.Location,folder.Parents));
                if(entry.IsFolder)pending.Enqueue((entry.Id,folder.Location+" / "+entry.Name,[..folder.Parents,entry.Id]));
            }
        }
        return hits;
    }
}
