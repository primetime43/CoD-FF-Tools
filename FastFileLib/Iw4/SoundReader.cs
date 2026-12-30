using System.Buffers.Binary;

namespace FastFileLib.Iw4;

// PS3 sound alias lists. These readers establish byte ranges only. Streamed audio
// lives outside the zone and a shared name cannot be reconstructed from its offset alone.
internal static class SoundReader
{
    private const uint Inline = uint.MaxValue;
    private const uint Insert = Inline - 1;

    public static BaseAsset Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        uint namePointer = (uint)context.ReadInt32();
        int aliases = context.ReadInt32();
        int count = context.ReadInt32();
        if (aliases != (count == 0 ? 0 : -1) || count < 0 || count > context.Span.Length / 100)
            throw new InvalidDataException($"Invalid sound list at 0x{start:X}.");
        string? name = namePointer == Inline ? context.ReadCString() : null;
        int list = context.Position;
        context.Skip(count * 100);
        for (int i = 0; i < count; i++)
        {
            var alias = context.Span.Slice(list + i * 100, 100);
            for (int p = 0; p < 20; p += 4)
                if (Word(alias, p) == Inline) context.ReadCString();
            if (Word(alias, 20) == Inline) File(ref context);
            if (Word(alias, 80) >= Insert) Curve(ref context);
            if (Word(alias, 96) == Inline)
            {
                int speaker = context.Position;
                context.Skip(408);
                if (Word(context.Span, speaker + 4) == Inline) context.ReadCString();
            }
        }
        return new NamedAsset(XAssetType.Sound, name) { Offset = start };
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    private static void File(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(16);
        var file = context.Span[start..];
        if (file[0] == 2) return; // Streamed
        if (file[0] != 1) throw new InvalidDataException($"Unknown sound file kind at 0x{start:X}.");
        if (Word(file, 4) >= Insert) Loaded(ref context);
    }

    public static BaseAsset Loaded(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(28);
        var sound = context.Span[start..];
        string? name = Word(sound, 0) == Inline ? context.ReadCString() : null;
        if (Word(sound, 20) == Inline)
        {
            uint entries = Word(sound, 16);
            if (entries > int.MaxValue / 4) throw new InvalidDataException("Invalid sound seek table length.");
            context.Skip((int)entries * 4);
        }
        if (Word(sound, 24) == Inline) context.SkipPhysical(checked((int)Word(sound, 4)), 64);
        return new NamedAsset(XAssetType.LoadedSound, name) { Offset = start };
    }

    public static BaseAsset Curve(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(136);
        string? name = Word(context.Span, start) == Inline ? context.ReadCString() : null;
        return new NamedAsset(XAssetType.SndCurve, name) { Offset = start };
    }
}
