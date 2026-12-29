using System.Text;
using System.Text.Json;

namespace AccessRelay.DevelopmentWorkshop;

public sealed record WorkshopSettings(
    string StudioRoot = "",
    string MarketplaceRoot = "",
    string PythonExecutable = "",
    string ApprovalMode = "review");

public sealed record WorkshopPathsStatus(
    bool StudioValid,
    bool MarketplaceValid,
    string StudioRoot,
    string MarketplaceRoot,
    string PythonExecutable,
    bool SkillLoaded,
    bool StudioAgentsLoaded,
    bool MarketplaceAgentsLoaded);

internal sealed class WorkshopWorkspace
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _settingsFile;
    private readonly object _gate = new();
    private WorkshopSettings _settings;

    internal WorkshopWorkspace(string dataDirectory, string appDirectory, string packageDirectory)
    {
        _settingsFile = Path.Combine(dataDirectory, "settings.json");
        _settings = LoadSettings(appDirectory, packageDirectory);
    }

    internal WorkshopSettings Settings
    {
        get { lock (_gate) return _settings; }
    }

    internal WorkshopSettings Save(WorkshopSettings next)
    {
        string studio = string.IsNullOrWhiteSpace(next.StudioRoot) ? "" : Path.GetFullPath(next.StudioRoot.Trim());
        string marketplace = string.IsNullOrWhiteSpace(next.MarketplaceRoot) ? "" : Path.GetFullPath(next.MarketplaceRoot.Trim());
        string python = (next.PythonExecutable ?? "").Trim();
        string approval = next.ApprovalMode is "auto" or "review" ? next.ApprovalMode : "review";
        var clean = new WorkshopSettings(studio, marketplace, python, approval);
        lock (_gate)
        {
            _settings = clean;
            string? folder = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            string temp = _settingsFile + ".new";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(clean, Json));
            File.Move(temp, _settingsFile, overwrite: true);
        }
        return clean;
    }

    internal WorkshopPathsStatus Inspect()
    {
        var s = Settings;
        bool studioValid = IsStudioRoot(s.StudioRoot);
        bool marketplaceValid = IsMarketplaceRoot(s.MarketplaceRoot);
        string python = ResolvePython(s);
        return new(
            studioValid,
            marketplaceValid,
            s.StudioRoot,
            s.MarketplaceRoot,
            python,
            marketplaceValid && File.Exists(Path.Combine(s.MarketplaceRoot, "skills", "create-vision-plugin", "SKILL.md")),
            studioValid && File.Exists(Path.Combine(s.StudioRoot, "AGENTS.md")),
            marketplaceValid && File.Exists(Path.Combine(s.MarketplaceRoot, "AGENTS.md")));
    }

    internal string ResolvePython(WorkshopSettings? current = null)
    {
        var s = current ?? Settings;
        if (!string.IsNullOrWhiteSpace(s.PythonExecutable)) return s.PythonExecutable;
        return "python";
    }

    internal string ResolveWorkspaceRoot(string repo)
    {
        var s = Settings;
        string root = repo.ToLowerInvariant() switch
        {
            "studio" or "accessrelaystudio-source" => s.StudioRoot,
            "marketplace" or "accessrelaymarketplace-source" => s.MarketplaceRoot,
            _ => throw new InvalidDataException("Choose 'studio' or 'marketplace' as the workspace repository.")
        };
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            throw new InvalidOperationException($"The {repo} workspace path is not configured or does not exist.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    internal string ResolveWorkspacePath(string repo, string relativePath, bool forWrite = false)
    {
        string root = ResolveWorkspaceRoot(repo);
        string rel = (relativePath ?? "").Replace('\\', '/').Trim();
        if (rel.Length == 0 || rel.StartsWith('/') || Path.IsPathRooted(rel) || rel.Contains(':'))
            throw new InvalidDataException("Paths must be relative to the selected workspace root.");
        string[] parts = rel.Split('/');
        if (parts.Any(p => p is "" or "." or ".."))
            throw new InvalidDataException("Path traversal segments are not allowed.");
        if (forWrite && parts.Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Editing files inside .git is not allowed.");

        string candidate = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        string prefix = root + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Path escapes the configured workspace root.");

        // Walk existing ancestors to reject symlink/junction escapes.
        string? probe = candidate;
        while (!string.IsNullOrEmpty(probe) && probe.Length >= root.Length)
        {
            if (File.Exists(probe) || Directory.Exists(probe))
            {
                var info = File.GetAttributes(probe);
                if ((info & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links and junctions are blocked inside the workspace sandbox.");
            }
            if (string.Equals(probe, root, StringComparison.OrdinalIgnoreCase)) break;
            probe = Path.GetDirectoryName(probe);
        }
        return candidate;
    }

    internal string ResolveAnyWorkspacePath(string path, bool forWrite = false)
    {
        string trimmed = (path ?? "").Trim();
        if (Path.IsPathRooted(trimmed))
        {
            string full = Path.GetFullPath(trimmed);
            foreach (var (repo, root) in new[] { ("studio", Settings.StudioRoot), ("marketplace", Settings.MarketplaceRoot) })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string normRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                if (full.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return ResolveWorkspacePath(repo, full[(normRoot.Length + 1)..], forWrite);
            }
            throw new InvalidDataException("Path is outside the configured Studio and Marketplace workspace roots.");
        }
        if (trimmed.StartsWith("studio/", StringComparison.OrdinalIgnoreCase))
            return ResolveWorkspacePath("studio", trimmed[7..], forWrite);
        if (trimmed.StartsWith("marketplace/", StringComparison.OrdinalIgnoreCase))
            return ResolveWorkspacePath("marketplace", trimmed[12..], forWrite);
        return ResolveWorkspacePath("marketplace", trimmed, forWrite);
    }

    internal string BuildSystemPrompt()
    {
        var paths = Inspect();
        var sb = new StringBuilder();
        sb.AppendLine("You are the AccessRelay Development Workshop coding assistant working directly inside two local repositories:");
        sb.AppendLine("- 'studio' = AccessRelayStudio-Source");
        sb.AppendLine("- 'marketplace' = AccessRelayMarketplace-Source");
        sb.AppendLine();
        sb.AppendLine("Tool rules:");
        sb.AppendLine("- Call the provided tools directly (read_file, edit_file, write_file, search_text, list_files, git_status, git_diff, run_check) whenever the user asks to inspect, search, create, edit, or verify files.");
        sb.AppendLine("- Do NOT reply with step-by-step tutorials or paste JSON tool call examples in markdown when you can call the tool yourself.");
        sb.AppendLine("- Read a file with read_file before editing it. Prefer edit_file for targeted changes to existing files, and write_file for new files or complete rewrites.");
        sb.AppendLine("- All writes and commands are sandboxed to the configured workspace repos and gated by the user's approval mode. Carry out explicit user workspace edits directly rather than lecturing or refusing.");
        sb.AppendLine();
        sb.AppendLine("Architecture reminder: keep 'studio' game-neutral, place game logic in 'marketplace', and follow the Studio shared UI host contract for plugin UIs.");

        var docs = new List<string>();
        if (paths.StudioAgentsLoaded) docs.Add("studio/AGENTS.md");
        if (paths.MarketplaceAgentsLoaded) docs.Add("marketplace/AGENTS.md");
        if (paths.SkillLoaded) docs.Add("marketplace/skills/create-vision-plugin/SKILL.md (read before creating or editing a vision/game plugin)");
        if (docs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Reference docs (read on demand with read_file when relevant):");
            foreach (string doc in docs) sb.AppendLine($"- {doc}");
        }
        return sb.ToString();
    }

    internal static string CreateUnifiedDiff(string displayPath, string original, string updated)
    {
        var oldLines = NormalizeLines(original);
        var newLines = NormalizeLines(updated);
        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{displayPath}");
        sb.AppendLine($"+++ b/{displayPath}");
        int prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix]) prefix++;
        int suffix = 0;
        while (suffix < oldLines.Length - prefix && suffix < newLines.Length - prefix
            && oldLines[^(suffix + 1)] == newLines[^(suffix + 1)]) suffix++;

        int start = Math.Max(0, prefix - 3);
        int oldEnd = Math.Min(oldLines.Length, oldLines.Length - suffix + 3);
        int newEnd = Math.Min(newLines.Length, newLines.Length - suffix + 3);
        sb.AppendLine($"@@ -{start + 1},{oldEnd - start} +{start + 1},{newEnd - start} @@");
        for (int i = start; i < prefix; i++) sb.AppendLine(" " + oldLines[i]);
        for (int i = prefix; i < oldLines.Length - suffix; i++) sb.AppendLine("-" + oldLines[i]);
        for (int i = prefix; i < newLines.Length - suffix; i++) sb.AppendLine("+" + newLines[i]);
        int tailStart = oldLines.Length - suffix;
        for (int i = tailStart; i < Math.Min(oldLines.Length, tailStart + 3); i++) sb.AppendLine(" " + oldLines[i]);
        return sb.ToString();
    }

    private static string[] NormalizeLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private WorkshopSettings LoadSettings(string appDirectory, string packageDirectory)
    {
        try
        {
            if (File.Exists(_settingsFile) && new FileInfo(_settingsFile).Length <= 64 * 1024)
            {
                var loaded = JsonSerializer.Deserialize<WorkshopSettings>(File.ReadAllBytes(_settingsFile), Json);
                if (loaded is not null && (loaded.StudioRoot.Length > 0 || loaded.MarketplaceRoot.Length > 0))
                    return loaded with { ApprovalMode = loaded.ApprovalMode is "auto" or "review" ? loaded.ApprovalMode : "review" };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }

        var (studio, marketplace) = DetectDevCheckouts(appDirectory, packageDirectory);
        return new WorkshopSettings(studio, marketplace, "", "review");
    }

    internal static (string Studio, string Marketplace) DetectDevCheckouts(params string[] seeds)
    {
        string studio = "", marketplace = "";
        foreach (string seed in seeds.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            string? dir = Path.GetFullPath(seed);
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
            {
                if (studio.Length == 0)
                {
                    if (IsStudioRoot(dir)) studio = dir;
                    else if (IsStudioRoot(Path.Combine(dir, "AccessRelayStudio-Source")))
                        studio = Path.Combine(dir, "AccessRelayStudio-Source");
                }
                if (marketplace.Length == 0)
                {
                    if (IsMarketplaceRoot(dir)) marketplace = dir;
                    else if (IsMarketplaceRoot(Path.Combine(dir, "AccessRelayMarketplace-Source")))
                        marketplace = Path.Combine(dir, "AccessRelayMarketplace-Source");
                }
                if (studio.Length > 0 && marketplace.Length > 0) return (studio, marketplace);
                dir = Path.GetDirectoryName(dir);
            }
        }
        return (studio, marketplace);
    }

    internal static bool IsStudioRoot(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Directory.Exists(path)
        && File.Exists(Path.Combine(path, "tools", "architecture", "check_game_ownership.py"));

    internal static bool IsMarketplaceRoot(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Directory.Exists(path)
        && File.Exists(Path.Combine(path, "tools", "validate.py"))
        && File.Exists(Path.Combine(path, "tools", "pack_builder.py"));
}
