namespace FastFileLib.Iw4;

public readonly record struct XAnimNotify(ushort NameId, float Time);

// The delta union has one translation and two possible rotation representations.
// Offsets refer to the serialized samples, never to packed block addresses.
public sealed record XAnimDeltaTrack(int Header, int IndexOffset, int ValuesOffset, int Count, int BytesPerKey)
{
    internal WaWXAnimRootStream Stream => new(Header, IndexOffset, ValuesOffset, Count,
        BytesPerKey is 3 or 6 or 12 ? BytesPerKey / 3 : BytesPerKey);
}

public sealed class XAnimParts : BaseAsset
{
    public XAnimParts() : base(XAssetType.XAnim) { }
    public required ZonePointer<string> NamePtr { get; init; }
    public ushort FrameCount { get; init; }
    public byte Flags { get; init; }
    internal bool HasDelta { get; init; }
    public byte[] TrackGroups { get; init; } = [];
    public byte AssetType { get; init; }
    public byte DefaultFlag { get; init; }
    public XAnimDeltaTrack? RootTranslation { get; init; }
    public XAnimDeltaTrack? RootRotation2 { get; init; }
    public XAnimDeltaTrack? RootRotation4 { get; init; }
    public float FrameRate { get; init; }
    public float Frequency { get; init; }
    public required ushort[] BoneNameIds { get; init; }
    public int TrackDataOffset { get; init; }
    public int TrackDataLength { get; init; }
    public required XAnimNotify[] Notifications { get; init; }
    internal WaWXAnimStreams Streams { get; init; }
    public WaWXAnim Preview(IReadOnlyList<string?> scriptStrings)
    {
        string? Resolve(ushort id) => id < scriptStrings.Count ? scriptStrings[id] : null;
        return new WaWXAnim(FrameCount, FrameRate, (Flags & 1) != 0, (Flags & 2) != 0,
            (byte)BoneNameIds.Length, (byte)Notifications.Length,
            BoneNameIds.Select(id => new WaWXAnimBone(id, Resolve(id))).ToArray(),
            Notifications.Select(n => new WaWXAnimNotify(n.NameId, n.Time, Resolve(n.NameId))).ToArray())
        {
            Frequency = Frequency, Streams = Streams, EmptyMotionStreams = TrackDataLength == 0 && RootTranslation == null && RootRotation2 == null && RootRotation4 == null
        };
    }
    public override string? GetDisplayName => NamePtr.Result;
}

internal static class XAnimReader
{
    // The stream offsets are serialized back-to-back. Apply alignment only
    // to nonempty LARGE arrays. An empty delta still has three pointer words.
    // Callers reject nonempty delta tracks before replay.
    internal static long LargeEnd(XAnimParts clip, long block)
    {
        void Add(int bytes, int alignment)
        {
            if (bytes > 0) block = ((block + alignment - 1) & -alignment) + bytes;
        }
        var s = clip.Streams;
        Add(clip.BoneNameIds.Length * 2, 2);
        Add(clip.Notifications.Length * 8, 4);
        if (clip.HasDelta) Add(12, 4);
        Add(s.Shorts - s.Bytes, 1);
        Add(s.Ints - s.Shorts, 2);
        Add(s.RandomShorts - s.Ints, 4);
        Add(s.RandomBytes - s.RandomShorts, 2);
        Add(s.RandomInts - s.RandomBytes, 1);
        Add(s.Indices - s.RandomInts, 4);
        Add(clip.TrackDataOffset + clip.TrackDataLength - s.Indices, clip.FrameCount < 256 ? 1 : 2);
        return block;
    }

