using SoulCore.Inference.Tooling;

namespace SoulCore.Inference.Presence;

/// <summary>
/// PROP-17.3 / PROP-20.6: light tools only for R&amp;R. Host rejects (email/MT4/
/// guest_shell/settings/downloads/<c>desktop_open_app</c>/<c>browser_navigate</c>)
/// stay refused. Do not widen SMS allow tools into leisure.
/// </summary>
public static class LeisureTools
{
    private static readonly HashSet<string> Allow = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop_screenshot",
        "desktop_snapshot",
        "browser_snapshot",
        "browser_health",
        "guest_screenshot",
        "guest_read_file",
        "guest_list_dir",
        "task_list",
        "task_get",
        "task_create",
        "sop_list",
        "sop_get",
        "research_subject_list",
        "research_subject_open",
        "research_paper_list",
        "research_paper_get",
        "research_paper_write",
        "memory_recall",
        "memory_search",
        "journal_write",
        "list_tools",
        "system_info"
    };

    private static readonly HashSet<string> Deny = new(StringComparer.OrdinalIgnoreCase)
    {
        "guest_shell",
        "vscode_open",
        "email_send",
        "email_delete",
        "email_purge",
        "email_draft",
        "mt4_order",
        "mt4_close",
        "mt4_modify",
        "desktop_open_app",
        "browser_navigate",
        "workflow_execute",
        "task_update_status",
        "task_release",
        "task_suspend",
        "task_delete"
    };

    /// <summary>
    /// Hobby/R&amp;R-only tools. Still registered globally for leisure filtering,
    /// but must not be advertised on Kayleigh chat or assigned-work turns.
    /// </summary>
    private static readonly HashSet<string> LeisureOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "research_subject_list",
        "research_subject_open",
        "research_paper_list",
        "research_paper_get",
        "research_paper_write"
    };

    public static bool IsLeisureOnly(string? name) =>
        !string.IsNullOrWhiteSpace(name) && LeisureOnly.Contains(name);

    public static bool IsAllowed(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (Deny.Contains(name))
            return false;
        if (Allow.Contains(name))
            return true;
        if (name.StartsWith("guest_read", StringComparison.OrdinalIgnoreCase))
            return true;
        return name.Contains("screenshot", StringComparison.OrdinalIgnoreCase)
               && !name.Contains("send", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<ToolDefinition> FilterDefinitions(IReadOnlyList<ToolDefinition> all)
    {
        if (all is null || all.Count == 0)
            return Array.Empty<ToolDefinition>();
        return all.Where(d => IsAllowed(d.Name)).ToList();
    }

    /// <summary>Drop R&amp;R-only tools from assigned-work tool lists.</summary>
    public static IReadOnlyList<ToolDefinition> ForWorkSurface(IReadOnlyList<ToolDefinition> all)
    {
        if (all is null || all.Count == 0)
            return Array.Empty<ToolDefinition>();
        return all.Where(d => !IsLeisureOnly(d.Name)).ToList();
    }

    /// <summary>
    /// Desk chat keeps the work tools and the research-report tools, so a
    /// research ask can be filed instead of narrated as one long bubble.
    /// </summary>
    public static IReadOnlyList<ToolDefinition> ForChatSurface(IReadOnlyList<ToolDefinition> all)
    {
        if (all is null || all.Count == 0)
            return Array.Empty<ToolDefinition>();
        return all.Where(d => !IsLeisureOnly(d.Name) || IsResearchReport(d.Name)).ToList();
    }

    private static bool IsResearchReport(string? name) =>
        name is "research_subject_list"
            or "research_subject_open"
            or "research_paper_list"
            or "research_paper_get"
            or "research_paper_write";

    public static IToolRegistry FilterRegistry(IToolRegistry inner) =>
        new FilteringRegistry(inner);

    private sealed class FilteringRegistry : IToolRegistry
    {
        private readonly IToolRegistry _inner;

        public FilteringRegistry(IToolRegistry inner) => _inner = inner;

        public IReadOnlyList<ToolDefinition> GetDefinitions() =>
            FilterDefinitions(_inner.GetDefinitions());

        public Task<ToolResult> ExecuteAsync(string name, System.Text.Json.JsonElement args, CancellationToken ct = default)
        {
            if (!IsAllowed(name))
            {
                return Task.FromResult(new ToolResult(
                    Success: false,
                    Content: "error: tool refused during R&R (PROP-17.3 light tools only).",
                    Data: null));
            }

            return _inner.ExecuteAsync(name, args, ct);
        }
    }
}
