using System.Buffers.Binary;

namespace FastFileLib.Iw4;

public sealed class SoundList(string? name, WaWSoundAliasList aliases) : BaseAsset(XAssetType.Sound)
{
    public override string? GetDisplayName => NamePtr?.Result ?? name;
    internal ZonePointer<string>? NamePtr { get; init; }
    internal bool CheckedAllocations { get; set; }
    internal bool IsComplete => CheckedAllocations && !string.IsNullOrEmpty(GetDisplayName) &&
        Aliases.Aliases.Count == Aliases.DeclaredCount && Aliases.Aliases.All(a =>
            a.Iw4Details?.Strings[0].Result == GetDisplayName &&
            (a.FilePointer == 0 || a.File is { Type: 2, Iw4Stream: not null } ||
             a.File?.Loaded is { Name: not null } loaded && loaded.TableCount == loaded.Table.Count &&
             (loaded.DataSize == 0 || loaded.EmbeddedBytes == loaded.DataSize)));
    public WaWSoundAliasList Aliases { get; private set; } = aliases;

    internal void RefreshAliases()
    {
        Aliases = Aliases with { Aliases = Aliases.Aliases.Select(row =>
        {
            var detail = row.Iw4Details!;
            var fields = detail.Strings;
            return row with
            {
                Name = fields[0].Result ?? GetDisplayName, Subtitle = fields[1].Result,
                SecondaryAlias = fields[2].Result, ChainAlias = fields[3].Result, File = detail.File.Result
            };
        }).ToArray() };
    }
}

public sealed class LoadedAudio(WaWLoadedSound sound) : BaseAsset(XAssetType.LoadedSound)
{
    public override string? GetDisplayName => sound.Name;
    public WaWLoadedSound Sound => sound;
    internal ZonePointer<string>? NamePtr { get; init; }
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

public sealed class SoundCurve(ZonePointer<string> name, IReadOnlyList<System.Numerics.Vector2> knots)
    : BaseAsset(XAssetType.SndCurve)
{
    public ZonePointer<string> Name => name;
    public override string? GetDisplayName => Name.Result;
    public IReadOnlyList<System.Numerics.Vector2> Knots => knots;
}

public sealed record SoundAliasDetails(float VelocityMin, ZonePointer<string> MixerGroup,
    ZonePointer<SoundCurve> Curve, ZonePointer<SpeakerMap> Speakers)
{
    internal ZonePointer<string>[] Strings { get; init; } = [];
    internal ZonePointer<WaWSoundFile> File { get; init; } = new(0);
    internal ZonePointer<WaWLoadedSound>? Loaded { get; init; }
    internal ZonePointer<string>? LoadedName { get; init; }
}
public sealed record SpeakerMap(bool IsDefault, ZonePointer<string> Name, SpeakerLevel[][] Channels)
{
    public Mw2PcSpeakerRoute[][]? PcRoutes { get; init; }
}
public readonly record struct Mw2PcSpeakerRoute(uint Selector, float Gain);
public readonly record struct SpeakerLevel(int Speaker, int LevelCount, float First, float Second);

internal static class SoundReader
{
    private const uint Inline = uint.MaxValue;
    private const uint Insert = Inline - 1;

