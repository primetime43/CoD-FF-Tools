using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastFileLib;

/// <summary>Portable WaW PS3 changes. Offsets always refer to the unmodified, decompressed zone.</summary>
public sealed record WaWModProject(int Version, string Active, WaWModFile[] Files)
{
    public const int CurrentVersion = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, // Vector3
        IgnoreReadOnlyProperties = true, // derived placement rotation
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static string Fingerprint(string zonePath)
    {
        using var input = File.OpenRead(zonePath);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    public static WaWModProject Read(string path)
    {
        using var input = File.OpenRead(path);
        var project = JsonSerializer.Deserialize<WaWModProject>(input, Options)
            ?? throw new InvalidDataException("Empty mod project.");
        project.Validate();
        return project;
    }

    public void Save(string path)
    {
        Validate();
        if (!Path.GetExtension(path).Equals(".ffmod", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .ffmod project file.");
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, this, Options);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private void Validate()
    {
        if (Version != CurrentVersion) throw new InvalidDataException($"Unsupported mod project version {Version}.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Files is not { Length: > 0 }) throw new InvalidDataException("This project contains no FastFiles.");
        foreach (var file in Files)
        {
            if (file == null || !IsFileName(file.Name) || !file.Name.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) ||
                !names.Add(file.Name) || file.ZoneSha256 is not { Length: 64 } || !file.ZoneSha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Expected distinct FastFile names and valid zone fingerprints.");
            if (file.Raw == null || file.Localized == null || file.Menus == null || file.Values == null || file.Cells == null ||
                file.Lights == null || file.Clips == null || file.Entities == null || file.DoorCosts == null || file.Links == null || file.Props == null)
                throw new InvalidDataException($"Missing edit collection in {file.Name}.");
            if (file.Cells.Any(c => c == null || c.Pool < 0 || c.Index < 0 || c.Text == null))
                throw new InvalidDataException("Invalid string table cell.");
            if (file.DoorCosts.Any(d => d == null || d.Offset < 0 || string.IsNullOrWhiteSpace(d.Target) || d.Cost < 0))
                throw new InvalidDataException($"Invalid door cost in {file.Name}.");
            foreach (var raw in file.Raw)
                if (raw == null || raw.Offset < 0 || string.IsNullOrEmpty(raw.Name) ||
                    raw.Allocation is < 0 or > RawFileScanner.MaxRawFileSize || raw.Text == null && raw.Allocation == null)
                    throw new InvalidDataException($"Invalid raw file edit in {file.Name}.");
            if (file.Values.Any(patch => patch == null || string.IsNullOrWhiteSpace(patch.Type) ||
                string.IsNullOrWhiteSpace(patch.Format) || patch.Name == null))
                throw new InvalidDataException($"Missing value edit details in {file.Name}.");
            long end = 0;
            foreach (var patch in file.Values.OrderBy(v => v.Offset))
            {
                if (patch.Offset < end || patch.Bytes is not { Length: > 0 } ||
                    patch.Provider != null && (!IsFileName(patch.Provider) || patch.WeaponPool == null) ||
                    patch.WeaponPool.HasValue != patch.WeaponField.HasValue)
                    throw new InvalidDataException($"Invalid or overlapping value edits in {file.Name}.");
                end = (long)patch.Offset + patch.Bytes.Length;
            }
        }
        if (!names.Contains(Active)) throw new InvalidDataException("The active FastFile is missing from this project.");
    }

    private static bool IsFileName(string name) => !string.IsNullOrWhiteSpace(name) &&
        name.IndexOfAny(['/', '\\', ':']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        name is not "." and not "..";
}

public sealed record WaWModFile(string Name, string ZoneSha256)
{
    public WaWModRaw[] Raw { get; init; } = [];
    public Dictionary<int, string> Localized { get; init; } = [];
    public WaWStringTableEdit[] Cells { get; init; } = [];
    public Dictionary<int, string> Menus { get; init; } = [];
    public WaWModValue[] Values { get; init; } = [];
    public Dictionary<int, byte[]> Lights { get; init; } = [];
    public Dictionary<int, WaWClipState> Clips { get; init; } = [];
    public WaWModEntity[] Entities { get; init; } = [];
    public WaWModDoorCost[] DoorCosts { get; init; } = [];
    public WaWModLink[] Links { get; init; } = [];
    public WaWModProp[] Props { get; init; } = [];

    public void CheckOriginal(string fingerprint)
    {
        if (!ZoneSha256.Equals(fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{Name} has a different zone. Locate the original version used by this project.");
    }
}

public sealed record WaWModRaw(int Offset, string Name, string? Text, int? Allocation);
public sealed record WaWModValue(int Offset, byte[] Bytes, string Type, string Name, string Format,
    string? OldLink = null, string? NewLink = null, int? WeaponPool = null, int? WeaponField = null,
    string? Provider = null, int? EmitterPool = null);
public sealed record WaWModEntity(int Offset, int Key, string Position);
public sealed record WaWModDoorCost(int Offset, string Target, int Cost);
public sealed record WaWModLink(int Offset, int Node, int Link, bool Removed);
public sealed record WaWModProp(int Pool, int Index, WaWPropPose? Pose, bool Removed);
