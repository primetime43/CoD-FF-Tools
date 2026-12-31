using System.Text.RegularExpressions;

namespace FastFileLib;

/// <summary>Finds candidate WaW FastFiles without requiring a complete installation.</summary>
public static class WaWDependencyFiles
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex CopySuffix = new(@" \(\d+\)$", RegexOptions.CultureInvariant);

    public static bool IsPatch(string path)
    {
        string name = FastFileName(path);
        return name == "patch" || name.StartsWith("patch_", StringComparison.Ordinal) ||
            name.EndsWith("_patch", StringComparison.Ordinal);
    }

    public static bool IsCompanionPatch(string path, string active)
    {
        string name = FastFileName(path);
        return name is "patch" or "patch_mp" || name == FastFileName(active) + "_patch";
    }

    /// <summary>Likely base archives for a named menu. Only a parsed definition confirms its owner.</summary>
    public static string[] SuggestMenuFiles(string active, string? menuList, IEnumerable<string> loaded)
    {
        string list = menuList?.Replace('\\', '/').ToLowerInvariant() ?? "";
        string archive = FastFileName(active);
        bool multiplayer = list.StartsWith("ui_mp/", StringComparison.Ordinal) ||
            !list.StartsWith("ui/", StringComparison.Ordinal) &&
            (archive.EndsWith("_mp", StringComparison.Ordinal) || archive.StartsWith("mp_", StringComparison.Ordinal));
        bool inGame = list.Contains("/scriptmenus/", StringComparison.Ordinal) ||
            list.Length == 0 && (archive is "patch" or "patch_mp" || archive.StartsWith("mp_", StringComparison.Ordinal));
        string ui = multiplayer ? "ui_mp" : "ui";
        string common = multiplayer ? "common_mp" : "common";
        string code = multiplayer ? "code_post_gfx_mp" : "code_post_gfx";
        string[] candidates = list.EndsWith("/code.txt", StringComparison.Ordinal) ? [code, ui, common] :
            inGame ? [common, ui] : [ui, common];
        var checkedNames = loaded.Append(active).Select(FastFileName).ToHashSet(PathComparer);
        return candidates.Where(name => !checkedNames.Contains(name)).Select(name => name + ".ff").ToArray();
    }

    public static (byte[] Zone, IReadOnlyList<WaWAssetRange> Ranges) ReadCompanion(string path, Platform target)
    {
        if (target == Platform.PS3)
        {
            var (bytes, references) = WaWPs3Validator.ReadProvider(path);
            return (bytes, references.AssetRanges);
        }
        var (zone, error) = TryReadZone(path, target);
        if (zone == null) throw new InvalidDataException(error);
        if (target == Platform.Xbox360)
        {
            ZoneAssetCatalog.ReadVerifiedWaWXbox360(zone, out var walk);
            return (zone, walk.AssetRanges);
        }
        return (zone, ZoneAssetCatalog.ReadWaWInlinePreviews(zone, target));
    }

    public static (byte[]? Zone, string? Error) TryReadPs3Zone(string path) => TryReadZone(path, Platform.PS3);

    public static (byte[]? Zone, string? Error) TryReadZone(string path, Platform target) =>
        TryReadZone(path, target, GameVersion.WaW);

    public static (byte[]? Zone, string? Error) TryReadZone(string path, Platform target, GameVersion game)
    {
        string title = game == GameVersion.WaW ? "World at War" : game.ToString();
        string expected = target switch
        {
            Platform.PS3 => "PS3", Platform.Xbox360 => "Xbox 360", Platform.PC => "PC", Platform.Wii => "Wii",
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
        try
        {
            if (Path.GetExtension(path).Equals(".zone", StringComparison.OrdinalIgnoreCase))
                return game == GameVersion.WaW && target == Platform.PS3 ? (File.ReadAllBytes(path), null) :
                    (null, $"Choose a {title} {expected} FastFile to verify its platform.");
            var format = FastFileInfo.FromFile(path);
            if (format.GameVersion != game || format.Platform != expected)
                return (null, $"Choose a {title} {expected} FastFile.");
            string temporary = Path.GetTempFileName();
            try
            {
                return FastFileProcessor.TryDecompress(path, temporary, out _, out string? error)
                    ? (File.ReadAllBytes(temporary), null)
                    : (null, error ?? "Could not decompress the FastFile.");
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }

    public static string[] Find(string active, IReadOnlyList<string> recent, IReadOnlyList<string> folders,
        CancellationToken cancellationToken = default, bool includeNearby = true)
    {
        var candidates = new List<string>();
        var scanned = new HashSet<string>(PathComparer);
        var roots = includeNearby ? folders.Concat(recent.Prepend(active).Select(InstallRoot).OfType<string>()) : folders;
        foreach (string folder in roots)
            if (Directory.Exists(folder) && scanned.Add(folder))
                AddFolder(folder, recursive: true);
        if (includeNearby && Path.GetDirectoryName(active) is { Length: > 0 } adjacent && scanned.Add(adjacent))
            AddFolder(adjacent, recursive: false);

        return (includeNearby ? recent : []).Concat(candidates.OrderBy(path => FastFileName(path).EndsWith("_load", StringComparison.Ordinal))
                .ThenBy(path => path, PathComparer))
            .Where(path => !PathComparer.Equals(path, active) && File.Exists(path))
            .Distinct(PathComparer)
            .OrderByDescending(path => IsCompanionPatch(path, active))
            .ThenByDescending(IsPatch).ToArray();

        void AddFolder(string folder, bool recursive)
        {
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = recursive, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (string path in Directory.EnumerateFiles(folder, "*.ff", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    candidates.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A removed or unreadable folder does not invalidate other sources.
            }
        }
    }

    internal static string FastFileName(string path) =>
        CopySuffix.Replace(Path.GetFileNameWithoutExtension(path), "").ToLowerInvariant();

    private static string? InstallRoot(string path)
    {
        for (string? folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (PathComparer.Equals(Path.GetFileName(folder), "USRDIR"))
                return folder;
        return null;
    }
}