    public static BaseAsset Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        var namePointer = context.ReadPointer<string>("Sound list name");
        int aliases = context.ReadInt32();
        int count = context.ReadInt32();
        if (aliases != (count == 0 ? 0 : -1) || count < 0 || count > (context.Span.Length - context.Position) / 100)
            throw new InvalidDataException($"Invalid sound list at 0x{start:X}.");
        GenericReader.ResolveStringPointerNow(ref context, namePointer);
        string? name = namePointer.Result;
        int list = context.Position;
        context.Skip(count * 100);
        var rows = new WaWSoundAlias[count];
        for (int i = 0; i < count; i++)
        {
            int row = list + i * 100;
            var alias = context.Span.Slice(row, 100);
            var strings = new ZonePointer<string>[5];
            for (int p = 0; p < strings.Length; p++)
            {
                strings[p] = new((int)Word(alias, p * 4));
                context.Blocks?.LargeWalk?.Direct(row + p * 4, strings[p], p switch
                {
                    0 => "Alias name", 1 => "Subtitle", 2 => "Secondary alias", 3 => "Chain alias", _ => "Mixer group"
                });
                if (strings[p].Kind == PointerKind.Offset)
                    context.Blocks?.LargeWalk?.RecordUse(strings[p], context.Position);
                GenericReader.ResolveStringPointerNow(ref context, strings[p]);
            }
            var filePtr = new ZonePointer<WaWSoundFile>((int)Word(alias, 20));
            context.Blocks?.LargeWalk?.Track(row + 20, filePtr, "Sound file");
            ZonePointer<WaWLoadedSound>? loaded = null;
            ZonePointer<string>? loadedName = null;
            if (filePtr.Raw == -1) filePtr.SetResult(File(ref context, out loaded, out loadedName));
            var curve = new ZonePointer<SoundCurve>((int)Word(alias, 80));
            context.Blocks?.LargeWalk?.Track(row + 80, curve, "Sound curve");
            context.Blocks?.Allocations.BindAlias(curve);
            context.ResolveInlinePointerNow(curve, (ref ZoneReadContext pc, ZonePointer<SoundCurve> p) =>
                p.SetResult(Curve(ref pc)));
            var speakers = new ZonePointer<SpeakerMap>((int)Word(alias, 96));
            context.Blocks?.LargeWalk?.Track(row + 96, speakers, "Speaker map");
            context.ResolveInlinePointerNow(speakers, ReadSpeakers);
            rows[i] = new WaWSoundAlias(list + i * 100, strings[0].Result ?? name,
                Single(alias, 28), Single(alias, 32), Single(alias, 36), Single(alias, 40),
                Word(alias, 56), Word(alias, 20), filePtr.Result)
            {
                Sequence = Word(alias, 24), DistanceMin = Single(alias, 44), DistanceMax = Single(alias, 48),
                SlavePercentage = Single(alias, 60), Probability = Single(alias, 64),
                LfePercentage = Single(alias, 68), CenterPercentage = Single(alias, 72),
                StartDelay = Word(alias, 76), VolumeFalloffCurve = Word(alias, 80),
                EnvelopeMin = Single(alias, 84), EnvelopeMax = Single(alias, 88), EnvelopePercentage = Single(alias, 92),
                SpeakerMap = Word(alias, 96), NamePointer = Word(alias, 0),
                Subtitle = strings[1].Result, SecondaryAlias = strings[2].Result, ChainAlias = strings[3].Result,
                SubtitleSource = Source(strings[1]), SecondarySource = Source(strings[2]), ChainSource = Source(strings[3]),
                Iw4Details = new(Single(alias, 52), strings[4], curve, speakers) { Strings = strings, File = filePtr, Loaded = loaded, LoadedName = loadedName }
            };
        }
        return new SoundList(name, new((uint)count, (uint)aliases, rows)) { Offset = start, NamePtr = namePointer };
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    private static float Single(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadSingleBigEndian(data[offset..]);

    private static WaWSoundFile File(ref ZoneReadContext context, out ZonePointer<WaWLoadedSound>? link,
        out ZonePointer<string>? loadedName)
    {
        loadedName = null;
        link = null;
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
        link = new((int)pointer);
        context.Blocks?.LargeWalk?.Track(start + 4, link, "Loaded sound");
        var audio = pointer >= Insert ? Loaded(ref context) : null;
        loadedName = audio?.NamePtr;
        var loaded = audio?.Sound;
        link.SetResult(loaded);
        return new(1, null, loaded?.Name, loaded?.EmbeddedBytes)
        {
            Exists = file[1] != 0, LoadedSoundPointer = pointer, Loaded = loaded, EmbeddedOffset = loaded?.EmbeddedOffset
        };
    }

    public static LoadedAudio Loaded(ref ZoneReadContext context)
    {
        int start = context.Position;
        var namePtr = context.ReadPointer<string>("Loaded sound name");
        context.Skip(24);
        var sound = context.Span[start..];
        context.Blocks?.LargeWalk?.TrackPacked(start + 20, Word(sound, 20), "Seek table");
        context.Blocks?.LargeWalk?.TrackPacked(start + 24, Word(sound, 24), "Audio buffer");
        GenericReader.ResolveStringPointerNow(ref context, namePtr);
        string? name = namePtr.Result;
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
        }) { Offset = start, NamePtr = namePtr };
    }

    private static WaWMenuText Source(ZonePointer<string> p) =>
        new((uint)p.Raw, p.SourceOffset, p.HasSourceSpan ? p.SourceLength - 1 : 0);

    public static SoundCurve Curve(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        int count = context.ReadUInt16();
        context.Skip(2);
        if (count > 16) throw new InvalidDataException($"Invalid sound curve count at 0x{start:X}.");
        var knots = new System.Numerics.Vector2[count];
        for (int i = 0; i < count; i++) knots[i] = new(context.ReadFloat(), context.ReadFloat());
        context.Skip((16 - count) * 8);
        GenericReader.ResolveStringPointerNow(ref context, name);
        return new SoundCurve(name, knots) { Offset = start };
    }

    private static void ReadSpeakers(ref ZoneReadContext c, ZonePointer<SpeakerMap> pointer)
    {
        bool isDefault = c.ReadBool();
        c.Skip(3);
        var name = c.ReadPointer<string>();
        var channels = new SpeakerLevel[4][];
        for (int i = 0; i < channels.Length; i++)
        {
            int count = c.ReadInt32();
            if ((uint)count > 6) throw new InvalidDataException($"Invalid speaker count at 0x{c.Position - 4:X}.");
            var levels = new SpeakerLevel[count];
            for (int j = 0; j < count; j++)
            {
                int speaker = c.ReadInt32(), levelCount = c.ReadInt32();
                if ((uint)levelCount > 2) throw new InvalidDataException($"Invalid speaker levels at 0x{c.Position - 4:X}.");
                levels[j] = new(speaker, levelCount, c.ReadFloat(), c.ReadFloat());
            }
            channels[i] = levels;
            c.Skip((6 - count) * 16);
        }
        GenericReader.ResolveStringPointerNow(ref c, name);
        pointer.SetResult(new(isDefault, name, channels));
    }
}
