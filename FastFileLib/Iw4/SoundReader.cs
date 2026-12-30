using System.Buffers.Binary;

namespace FastFileLib.Iw4;

public sealed class SoundList(string? name, WaWSoundAliasList aliases) : BaseAsset(XAssetType.Sound)
{
    public override string? GetDisplayName => name;
    public WaWSoundAliasList Aliases => aliases;
}

public sealed class LoadedAudio(WaWLoadedSound sound) : BaseAsset(XAssetType.LoadedSound)
{
    public override string? GetDisplayName => sound.Name;
    public WaWLoadedSound Sound => sound;
}

public readonly record struct AudioStreamRange(uint Archive, uint Offset, uint Length)
{
    public byte[] Read(Stream archive)
    {
        if (!archive.CanSeek || !archive.CanRead || Length is < 4 or > 64 * 1024 * 1024 ||
            Offset + (long)Length > archive.Length)
            throw new InvalidDataException("Missing, truncated or oversized MW2 sound archive range.");
        archive.Position = Offset;
        var bytes = new byte[Length];
        archive.ReadExactly(bytes);
        return bytes;
    }
}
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
        var rows = new WaWSoundAlias[count];
        for (int i = 0; i < count; i++)
        {
            var alias = context.Span.Slice(list + i * 100, 100);
            var strings = new string?[5];
            for (int p = 0; p < strings.Length; p++)
                if (Word(alias, p * 4) == Inline) strings[p] = context.ReadCString();
            var file = Word(alias, 20) == Inline ? File(ref context) : null;
            rows[i] = new WaWSoundAlias(list + i * 100, strings[0] ?? name,
                Single(alias, 28), Single(alias, 32), Single(alias, 36), Single(alias, 40),
                Word(alias, 56), Word(alias, 20), file)
            {
                Sequence = Word(alias, 24), DistanceMin = Single(alias, 44), DistanceMax = Single(alias, 48),
                Probability = Single(alias, 64), Subtitle = strings[1], SecondaryAlias = strings[2],
                ChainAlias = strings[3], NamePointer = Word(alias, 0)
            };
            if (Word(alias, 80) >= Insert) Curve(ref context);
            if (Word(alias, 96) == Inline)
            {
                int speaker = context.Position;
                context.Skip(408);
                if (Word(context.Span, speaker + 4) == Inline) context.ReadCString();
            }
        }
        return new SoundList(name, new((uint)count, (uint)aliases, rows)) { Offset = start };
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    private static float Single(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadSingleBigEndian(data[offset..]);

    private static WaWSoundFile File(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(16);
        var file = context.Span[start..];
        if (file[0] == 2)
            return new(2, null, null, null)
            {
                Exists = file[1] != 0,
                Iw4Stream = new(Word(file, 4), Word(file, 8), Word(file, 12))
            };
        if (file[0] != 1) throw new InvalidDataException($"Unknown sound file kind at 0x{start:X}.");
        uint pointer = Word(file, 4);
        var loaded = pointer >= Insert ? Loaded(ref context).Sound : null;
        return new(1, null, loaded?.Name, loaded?.EmbeddedBytes)
        {
            Exists = file[1] != 0, LoadedSoundPointer = pointer, Loaded = loaded, EmbeddedOffset = loaded?.EmbeddedOffset
        };
    }

    public static LoadedAudio Loaded(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(28);
        var sound = context.Span[start..];
        string? name = Word(sound, 0) == Inline ? context.ReadCString() : null;
        int? tableOffset = null;
        uint[] table = [];
        if (Word(sound, 20) == Inline)
        {
            tableOffset = context.Position;
            uint entries = Word(sound, 16);
            if (entries > int.MaxValue / 4) throw new InvalidDataException("Invalid sound seek table length.");
            context.Skip((int)entries * 4);
            table = new uint[entries];
            for (int i = 0; i < table.Length; i++) table[i] = Word(context.Span, tableOffset.Value + i * 4);
        }
        uint length = Word(sound, 4);
        int? offset = null;
        if (Word(sound, 24) == Inline)
        {
            offset = context.Position;
            context.SkipPhysical(checked((int)length), 64);
        }
        return new LoadedAudio(new(name, Word(sound, 0), offset.HasValue ? length : null, offset)
        {
            HeaderOffset = start, DataSize = length, BufferPointer = Word(sound, 24),
            TablePointer = Word(sound, 20), TableCount = Word(sound, 16),
            TableOffset = tableOffset, Table = table,
            HeaderWords = [Word(sound, 8), Word(sound, 12)]
        }) { Offset = start };
    }

    public static BaseAsset Curve(ref ZoneReadContext context)
    {
        int start = context.Position;
        context.Skip(136);
        string? name = Word(context.Span, start) == Inline ? context.ReadCString() : null;
        return new NamedAsset(XAssetType.SndCurve, name) { Offset = start };
    }
}
