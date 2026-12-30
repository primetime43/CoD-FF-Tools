namespace FastFileLib.Iw4;

public readonly record struct XAnimNotify(ushort NameId, float Time);

public sealed class XAnimParts : BaseAsset
{
    public XAnimParts() : base(XAssetType.XAnim) { }
    public required ZonePointer<string> NamePtr { get; init; }
    public ushort FrameCount { get; init; }
    public byte Flags { get; init; }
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
            Frequency = Frequency, Streams = Streams, EmptyMotionStreams = TrackDataLength == 0
        };
    }
    public override string? GetDisplayName => NamePtr.Result;
}

internal static class XAnimReader
{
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
        context.Skip(11);
        byte bones = context.ReadByte();
        byte count = context.ReadByte();
        context.Skip(2);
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
        if (delta == -1)
        {
            int offset = context.Position;
            context.Skip(12);
            if (context.Span.Slice(offset, 12).ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"Unsupported XAnim delta tracks at 0x{offset:X}.");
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
                sampleInts, sampleInts + randomInts * 4, default, default, Iw4: true),
            BoneNameIds = boneIds, TrackDataOffset = tracks, TrackDataLength = context.Position - tracks,
            Offset = start, NamePtr = name, FrameCount = frames, Flags = flags,
            FrameRate = rate, Frequency = frequency, Notifications = notifications
        };
    }
}
