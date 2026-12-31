using System;
using System.IO;
using FastFileLib.Logging;

namespace FastFileLib;

/// <summary>
/// Canonical "save zone to FastFile" entry point shared by every GUI and the CLI.
/// All callers route through here so platform-aware decisions (LE/BE version
/// bytes, single-zlib vs 64KB-block compression, MW2 PC's quirky preamble,
/// Xbox 360 signed streaming) live in one place. Adding a new "produce FF on
/// disk" callsite elsewhere is the bug pattern that caused the PC ui.ff
/// "version -2097086464" regression — don't do it.
/// </summary>
/// <remarks>
/// Three entry points by detection contract:
///   * <see cref="Save"/> — caller already knows game + platform. Used by the
///     editor when an opened FastFile carries the source's IsPC/IsXbox360/etc.
///   * <see cref="SaveDetectingFromZone"/> — auto-detects game + platform from
///     zone bytes. Used by the CLI's <c>compress</c> command and the editor's
///     Tools &gt; Compress Zone to FF flow.
///   * <see cref="SaveDetecting"/> — path-based convenience wrapper around
///     SaveDetectingFromZone.
/// </remarks>
public static class FastFileSaveService
{
    /// <summary>
    /// Saves the zone at <paramref name="zoneFilePath"/> back to a FastFile at
    /// <paramref name="ffFilePath"/> using the explicitly-supplied game and
    /// platform. Use when you already know what was loaded (e.g. from a
    /// previously-opened FF header).
    /// </summary>
    /// <param name="signed">True for the Xbox 360 signed streaming format
    /// (IWff0100 + IWffs100 + hash table). Requires <paramref name="originalFfPath"/>
    /// so the hash table can be copied from the source.</param>
    /// <param name="originalFfPath">Path to the original FF (for signed Xbox 360
    /// hash table copy, MW2 extended-header timestamp, or WaW Xbox 360 update framing).
    /// Pass null for fresh builds.</param>
    public static void Save(
        string zoneFilePath,
        string ffFilePath,
        GameVersion gameVersion,
        string platform,
        bool signed = false,
        string? originalFfPath = null)
    {
        if (zoneFilePath is null) throw new ArgumentNullException(nameof(zoneFilePath));
        if (ffFilePath is null) throw new ArgumentNullException(nameof(ffFilePath));
        if (platform is null) throw new ArgumentNullException(nameof(platform));

        if (string.Equals(Path.GetFullPath(zoneFilePath), Path.GetFullPath(ffFilePath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The zone and FastFile need separate paths.", nameof(ffFilePath));

        string staged = ffFilePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using var expected = File.OpenRead(zoneFilePath);
            WriteStaged(zoneFilePath, staged, gameVersion, platform, signed, originalFfPath);
            Verify(staged, expected);
            File.Move(staged, ffFilePath, overwrite: true);
            LogSave("Verified", ffFilePath, gameVersion, platform, signed);
        }
        finally { CleanUp(staged); }
    }

    // The paired WaW save has its own strict reader and commits the zone and FF together.
    internal static void WriteStaged(string zone, string staged, GameVersion game, string platform,
        bool signed = false, string? originalFfPath = null) =>
        FastFileProcessor.Recompress(zone, staged, game, platform, signed, originalFfPath);

    /// <summary>Reopen the container and compare the entire decompressed stream against the input zone.</summary>
    internal static void Verify(string staged, Stream expected)
    {
        string reopened = Path.GetTempFileName();
        try
        {
            FastFileProcessor.Decompress(staged, reopened);
            using var actual = File.OpenRead(reopened);
            if (expected.Length != actual.Length)
                throw new InvalidDataException($"Expected {expected.Length:N0} zone bytes, reopened {actual.Length:N0}.");

            byte[] source = new byte[65536], saved = new byte[source.Length];
            while (expected.Position < expected.Length)
            {
                long offset = expected.Position;
                int count = (int)Math.Min(source.Length, expected.Length - offset);
                expected.ReadExactly(source, 0, count);
                actual.ReadExactly(saved, 0, count);
                int match = source.AsSpan(0, count).CommonPrefixLength(saved.AsSpan(0, count));
                if (match != count)
                    throw new InvalidDataException($"Zone mismatch at 0x{offset + match:X}. Expected 0x{source[match]:X2}, reopened 0x{saved[match]:X2}.");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new InvalidDataException($"FastFile verification failed. The destination was left unchanged. {ex.Message}", ex);
        }
        finally { CleanUp(reopened); }
    }

    internal static void CleanUp(string? path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Detects game + platform from zone bytes. Detection chain: PC (LE) → Wii
    /// (BE + 56-byte layout) → Xbox 360 (BE + WaW magic MemAlloc1) → PS3 fallback.
    /// Ambiguous console zones default to PS3. Use Save with the known platform for MW2 Xbox 360.
    /// </summary>
    /// <param name="fallbackGame">Used if game detection returns Unknown
    /// (e.g. a custom mod zone with non-magic MemAlloc).</param>
    public static (GameVersion gameVersion, string platform) DetectFromZone(
        byte[] zoneData,
        GameVersion fallbackGame = GameVersion.WaW)
    {
        if (zoneData is null) throw new ArgumentNullException(nameof(zoneData));

        GameVersion gameVersion = FastFileInfo.DetectGameFromZoneData(zoneData);
        if (gameVersion == GameVersion.Unknown) gameVersion = fallbackGame;

        string platform =
            FastFileInfo.IsZoneDataPC(zoneData) ? "PC" :
            FastFileInfo.IsZoneDataWii(zoneData) ? "Wii" :
            FastFileInfo.IsZoneDataXbox360(zoneData) ? "Xbox360" :
            "PS3";

        return (gameVersion, platform);
    }

    /// <summary>
    /// Saves a zone byte array to a FastFile, detecting game + platform from
    /// the zone bytes themselves via <see cref="DetectFromZone"/>.
    /// </summary>
    /// <param name="fallbackGame">Used if game detection returns Unknown
    /// (e.g. a custom mod zone with non-magic MemAlloc).</param>
    public static void SaveDetectingFromZone(
        byte[] zoneData,
        string ffFilePath,
        GameVersion fallbackGame = GameVersion.WaW)
    {
        if (ffFilePath is null) throw new ArgumentNullException(nameof(ffFilePath));

        var (gameVersion, platform) = DetectFromZone(zoneData, fallbackGame);
        string zone = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(zone, zoneData);
            Save(zone, ffFilePath, gameVersion, platform);
        }
        finally { CleanUp(zone); }
    }

    /// <summary>
    /// Path-based wrapper around <see cref="SaveDetectingFromZone"/>: reads the
    /// zone from <paramref name="zoneFilePath"/> and auto-detects game/platform
    /// before compressing to <paramref name="ffFilePath"/>.
    /// </summary>
    public static void SaveDetecting(
        string zoneFilePath,
        string ffFilePath,
        GameVersion fallbackGame = GameVersion.WaW)
    {
        if (zoneFilePath is null) throw new ArgumentNullException(nameof(zoneFilePath));
        var (game, platform) = DetectFromZone(File.ReadAllBytes(zoneFilePath), fallbackGame);
        Save(zoneFilePath, ffFilePath, game, platform);
    }

    internal static void LogSave(string source, string ffFilePath, GameVersion game, string platform, bool signed)
    {
        LogService.Info("Save",
            $"src={source} file='{Path.GetFileName(ffFilePath)}' game={game} platform={platform} signed={signed}");
    }
}