    public static bool Supports(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x58)
            throw new InvalidDataException("Truncated XAnim root.");
        return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data[0x54..]) is 0 or -1;
    }

    public static XAnimParts Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        int bytes = context.ReadUInt16(), shorts = context.ReadUInt16(), ints = context.ReadUInt16();
        int randomBytes = context.ReadUInt16(), randomInts = context.ReadUInt16();
        ushort frames = context.ReadUInt16();
        byte flags = context.ReadByte();
        byte[] groups = context.ReadBytes(11);
        byte bones = context.ReadByte();
        byte count = context.ReadByte();
        byte assetType = context.ReadByte(), defaultFlag = context.ReadByte();
        int randomShorts = context.ReadInt32(), indices = context.ReadInt32();
        float rate = context.ReadFloat();
        float frequency = context.ReadFloat();
        ReadOnlySpan<int> lengths = [bones, bytes, shorts, ints, randomShorts, randomBytes, randomInts, indices];
        foreach (int length in lengths)
        {
            int pointer = context.ReadInt32();
            if (length < 0 || pointer != (length == 0 ? 0 : -1))
                throw new InvalidDataException($"Invalid XAnim array at 0x{context.Position - 4:X}, count {length}, pointer {pointer:X}.");
        }
        int notify = context.ReadInt32();
        int delta = context.ReadInt32();
        if (notify != (count == 0 ? 0 : -1))
            throw new InvalidDataException($"Invalid XAnim notify pointer at 0x{start + 0x50:X}.");

        GenericReader.ResolveStringPointerNow(ref context, name);
        var boneIds = new ushort[bones];
        for (int i = 0; i < bones; i++) boneIds[i] = context.ReadUInt16();
        if (count > (context.Span.Length - context.Position) / 8)
            throw new InvalidDataException($"Truncated XAnim notifications at 0x{context.Position:X}.");
        var notifications = new XAnimNotify[count];
        for (int i = 0; i < count; i++)
        {
            ushort id = context.ReadUInt16();
            context.Skip(2);
            notifications[i] = new XAnimNotify(id, context.ReadFloat());
        }
        XAnimDeltaTrack? move = null, turn2 = null, turn4 = null;
        if (delta == -1)
        {
            int translation = context.ReadInt32(), planar = context.ReadInt32(), rotation = context.ReadInt32();
            move = ReadDelta(ref context, translation, frames, 0);
            turn2 = ReadDelta(ref context, planar, frames, 2);
            turn4 = ReadDelta(ref context, rotation, frames, 4);
        }
        int tracks = context.Position;
        context.Skip(checked(bytes + shorts * 2 + ints * 4 + randomShorts * 2 + randomBytes +
            randomInts * 4 + indices * (frames < 256 ? 1 : 2)));
        int shortStart = tracks + bytes, intStart = shortStart + shorts * 2;
        int sampleShorts = intStart + ints * 4, sampleBytes = sampleShorts + randomShorts * 2;
        int sampleInts = sampleBytes + randomBytes;
        return new XAnimParts
        {
            Streams = new(start, tracks, shortStart, intStart, sampleShorts, sampleBytes,
                sampleInts, sampleInts + randomInts * 4, move?.Stream ?? default,
                (turn4 ?? turn2)?.Stream ?? default, Iw4: true),
            TrackGroups = groups, AssetType = assetType, DefaultFlag = defaultFlag,
            HasDelta = delta == -1, RootTranslation = move, RootRotation2 = turn2, RootRotation4 = turn4,
            BoneNameIds = boneIds, TrackDataOffset = tracks, TrackDataLength = context.Position - tracks,
            Offset = start, NamePtr = name, FrameCount = frames, Flags = flags,
            FrameRate = rate, Frequency = frequency, Notifications = notifications
        };
    }

    // Inferred from the IW4 delta union. No non-empty PS3 sample yet.
    private static XAnimDeltaTrack? ReadDelta(ref ZoneReadContext c, int pointer, ushort frames, int components)
    {
        if (pointer == 0) return null;
        if (pointer != -1)
            throw new InvalidDataException($"Unsupported XAnim delta pointer 0x{pointer:X8}.");
        int size = c.ReadUInt16();
        byte small = c.ReadByte();
        c.Skip(1);
        int header = c.Position;
        int stride = components == 0 ? (size == 0 ? 12 : small == 0 ? 6 : 3) : components * 2;
        if (size == 0)
        {
            c.Skip(stride);
            return new(header, 0, header, 1, stride);
        }
        if (size > frames || components == 0 && small > 1)
            throw new InvalidDataException($"Invalid XAnim delta header at 0x{header - 4:X}.");
        if (components == 0) c.Skip(24);
        if (c.ReadInt32() != -1)
            throw new InvalidDataException($"Unsupported XAnim delta samples at 0x{c.Position - 4:X}.");
        int indices = c.Position, previous = -1;
        for (int i = 0; i <= size; i++)
        {
            int frame = frames < 256 ? c.ReadByte() : c.ReadUInt16();
            if (frame <= previous || frame > frames)
                throw new InvalidDataException($"Invalid XAnim delta frame {frame} at key {i}.");
            previous = frame;
        }
        int values = c.Position;
        c.Skip((size + 1) * stride);
        return new(header, indices, values, size + 1, stride);
    }
}
