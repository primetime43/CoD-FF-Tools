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
    public required XAnimNotify[] Notifications { get; init; }
    public override string? GetDisplayName => NamePtr.Result;
}

internal static class XAnimReader
{
    // PS3 code_post_gfx_mp: only the name and notify array have payloads.
    public static bool Supports(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x58)
            throw new InvalidDataException("Truncated XAnim root.");
        return !data[4..0x0E].ContainsAnyExcept((byte)0)    // data counts
            && !data[0x11..0x1D].ContainsAnyExcept((byte)0) // bone counts
            && !data[0x20..0x28].ContainsAnyExcept((byte)0) // random shorts and indices
            && !data[0x30..0x50].ContainsAnyExcept((byte)0) // track pointers
            && !data[0x54..0x58].ContainsAnyExcept((byte)0); // delta
    }

    public static XAnimParts Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        context.Skip(10);
        ushort frames = context.ReadUInt16();
        byte flags = context.ReadByte();
        context.Skip(12);
        byte count = context.ReadByte();
        context.Skip(10);
        float rate = context.ReadFloat();
        float frequency = context.ReadFloat();
        context.Skip(32);
        int notify = context.ReadInt32();
        context.Skip(4);
        if (notify != (count == 0 ? 0 : -1))
            throw new InvalidDataException($"Invalid XAnim notify pointer at 0x{start + 0x50:X}.");

        GenericReader.ResolveStringPointerNow(ref context, name);
        if (count > (context.Span.Length - context.Position) / 8)
            throw new InvalidDataException($"Truncated XAnim notifications at 0x{context.Position:X}.");
        var notifications = new XAnimNotify[count];
        for (int i = 0; i < count; i++)
        {
            ushort id = context.ReadUInt16();
            context.Skip(2);
            notifications[i] = new XAnimNotify(id, context.ReadFloat());
        }
        return new XAnimParts
        {
            Offset = start, NamePtr = name, FrameCount = frames, Flags = flags,
            FrameRate = rate, Frequency = frequency, Notifications = notifications
        };
    }
}
