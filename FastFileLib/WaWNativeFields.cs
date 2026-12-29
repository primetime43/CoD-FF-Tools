using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

// The platform readers own child stream traversal. Decode the shared fixed fields only after that walk succeeds.
internal readonly ref partial struct WaWNativeFields(ReadOnlySpan<byte> data, bool pc)
{
    private readonly ReadOnlySpan<byte> zone = data;
    private uint Word(int p) => pc ? BinaryPrimitives.ReadUInt32LittleEndian(zone[p..]) : BinaryPrimitives.ReadUInt32BigEndian(zone[p..]);
    private ushort HalfWord(int p) => pc ? BinaryPrimitives.ReadUInt16LittleEndian(zone[p..]) : BinaryPrimitives.ReadUInt16BigEndian(zone[p..]);
    internal float Single(int p) => BitConverter.UInt32BitsToSingle(Word(p));
    internal Vector3 Vector(int p) => new(Single(p), Single(p + 4), Single(p + 8));
    private WaWEffectRange FxRange(int p) => new(Single(p), Single(p + 4));
    private WaWEffectAxes FxAxes(int p) => new(FxRange(p), FxRange(p + 8), FxRange(p + 16));

    internal WaWEffectElement Element(int element, int index, uint looping, uint oneShot, int visualSlots,
        int velocity, int appearance, WaWEffectTrail? trail, IReadOnlyList<WaWEffectReference> references)
    {
        var group = index < looping ? WaWEffectElementGroup.Looping :
            (uint)index < (ulong)looping + oneShot ? WaWEffectElementGroup.OneShot : WaWEffectElementGroup.Emission;
        return new WaWEffectElement(index, element, group, zone[element + 0xB4], zone[element + 0xB5],
            Word(element), new WaWEffectTimeRange((int)Word(element + 0x28), (int)Word(element + 0x2C)),
            new WaWEffectTimeRange((int)Word(element + 0x30), (int)Word(element + 0x34)),
            group == WaWEffectElementGroup.Looping ? (int)Word(element + 4) : null,
            group == WaWEffectElementGroup.Looping ? (int)Word(element + 8) : null, references)
        {
            LittleEndian = pc,
            VisualSlotCount = visualSlots,
            VelocityOffset = velocity,
            AppearanceOffset = appearance,
            VelocityCount = velocity < 0 ? 0 : zone[element + 0xB6] + 1,
            AppearanceCount = appearance < 0 ? 0 : zone[element + 0xB7] + 1,
            SpawnRange = FxRange(element + 0x0C), FadeIn = FxRange(element + 0x14), FadeOut = FxRange(element + 0x1C),
            CullRadius = Single(element + 0x24), Origin = FxAxes(element + 0x38),
            OffsetRadius = FxRange(element + 0x50), OffsetHeight = FxRange(element + 0x58),
            Angles = FxAxes(element + 0x60), AngularVelocity = FxAxes(element + 0x78),
            InitialRotation = FxRange(element + 0x90), Gravity = FxRange(element + 0x98),
            Reflection = FxRange(element + 0xA0),
            Atlas = new(zone[element + 0xA8], zone[element + 0xA9], zone[element + 0xAA], zone[element + 0xAB],
                zone[element + 0xAC], zone[element + 0xAD], HalfWord(element + 0xAE)),
            WindInfluence = Single(element + 0xB0),
            CollisionMin = Vector(element + 0xC4),
            CollisionMax = Vector(element + 0xD0),
            EmissionDistance = FxRange(element + 0xE8), EmissionVariance = FxRange(element + 0xF0),
            Trail = trail, SortOrder = zone[element + 0xFC], LightingFraction = zone[element + 0xFD],
            UseItemClip = zone[element + 0xFE],
            SpawnCount = group == WaWEffectElementGroup.OneShot ? (int)Word(element + 4) : 0,
            SpawnVariation = group == WaWEffectElementGroup.OneShot ? (int)Word(element + 8) : 0
        };
    }
}
