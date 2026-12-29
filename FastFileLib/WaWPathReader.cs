using System.Buffers.Binary;

namespace FastFileLib;

/// <summary>Decodes verified node and link ranges without advancing a platform's stream cursors.</summary>
internal readonly ref struct WaWPathReader(ReadOnlySpan<byte> data, bool littleEndian)
{
    private readonly ReadOnlySpan<byte> _zone = data;

    public ushort HalfWord(int p) => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(_zone[p..])
        : BinaryPrimitives.ReadUInt16BigEndian(_zone[p..]);

    private uint Word(int p) => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(_zone[p..])
        : BinaryPrimitives.ReadUInt32BigEndian(_zone[p..]);

    public float Single(int p) => BitConverter.UInt32BitsToSingle(Word(p));

    public bool IsValidLink(int offset, uint nodeCount) =>
        HalfWord(offset + 4) < nodeCount && Single(offset) is >= 0 and <= float.MaxValue;

    public WaWNavigationNode ReadNode(int node, int firstLink, uint nodeCount)
    {
        const int linkSize = 12;
        int count = HalfWord(node + 0x3E);
        var links = new List<WaWNavigationLink>(firstLink >= 0 ? count : 0);
        if (firstLink >= 0)
            for (int link = firstLink; link < firstLink + count * linkSize; link += linkSize)
            {
                if (IsValidLink(link, nodeCount))
                    links.Add(new WaWNavigationLink(HalfWord(link + 4), Single(link), _zone[link + 7] != 0)
                    {
                        Offset = link, DisconnectCount = _zone[link + 6], BadPlaceCounts = Word(link + 8)
                    });
            }
        return new WaWNavigationNode(WaWCollisionMap.ReadVector(_zone[(node + 0x14)..], littleEndian), Word(node), links.AsReadOnly())
        {
            SpawnFlags = HalfWord(node + 4), TargetName = HalfWord(node + 6), LinkName = HalfWord(node + 8),
            Noteworthy = HalfWord(node + 10), Target = HalfWord(node + 12), AnimationScript = HalfWord(node + 14),
            AnimationFunction = (int)Word(node + 16), Angle = Single(node + 0x20),
            Forward = new(Single(node + 0x24), Single(node + 0x28)), Radius = Single(node + 0x2C),
            MinUseDistanceSquared = Single(node + 0x30), OverlapFirst = (short)HalfWord(node + 0x34),
            OverlapSecond = (short)HalfWord(node + 0x36), ChainId = (short)HalfWord(node + 0x38),
            ChainDepth = (short)HalfWord(node + 0x3A), ChainParent = (short)HalfWord(node + 0x3C),
            DeclaredLinks = (ushort)count,
            State = new(Word(node + 0x44), (int)Word(node + 0x48), (int)Word(node + 0x4C),
                (int)Word(node + 0x50), (int)Word(node + 0x54), (int)Word(node + 0x58),
                (short)HalfWord(node + 0x5C), (short)HalfWord(node + 0x5E), (short)HalfWord(node + 0x60),
                (short)HalfWord(node + 0x62), (int)Word(node + 0x64), Word(node + 0x68), Word(node + 0x6C),
                Word(node + 0x70), Single(node + 0x74), Single(node + 0x78), Single(node + 0x7C))
        };
    }
}
