using System.Buffers.Binary;

namespace FastFileLib;

public readonly record struct WaWAccuracyPoint(float X, float Y);

public sealed record WaWWeaponAccuracyCurve(string Target, bool Original, string? Name, uint Pointer,
    uint Count, int FileOffset, IReadOnlyList<WaWAccuracyPoint> Points)
{
    public bool Resolved => FileOffset >= 0;
    public int HeaderOffset { get; init; }

    internal static IReadOnlyList<WaWWeaponAccuracyCurve> Read(byte[] zone, WaWWeaponPreviewReferences weapon,
        IReadOnlyDictionary<int, string> names, bool pc = false)
    {
        var result = new List<WaWWeaponAccuracyCurve>();
        uint Word(int offset) => FastFileConstants.ReadUInt32(zone, weapon.Header + offset, pc);
        foreach (int graph in new[] { 0, 4 })
        {
            uint count = Word(0x898 + graph);
            foreach (bool original in new[] { false, true })
            {
                int field = (original ? 0x890 : 0x888) + graph;
                uint pointer = Word(field);
                if (pointer == 0 && count == 0) continue;
                int start = weapon.KnotOffsets.GetValueOrDefault(field, -1);
                // Only the stream reader can supply a bounded inline or shared array.
                var points = new WaWAccuracyPoint[start < 0 ? 0 : count];
                for (int i = 0; i < points.Length; i++)
                {
                    var pair = zone.AsSpan(start + 8 * i, 8);
                    points[i] = pc ? new(BinaryPrimitives.ReadSingleLittleEndian(pair), BinaryPrimitives.ReadSingleLittleEndian(pair[4..]))
                        : new(BinaryPrimitives.ReadSingleBigEndian(pair), BinaryPrimitives.ReadSingleBigEndian(pair[4..]));
                }
                result.Add(new(graph == 0 ? "AI vs AI" : "AI vs player", original, names.GetValueOrDefault(0x880 + graph),
                    pointer, count, start, Array.AsReadOnly(points)) { HeaderOffset = field });
            }
        }
        return result;
    }
}

public sealed record WaWFlameTable(bool FirstPerson, int FileOffset, string? Name, IReadOnlyList<float> Values,
    IReadOnlyDictionary<int, WaWModelMaterial> Materials, IReadOnlyDictionary<int, string> Sounds)
{
    public const int Size = 0x1DC;
    public static IReadOnlyList<string> Parameters { get; } = Array.AsReadOnly(new[]
    {
        "Stream chunk gravity start", "Stream chunk gravity end", "Stream chunk max size",
        "Stream chunk start size", "Stream chunk end size", "Stream chunk start size variation",
        "Stream chunk end size variation", "Stream chunk distance scalar", "Stream chunk distance sway scale",
        "Stream chunk distance sway velocity max", "Stream chunk speed", "Stream chunk deceleration",
        "Stream chunk velocity add scale", "Stream chunk duration", "Stream chunk duration scale max velocity",
        "Stream chunk duration velocity scalar", "Stream chunk size speed scale",
        "Stream chunk size age scale", "Stream chunk spawn fire interval start",
        "Stream chunk spawn fire interval end", "Stream chunk spawn fire min life fraction",
        "Stream chunk spawn fire max life fraction", "Stream chunk fire min life fraction",
        "Stream chunk fire min life fraction start", "Stream chunk fire min life fraction end",
        "Stream chunk drips min life fraction", "Stream chunk drips min life fraction start",
        "Stream chunk drips min life fraction end", "Stream chunk rotation range",
        "Stream size variation sin wave", "Stream size variation cos wave", "Stream drips chunk interval",
        "Stream drips chunk min fraction", "Stream drips chunk variation fraction",
        "Stream smoke chunk interval", "Stream smoke chunk min fraction",
        "Stream smoke chunk variation fraction", "Stream chunk cull distance size fraction",
        "Stream chunk cull min life", "Stream chunk cull max life", "Stream fuel size start",
        "Stream fuel size end", "Stream fuel length", "Stream fuel segments", "Stream fuel anim loop time",
        "Stream flame size start", "Stream flame size end", "Stream flame length", "Stream flame segments",
        "Stream flame anim loop time", "Stream primary light radius", "Stream primary light radius flutter",
        "Stream primary light R", "Stream primary light G", "Stream primary light B",
        "Stream primary light flutter R", "Stream primary light flutter G", "Stream primary light flutter B",
        "Fire life", "Fire life variation", "Fire speed scale", "Fire speed scale variation",
        "Fire velocity add Z", "Fire velocity add Z variation", "Fire velocity add sideways", "Fire gravity",
        "Fire gravity end", "Fire maximum rotation speed", "Fire friction", "Fire end size add",
        "Fire start size scale", "Fire end size scale", "Drips life", "Drips life variation",
        "Drips speed scale", "Drips speed scale variation", "Drips velocity add Z", "Drips velocity add Z variation",
        "Drips velocity add sideways", "Drips gravity", "Drips gravity end", "Drips maximum rotation speed",
        "Drips friction", "Drips end size add", "Drips start size scale", "Drips end size scale", "Smoke life",
        "Smoke life variation", "Smoke speed scale", "Smoke velocity add Z", "Smoke gravity",
        "Smoke gravity end", "Smoke max rotation", "Smoke maximum rotation speed", "Smoke friction",
        "Smoke end size add", "Smoke start size add", "Smoke origin size offset Z scale",
        "Smoke origin offset Z", "Smoke fadein", "Smoke fadeout", "Smoke max alpha", "Smoke brightness",
        "Smoke origin offset", "Collision speed scale", "Collision volume scale",
    });

    public static IReadOnlyList<string> MaterialSlots { get; } = Array.AsReadOnly(new[]
        { "Fire", "Smoke", "Heat", "Drips", "Fuel 1", "Fuel 2", "Flame 1", "Flame 2" });
    public static IReadOnlyList<string> SoundSlots { get; } = Array.AsReadOnly(new[]
        { "Off loop", "Ignite", "On loop", "Cooldown" });
}
