namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Foreground gate for Shadow editor input. Only the interactive editor passes.
/// </summary>
public static class UnrealEditorProcess
{
    public const string ImageName = "UnrealEditor";

    public static bool IsEditor(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        var name = processName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        return name.Equals(ImageName, StringComparison.OrdinalIgnoreCase);
    }

    public static string WrongForeground(string? title, string? process)
    {
        var window = string.IsNullOrWhiteSpace(title) ? "(untitled)" : title.Trim();
        var image = string.IsNullOrWhiteSpace(process) ? "unknown" : process.Trim();
        return $"foreground is '{window}' ({image}), not Unreal Editor — focus the editor or call shadow_open_editor";
    }
}
