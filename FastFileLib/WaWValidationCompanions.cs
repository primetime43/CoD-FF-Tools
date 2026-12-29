namespace FastFileLib;

/// <summary>Stock requests are candidates for dependency checks, not proof of runtime precedence.</summary>
public sealed record WaWCompanionSearch(string Folder, string? Profile, IReadOnlyList<string> Selected,
    IReadOnlyList<string> NotFound, IReadOnlyList<string> Incompatible);

internal static class WaWValidationCompanions
{
    // BLUS30192 startup request tables at 0x008627C4 (MP) and 0x008A3D3C (SP).
    private static readonly string[] Multiplayer = ["code_post_gfx_mp", "patch_mp", "common_mp", "patch_ui_mp", "ui_mp"];
    private static readonly string[] SinglePlayer = ["code_post_gfx", "patch", "common", "patch_ui", "ui"];

    public static WaWCompanionSearch Find(string folder, string input, IReadOnlyList<WaWAssetRange> assets,
        IEnumerable<string> manual, List<WaWValidationIssue> issues, bool xbox = false)
    {
        var selected = new List<string>();
        var missing = new List<string>();
        var incompatible = new List<string>();
        string active = WaWDependencyFiles.FastFileName(input);
        string? map = MapName(active, assets);
        bool mp = map?.StartsWith("mp_", StringComparison.Ordinal) ?? Multiplayer.Contains(active);
        string? profile = mp ? "Multiplayer" : map != null || SinglePlayer.Contains(active) ? "Single-player" : null;
        var search = new WaWCompanionSearch(folder, profile, selected.AsReadOnly(), missing.AsReadOnly(), incompatible.AsReadOnly());
        if (!Directory.Exists(folder))
        {
            issues.Add(new("game-folder", WaWValidationSeverity.Incomplete,
                $"Cannot open the game folder '{folder}'. Choose a different folder or clear it."));
            return search;
        }
        if (profile == null)
        {
            issues.Add(new("game-profile", WaWValidationSeverity.Incomplete,
                "Could not identify the stock game mode or map. Add companion files manually or use the original filename."));
            return search;
        }

        // Map requests release the UI zones. Never use another level's definitions.
        string[] startup = mp ? Multiplayer : SinglePlayer;
        IEnumerable<string> names = map == null ? startup :
            [.. startup.Take(3), map + "_load", map + "_patch", map];
        var exclude = manual.Select(WaWDependencyFiles.FastFileName).ToHashSet();
        exclude.Add(active);
        var candidates = WaWDependencyFiles.Find(input, [], [folder], includeNearby: false)
            .ToLookup(WaWDependencyFiles.FastFileName);
        foreach (string name in names.Where(name => !exclude.Contains(name)))
        {
            var matches = candidates[name].Where(IsCompatible).ToArray();
            if (matches.Length == 1)
                selected.Add(matches[0]);
            else if (matches.Length == 0)
                missing.Add(name + ".ff");
            else
                issues.Add(new("companion-ambiguous", WaWValidationSeverity.Incomplete,
                    $"Choose one copy of {name}.ff manually. Found {string.Join(", ", matches)}."));
        }
        return search;

        bool IsCompatible(string path)
        {
            try
            {
                var info = FastFileInfo.FromFile(path);
                if (info.GameVersion == GameVersion.WaW && (xbox ? info.Platform == "Xbox 360" :
                    info.Platform == "PS3" && !info.IsSigned))
                    return true;
                incompatible.Add(path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                issues.Add(new("companion-read", WaWValidationSeverity.Incomplete,
                    $"Could not inspect '{path}'. {ex.Message}"));
            }
            return false;
        }
    }

    private static string? MapName(string name, IReadOnlyList<WaWAssetRange> assets)
    {
        if (Multiplayer.Contains(name) || SinglePlayer.Contains(name)) return null;
        if (name.EndsWith("_load", StringComparison.Ordinal)) name = name[..^5];
        else if (name.EndsWith("_patch", StringComparison.Ordinal)) name = name[..^6];
        if (name.StartsWith("mp_", StringComparison.Ordinal) || name.StartsWith("nazi_zombie_", StringComparison.Ordinal))
            return name;
        // Campaign names don't have a common prefix. Require a corresponding world definition.
        return assets.Any(a => (a.GraphicsWorld != null || a.CollisionMap != null) &&
            string.Equals(a.Name?.Replace('\\', '/'), $"maps/{name}.d3dbsp", StringComparison.OrdinalIgnoreCase))
            ? name : null;
    }
}
