using System.Numerics;
using System.Text;

namespace FastFileLib;

/// <summary>Moves keyed by opening-brace offsets relative to the original inline entity text.</summary>
public sealed record WaWFixedEntityEdit(int Pool, WaWMapEntities Body, string Original,
    IReadOnlyDictionary<int, string> Positions)
{
    // Accept the line-oriented quoted fields used by the map browser and writer.
    // A brace in a quoted value, duplicate origin or incomplete record makes offsets ambiguous.
    private static bool TryOrigins(string text, out Dictionary<int, Vector3> origins)
    {
        origins = [];
        int entity = -1;
        for (int start = 0; start < text.Length;)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var line = text.AsSpan(start, end - start).TrimStart(" \t");
            int offset = end - line.Length;
            line = line.TrimEnd(" \t\r");
            start = end + 1;
            if (line.IsEmpty) continue;
            if (line.SequenceEqual("{"))
            {
                if (entity >= 0) return false;
                entity = offset;
            }
            else if (line.SequenceEqual("}"))
            {
                if (entity < 0) return false;
                entity = -1;
            }
            else
            {
                if (entity < 0 || line.ContainsAny('{', '}', '\r') ||
                    !WaWMapEntities.TryReadProperty(line, out var key, out var value)) return false;
                if (key.Equals("origin", StringComparison.OrdinalIgnoreCase) &&
                    (!WaWMapEntities.TryReadVector(value, out var position) || !origins.TryAdd(entity, position)))
                    return false;
            }
        }
        return entity == -1 && origins.Count > 0;
    }

    internal static bool CanEdit(byte[] zone, WaWMapEntities body) =>
        body.TextLength > 1 && body.ReadText(zone) is { } text && text.Length == body.TextLength - 1 &&
        !text.Contains('\0') && TryOrigins(text, out _);

    public byte[] Prepare(byte[] zone, Platform platform, ZoneAssetEntry owner)
    {
        bool pc = platform == Platform.PC;
        if (platform is not (Platform.PC or Platform.Wii) || !owner.Editable || owner.PoolOffset != Pool ||
            owner.Body?.InlineEntities != Body || Body.TextOffset < Body.HeaderOffset + 12 ||
            Body.TextOffset > zone.Length - Body.TextLength ||
            FastFileConstants.ReadUInt32(zone, Body.HeaderOffset + 4, pc) != uint.MaxValue ||
            FastFileConstants.ReadUInt32(zone, Body.HeaderOffset + 8, pc) != Body.TextLength ||
            Body.ReadText(zone) != Original || !TryOrigins(Original, out var expected))
            throw new InvalidDataException($"Missing, read-only or stale entity text at 0x{Body.HeaderOffset:X}.");

        foreach (var (offset, value) in Positions)
        {
            if (!expected.ContainsKey(offset) || !WaWMapEntities.TryReadVector(value, out var point))
                throw new InvalidDataException($"Invalid entity origin at text offset 0x{offset:X}.");
            expected[offset] = point;
        }
        byte[] result = WaWMapEntityOriginEditor.Replace(zone.AsSpan(Body.TextOffset, Body.TextLength), Positions);
        // Text can shift inside the original allocation. Verify the edited origins in entity order.
        if (!TryOrigins(Encoding.Latin1.GetString(result.AsSpan(0, result.Length - 1)), out var actual) ||
            !actual.Values.SequenceEqual(expected.Values))
            throw new InvalidDataException("The edited entity positions could not be read back.");
        return result;
    }
}
