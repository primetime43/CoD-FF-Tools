using System.Buffers.Binary;
using System.Text;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

public enum FastFileComparisonStatus
{
    Added,
    Changed,
    SerializedDataDiffers,
    BaseReference,
    UnresolvedReference,
    ContentsUnavailable,
    DuplicateName,
    Unchanged,
    BaseOnly
}

public sealed record FastFileComparisonEntry(string Type, string Name, FastFileComparisonStatus Status,
    FastFileComparisonAsset? Original, FastFileComparisonAsset? Patch)
{
    public string? OriginalMenuContext { get; init; }
}

public sealed record FastFileComparisonAsset(string Type, string Name, ReadOnlyMemory<byte> Bytes,
    bool IsReference = false, bool HasContents = true)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal Lazy<string>? DecodedText { get; init; }
    internal IReadOnlyList<WaWMenuComparisonMember>? MenuMembers { get; init; }
    public bool HasDecodedPreview => DecodedText != null || MenuMembers != null;
    public string? ReadMenuList() => MenuMembers == null ? null : WaWMenuComparisonPreview.RenderList(MenuMembers);

    public string? ReadText()
    {
        if (!HasContents || IsReference)
            return null;
        if (DecodedText != null)
            return DecodedText.Value;
        if (ReadMenuList() is { } list)
            return list;
        if (Type == "localize")
            return EscapeControls(Encoding.Latin1.GetString(Bytes.Span));
        if (Type != "rawfile")
            return null;

        var bytes = Bytes.Span;
        bool textExtension = FastFileConstants.IsValidRawFileExtension(Path.GetExtension(Name));
        string value;
        try
        {
            if (bytes.StartsWith("\uFEFF"u8))
                value = StrictUtf8.GetString(bytes[3..]);
            else if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
                value = new UnicodeEncoding(false, false, true).GetString(bytes[2..]);
            else if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
                value = new UnicodeEncoding(true, false, true).GetString(bytes[2..]);
            else
                value = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            if (!textExtension)
                return null;
            value = Encoding.Latin1.GetString(bytes);
        }

        if (textExtension)
            value = value.TrimEnd('\0');
        if (value.Contains('\0'))
            return null;
        int controls = value.Count(IsEscapedControl);
        if (controls != 0 && (!textExtension || controls > Math.Max(4, value.Length / 40)))
            return null;
        return controls == 0 ? value : EscapeControls(value);
    }

    private static bool IsEscapedControl(char c) => char.IsControl(c) && c is not ('\t' or '\r' or '\n');

    private static string EscapeControls(string value)
    {
        if (!value.Any(IsEscapedControl))
            return value;
        var escaped = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (IsEscapedControl(c))
                escaped.Append("\\x").Append(((int)c).ToString("X2"));
            else
                escaped.Append(c);
        }
        return escaped.ToString();
    }
}

public sealed record FastFileComparisonResult(IReadOnlyList<FastFileComparisonEntry> Entries,
    string? OriginalCoverage, string? PatchCoverage);

