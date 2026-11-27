using Jindan.Contracts.Cloud;
namespace Jindan.Contracts.Drive;

public interface IProjectDriveWrites
{
    Task CreateFolderAsync(string? parent, string name, CancellationToken ct);
    Task RenameAsync(string item, string name, CancellationToken ct);
    Task CopyAsync(string item,string? destination,CancellationToken ct) => throw new NotSupportedException();
    Task MoveAsync(string item, string? destination, CancellationToken ct);
    Task TrashAsync(string item, CancellationToken ct);
    Task UploadAsync(string? parent, string name, Stream source, IProgress<long>? progress, CancellationToken ct);
}

public static class ProjectFileNames
{
    public static string Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 240 ||
            name.EndsWith('.') || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new CloudConnectionException("DRIVE_INVALID_NAME");
        return name;
    }

    public static string Available(string name, IEnumerable<string> siblings)
    {
        var used = siblings.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suffix = Path.GetExtension(name);
        var stem = name[..(name.Length - suffix.Length)];
        for (int n = 1; used.Contains(name); n++) name = $"{stem} ({n}){suffix}";
        return name;
    }

    public static (string Mime, string Extension)? Export(string mime) => mime switch
    {
        "application/vnd.google-apps.document" => ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx"),
        "application/vnd.google-apps.spreadsheet" => ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx"),
        "application/vnd.google-apps.presentation" => ("application/vnd.openxmlformats-officedocument.presentationml.presentation", ".pptx"),
        "application/vnd.google-apps.drawing" => ("application/pdf", ".pdf"),
        _ => null
    };
}
