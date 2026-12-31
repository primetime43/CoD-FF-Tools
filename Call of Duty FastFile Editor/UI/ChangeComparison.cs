using System.Buffers.Binary;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal static class ChangeComparison
{
    public static IEnumerable<ChangeDetail> Different(params (string Field, object Original, object Pending)[] fields) =>
        fields.Where(f => !Equals(f.Original, f.Pending))
            .Select(f => new ChangeDetail(f.Field, f.Original.ToString()!, f.Pending.ToString()!));

    public static IEnumerable<ChangeDetail> Sound(WaWSoundMix a, WaWSoundMix b) => Different(
        ("Volume min", a.VolumeMin, b.VolumeMin), ("Volume max", a.VolumeMax, b.VolumeMax),
        ("Pitch min", a.PitchMin, b.PitchMin), ("Pitch max", a.PitchMax, b.PitchMax),
        ("Distance min", a.DistanceMin, b.DistanceMin), ("Distance max", a.DistanceMax, b.DistanceMax),
        ("Probability", a.Probability, b.Probability), ("Reverb send", a.ReverbSend, b.ReverbSend));

    public static IEnumerable<ChangeDetail> Emitter(WaWEffectElement a, WaWEffectElement b) => Different(
        ("Spawn count", a.SpawnCount, b.SpawnCount), ("Spawn variation", a.SpawnVariation, b.SpawnVariation),
        ("Loop interval (ms)", a.LoopInterval ?? 0, b.LoopInterval ?? 0), ("Repeat count", a.RepeatCount ?? 0, b.RepeatCount ?? 0),
        ("Delay (ms)", a.Delay, b.Delay), ("Lifetime (ms)", a.Lifetime, b.Lifetime),
        ("Cull radius", a.CullRadius, b.CullRadius), ("Wind influence", a.WindInfluence, b.WindInfluence),
        ("Origin X", a.Origin.X, b.Origin.X), ("Origin Y", a.Origin.Y, b.Origin.Y), ("Origin Z", a.Origin.Z, b.Origin.Z),
        ("Offset radius", a.OffsetRadius, b.OffsetRadius), ("Offset height", a.OffsetHeight, b.OffsetHeight),
        ("Initial rotation", a.InitialRotation, b.InitialRotation), ("Gravity", a.Gravity, b.Gravity));

    public static FileComparison RawFile(string original, RawFileNode file, int allocation)
    {
        if (file.HeaderSize == 24 && file.IsCompressed)
            return new(original, file.RawFileContent, $"Original compressed storage {file.CompressedSize:N0} bytes · {file.TextEncoding.WebName}");
        string note = file.MaxSize == allocation ? "" : $"Reserved bytes {file.MaxSize:N0} → {allocation:N0}";
        if (!file.FitsAllocation(allocation))
            note = $"{file.ContentByteCount:N0} bytes exceed the selected allocation of {allocation:N0} bytes";
        return new(original, file.RawFileContent, note);
    }

    public static IEnumerable<ChangeDetail> Text(string original, string pending)
    {
        var diff = FastFileTextDiff.Compare(original, pending);
        bool changed = false;
        foreach (var line in diff.Lines)
        {
            if (line.Change == FastFileLineChange.Equal) continue;
            changed = true;
            yield return new($"{line.OriginalNumber?.ToString() ?? "–"} → {line.PatchNumber?.ToString() ?? "–"}",
                Escape(line.OriginalText), Escape(line.PatchText));
        }
        if (!changed) yield return new("Text", Escape(original), Escape(pending));
        static string Escape(string? text) => text?.Replace("\0", "\\0").Replace("\r", "\\r").Replace("\n", "\\n") ?? "—";
    }

    public static IEnumerable<ChangeDetail> Values(int offset, byte[] old, byte[] current, string format,
        int? weapon, string? oldLink, string? newLink, Platform platform)
    {
        bool littleEndian = platform == Platform.PC;
        if (format is "Weapon number" or "Weapon binding")
        {
            yield return new(format == "Weapon number" ? "Value" : "Binding", oldLink ?? "—", newLink ?? "—");
            yield break;
        }
        if (weapon.HasValue)
        {
            var field = WaWWeaponDefinition.Field(weapon.Value);
            string Display(byte[] value, string? link) =>
                link ?? field.Format((int)FastFileConstants.ReadUInt32(value, 0, littleEndian), platform);
            yield return new(field.Name, Display(old, oldLink), Display(current, newLink));
            yield break;
        }
        if (format.StartsWith("Curves/", StringComparison.Ordinal) && int.TryParse(format.AsSpan(7), out int velocities))
        {
            foreach (var change in WaWEffectCurves.Compare(old, current, velocities, littleEndian))
                yield return new(change.Field, change.Before, change.After);
            yield break;
        }
        if (format == "Image")
        {
            int first = 0, count = 0;
            for (int i = 0; i < old.Length; i++)
                if (old[i] != current[i] && count++ == 0) first = i;
            yield return new("Changed bytes", $"{old.Length:N0} bytes", $"{count:N0} of {old.Length:N0}");
            int length = Math.Min(16, old.Length - first);
            yield return new($"First at 0x{offset + first:X}", Convert.ToHexString(old, first, length), Convert.ToHexString(current, first, length));
            yield break;
        }
        if (format == "Material" && old.Length == 1)
        {
            var a = new WaWSamplerState(old[0]);
            var b = new WaWSamplerState(current[0]);
            foreach (var entry in Different(("Texture filter", a.Filter, b.Filter), ("Mip filter", a.MipFilter, b.MipFilter),
                         ("Clamp U", a.ClampU, b.ClampU), ("Clamp V", a.ClampV, b.ClampV), ("Clamp W", a.ClampW, b.ClampW)))
                yield return entry;
            yield break;
        }
        if (format == "Material" && oldLink != null && newLink != null)
            yield return new("Material", oldLink, newLink);
        if (format == "String")
        {
            yield return new("Text", System.Text.Encoding.Latin1.GetString(old).TrimEnd('\0'),
                System.Text.Encoding.Latin1.GetString(current).TrimEnd('\0'));
            yield break;
        }
        string[] labels = format switch
        {
            "Sound" => ["Volume min", "Volume max", "Pitch min", "Pitch max", "Distance min", "Distance max",
                "", "", "Probability", "", "", "", "", "", "", "", "", "", "Reverb send"],
            "Physics preset" => ["Mass", "Bounce", "Friction", "Bullet force", "Explosive force", "", "Piece spread",
                "Upward velocity", "", "Gravity scale"],
            "Animation" or "PC animation" => ["Frame rate", "Frequency"],
            "BaseHealth" => ["Base health"],
            "BreakHealth" => ["Break threshold"],
            "Physics constraint" => ["Distance", "Damping", "Power", "", "", "", "Spin scale", "Minimum angle", "Maximum angle"],
            "Color" => ["Red", "Green", "Blue", "Alpha"],
            "Rect" => ["X", "Y", "Width", "Height"],
            "Material" when old.Length == 3 => ["Sort key", "Rows", "Columns"],
            "Material" when old.Length == 4 => ["Link"],
            "Shader" or "Material" or "PC material" => ["X", "Y", "Z", "W"],
            _ => []
        };
        bool packedColor = format == "Color" && old.Length == 4;
        int step = !packedColor && old.Length % 4 == 0 ? 4 : 1;
        for (int i = 0; i < old.Length; i += step)
        {
            if (old.AsSpan(i, step).SequenceEqual(current.AsSpan(i, step))) continue;
            string label = labels.ElementAtOrDefault(i / step) ?? "";
            if (label.Length == 0) label = $"0x{offset + i:X}";
            string Value(byte[] data) => packedColor ? (data[i] / 255f).ToString("R") : step == 1 ? data[i].ToString() : format switch
            {
                "Int" when littleEndian => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i)).ToString(),
                "Int" or "BaseHealth" => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(i)).ToString(),
                "Asset" => $"0x{Convert.ToHexString(data, i, step)}",
                "Material" when data.Length == 4 => $"0x{(littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data)):X8}",
                "Rect" or "Color" or "Physics preset" when littleEndian => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(i)).ToString("R"),
                "PC animation" or "PC material" => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(i)).ToString("R"),
                _ => BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(i)).ToString("R")
            };
            yield return new(label, Value(old), Value(current));
        }
    }
}