/// <summary>Compares original and update archives without applying the update to either file.</summary>
public static class FastFileComparison
{
    public static FastFileComparisonResult Compare(string originalPath, string patchPath)
    {
        if (string.Equals(Path.GetFullPath(originalPath), Path.GetFullPath(patchPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose two different FastFiles.");

        var originalInfo = FastFileInfo.FromFile(originalPath);
        var patchInfo = FastFileInfo.FromFile(patchPath);
        if (originalInfo.GameVersion is not (GameVersion.CoD4 or GameVersion.WaW or GameVersion.MW2) ||
            originalInfo.GameVersion != patchInfo.GameVersion)
            throw new InvalidDataException("Choose two FastFiles from the same supported game (CoD4, WaW, or MW2).");

        bool includeVerifiedAssets = originalInfo.GameVersion == GameVersion.WaW &&
            originalInfo.Platform == "PS3" && patchInfo.Platform == "PS3";
        var original = ReadAssets(originalPath, originalInfo, includeVerifiedAssets, out string? originalCoverage);
        var patch = ReadAssets(patchPath, patchInfo, includeVerifiedAssets, out string? patchCoverage);
        return new FastFileComparisonResult(Match(original, patch), originalCoverage, patchCoverage);
    }

    public static IReadOnlyList<FastFileComparisonEntry> Match(
        IEnumerable<FastFileComparisonAsset> original, IEnumerable<FastFileComparisonAsset> patch)
    {
        var left = original.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
        var right = patch.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
        var entries = new List<FastFileComparisonEntry>();
        foreach (string key in left.Select(group => group.Key).Union(right.Select(group => group.Key), StringComparer.OrdinalIgnoreCase))
        {
            var baseEntries = left[key];
            var patchEntries = right[key];
            // A comma-prefixed entry can coexist with a definition. Compare the definition if present.
            var bases = DefinitionsFirst(baseEntries);
            var patches = DefinitionsFirst(patchEntries);
            var a = bases.FirstOrDefault();
            var b = patches.FirstOrDefault();
            var entry = (b ?? a)!;
            var status = bases.Length > 1 || patches.Length > 1 ? FastFileComparisonStatus.DuplicateName
                : b == null ? FastFileComparisonStatus.BaseOnly
                : b.IsReference ? a is { IsReference: false } ? FastFileComparisonStatus.BaseReference : FastFileComparisonStatus.UnresolvedReference
                : a == null ? FastFileComparisonStatus.Added
                : !a.HasContents || !b.HasContents || a.IsReference ? FastFileComparisonStatus.ContentsUnavailable
                : a.HasDecodedPreview && b.HasDecodedPreview &&
                    !string.Equals(a.ReadText(), b.ReadText(), StringComparison.Ordinal) ? FastFileComparisonStatus.Changed
                : a.Bytes.Span.SequenceEqual(b.Bytes.Span) ? FastFileComparisonStatus.Unchanged
                : entry.Type is "rawfile" or "localize" ? FastFileComparisonStatus.Changed
                : FastFileComparisonStatus.SerializedDataDiffers;
            entries.Add(new FastFileComparisonEntry(entry.Type, entry.Name.TrimStart(','), status,
                bases.Length == 1 ? a : null, patches.Length == 1 ? b : null)
            {
                OriginalMenuContext = a == null && b?.MenuMembers is { } members
                    ? FindOriginalMenus(members) : null
            });
        }
        return entries.OrderBy(entry => entry.Type, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();

        static string Key(FastFileComparisonAsset asset) =>
            KeyFor(asset.Type, asset.Name);

        static string KeyFor(string type, string name) => type + "\0" + name.TrimStart(',').Replace('\\', '/');

        string? FindOriginalMenus(IReadOnlyList<WaWMenuComparisonMember> members)
        {
            var found = new List<WaWMenuComparisonMember>();
            foreach (var member in members)
            {
                if (member.Name == null)
                    continue;
                var definitions = left[KeyFor("menu", member.Name)].Where(asset => !asset.IsReference).Take(2).ToArray();
                if (definitions is [{ MenuMembers: [{ } definition] }])
                    found.Add(definition);
            }
            return found.Count == 0 ? null : WaWMenuComparisonPreview.RenderList(found);
        }

        static FastFileComparisonAsset[] DefinitionsFirst(IEnumerable<FastFileComparisonAsset> entries)
        {
            var assets = entries.ToArray();
            return assets.Any(asset => !asset.IsReference) ? assets.Where(asset => !asset.IsReference).ToArray() : assets;
        }
    }

    private static IReadOnlyList<FastFileComparisonAsset> ReadAssets(string path, FastFileInfo info,
        bool includeVerifiedAssets, out string? coverage)
    {
        string temporary = Path.GetTempFileName();
        byte[] zone;
        try
        {
            if (!FastFileProcessor.TryDecompress(path, temporary, out _, out string? error))
                throw new InvalidDataException($"{Path.GetFileName(path)}: {error}");
            zone = File.ReadAllBytes(temporary);
        }
        finally
        {
            File.Delete(temporary);
        }

        bool wawPs3 = info.GameVersion == GameVersion.WaW && info.Platform == "PS3";
        var verified = wawPs3 ? WaWStringReferences.Create(zone, false, [], collectAssetRanges: true) : null;
        int countOffset = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false);
        uint declared = verified != null && zone.Length >= countOffset + sizeof(uint)
            ? BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(countOffset, sizeof(uint))) : 0;
        var last = verified != null && verified.VerifiedAssetCount == declared
            ? verified.AssetRanges.LastOrDefault() : default;
        var catalog = verified == null ? ZoneAssetCatalog.FromZone(zone, info) : null;
        IReadOnlyList<RawFileLocation> raw = verified != null
            ? RawFileScanner.ReadWaWPs3RawFiles(zone, verified)
            : RawFileScanner.ReadVerified(zone, catalog!,
                info.GameVersion, info.IsPC, includeFooter: false);
        var assets = new List<FastFileComparisonAsset>();
        foreach (var file in raw)
        {
            // A verified trailing empty rawfile with an extensionless zone name is archive metadata.
            if (last.TypeId == (uint)CoD5AssetTypePS3.rawfile && last.StartOffset == file.HeaderOffset &&
                file.DataSize == 0 && Path.GetExtension(file.Name).Length == 0)
                continue;
            assets.Add(new FastFileComparisonAsset("rawfile", file.Name, file.Data));
        }
        coverage = null;
        if (verified == null)
        {
            if (catalog!.Total.Total == 0 || catalog.Total.Total != catalog.Total.Verified)
                coverage = $"{catalog.Total.Verified:N0} of {catalog.Total.Total:N0} asset entries verified";
            return assets;
        }

        if (declared != verified.VerifiedAssetCount || verified.VerifiedEndOffset == 0)
            coverage = $"{verified.VerifiedAssetCount:N0} of {declared:N0} asset entries verified";
        if (!includeVerifiedAssets)
            return assets;

        var menuOffsets = new HashSet<int>();
        foreach (var range in verified.AssetRanges)
        {
            if (range.TypeId == (uint)CoD5AssetTypePS3.rawfile)
                continue;
            if ((range.TypeId != (uint)CoD5AssetTypePS3.menu || range.MenuList == null) &&
                range.Name is { Length: > 0 } name)
            {
                if (range.TypeId == (uint)CoD5AssetTypePS3.localize)
                {
                    string? text = verified.ReadPs3LocalizedText(range);
                    assets.Add(new FastFileComparisonAsset("localize", name,
                        text == null ? ReadOnlyMemory<byte>.Empty : Encoding.Latin1.GetBytes(text), HasContents: text != null));
                }
                else
                    AddSerialized(((CoD5AssetTypePS3)range.TypeId).ToString(), name, range.StartOffset, range.EndOffset,
                        members: range.MenuList?.Slots.Select(slot => WaWMenuComparisonPreview.ReadMember(slot, verified)).ToArray());
            }
            if (range.MenuList is not { } menus)
                continue;
            foreach (var slot in menus.Slots)
                if (slot.Menu is { } menu && menuOffsets.Add(menu.StartOffset) &&
                    verified.ReadMenuText(menu.Name) is { Length: > 0 } menuName)
                    AddSerialized("menu", menuName, menu.StartOffset, menu.EndOffset,
                        new Lazy<string>(() => WaWMenuComparisonPreview.RenderMenu(zone, menu, verified)),
                        [WaWMenuComparisonPreview.ReadMember(slot, verified)]);
        }
        return assets;

        void AddSerialized(string type, string name, int start, int end,
            Lazy<string>? decoded = null, IReadOnlyList<WaWMenuComparisonMember>? members = null)
        {
            if (start >= 0 && end >= start && end <= zone.Length)
                assets.Add(new FastFileComparisonAsset(type, name, zone.AsMemory(start, end - start),
                    IsReference: name.StartsWith(','))
                {
                    DecodedText = decoded,
                    MenuMembers = members
                });
        }
    }
}
