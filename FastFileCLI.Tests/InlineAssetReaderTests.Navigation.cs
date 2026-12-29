using System.Buffers.Binary;
using FastFileLib;
using FastFileLib.GameDefinitions;
using Xunit;

namespace FastFileCLI.Tests;

public partial class InlineAssetReaderTests
{
    [Theory]
    [InlineData(true, CoD5AssetTypePC.game_map_sp)]
    [InlineData(true, CoD5AssetTypePC.game_map_mp)]
    [InlineData(false, CoD5AssetTypePC.game_map_sp)]
    [InlineData(false, CoD5AssetTypePC.game_map_mp)]
    public void NativeNavigationPreservesDirectedLinksTreesAndOtherAssets(bool pc, CoD5AssetTypePC type)
    {
        using var dir = new TempDir();
        var platform = pc ? Platform.PC : Platform.Wii;
        const int nodes = 48, links = nodes + 3 * 128, chains = links + 36, visibility = chains + 12, root = visibility + 1;
        byte[] body = new byte[root + 32 + 2];
        void Put(int p, uint value) => Word(body, p, value, pc);
        void Half(int p, ushort value)
        {
            if (pc) BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(p), value);
            else BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(p), value);
        }
        foreach (int p in new[] { 0, 8, 12, 20, 24, 32, 40, nodes + 64, nodes + 128 + 64, root + 8, root + 16, root + 28 })
            Put(p, Inline);
        Put(4, 3);
        Put(28, 1);
        Put(36, 1);
        "map\0"u8.CopyTo(body.AsSpan(44));
        Half(nodes + 6, 0x1234);
        Put(nodes + 20, BitConverter.SingleToUInt32Bits(-7.5f));
        Half(nodes + 62, 2);
        Half(nodes + 128 + 62, 1);
        Put(links, BitConverter.SingleToUInt32Bits(80));
        Half(links + 4, 1);
        Half(links + 16, 2);
        body[links + 19] = 1;
        Half(chains + 4, 2);
        Half(chains + 8, 1);
        body[visibility] = 0x35;
        Put(root + 12, 0x80000101);
        Put(root + 24, 1);
        Half(root + 32, 2);
        var (source, pool) = BuildPair(body, (uint)type, GameVersion.WaW, pc, !pc, false);
        Word(source, 0, (uint)(source.Length - pool + 16), pc);
        var path = dir.Write("paths.zone", source);
        WaWNavigationGraph Read(byte[] bytes) =>
            Assert.Single(ZoneAssetCatalog.ReadWaWInlinePreviews(bytes, platform)).Navigation!;
        var graph = Read(source);
        Assert.True(graph.CanEditLinks);
        Assert.Equal(-7.5f, graph.Nodes[0].Origin.X);
        Assert.Equal(0x1234, graph.Nodes[0].TargetName);
        Assert.Equal(80, graph.Nodes[0].Links[0].Distance);
        Assert.True(graph.HasReturnLink(0, graph.Nodes[0].Links[0]));
        Assert.Equal(1, graph.Data!.Tree[0].LeftIndex);
        Assert.Null(graph.Data.Tree[0].RightIndex);
        Assert.Equal(2, Assert.Single(graph.Data.Tree[1].NodeIndices));
        void Save(byte[] zone, params WaWFixedNavigationEdit[] edits) =>
            WaWFixedLayoutSave.Save(zone, platform, path, null, new Dictionary<int, byte[]>(),
                new Dictionary<int, string>(), [], navigation: edits);
        var remove = new Dictionary<(int, int), bool> { [(0, 1)] = true, [(1, 0)] = true };
        var request = new WaWFixedNavigationEdit(pool, graph, remove);
        Assert.Throws<InvalidDataException>(() => Save(source, request, request));
        Assert.Throws<InvalidDataException>(() => Save(source, new WaWFixedNavigationEdit(pool + 8, graph, remove)));
        Assert.Throws<InvalidDataException>(() => Save(source, new WaWFixedNavigationEdit(pool, graph,
            new Dictionary<(int, int), bool> { [(3, 0)] = true })));
        Assert.Equal(source, File.ReadAllBytes(path));

        Save(source, request);
        var saved = File.ReadAllBytes(path);
        var changed = Read(saved);
        Assert.False(changed.HasReturnLink(0, changed.Nodes[0].Links[0]));
        Assert.True(changed.Nodes[0].Links[1].IsRemoved);
        Assert.True(changed.Nodes[0].Links[1].IsNegotiation);
        Assert.True(changed.Nodes[1].Links[0].IsRemoved);
        Assert.Equal(0, changed.Nodes[1].DeclaredLinks);
        Assert.Equal(25u, changed.Data!.VisibilityByteCount);
        Assert.Equal(0x35, Assert.Single(changed.Data.Visibility.ToArray()));
        Assert.Equal(graph.Data.ChainForNode, changed.Data.ChainForNode);
        Assert.Equal(graph.Data.NodeForChain, changed.Data.NodeForChain);
        int header = pool + 16;
        Assert.Equal(source[(header + root)..], saved[(header + root)..]);
        Assert.Throws<InvalidDataException>(() => Save(saved, request));
        Assert.Equal(saved, File.ReadAllBytes(path));
        var bad = saved.ToArray();
        bad[header + root - 1] = 0;
        Assert.False(Read(bad).CanEditLinks);
        Assert.Throws<InvalidDataException>(() => Save(bad, request));
        bad = source.ToArray();
        Word(bad, header + links, BitConverter.SingleToUInt32Bits(float.NaN), pc);
        Assert.False(Read(bad).CanEditLinks);
        bad = source.ToArray();
        Word(bad, header + links + 20, 42, pc);
        Assert.Throws<InvalidDataException>(() => Save(bad, new WaWFixedNavigationEdit(pool, Read(bad), remove)));
        Assert.Equal(saved, File.ReadAllBytes(path));

        // Removing the last active link still leaves a restorable graph after reopening.
        Save(saved, new WaWFixedNavigationEdit(pool, changed, new Dictionary<(int, int), bool> { [(0, 0)] = true }));
        var empty = File.ReadAllBytes(path);
        var allRemoved = Read(empty);
        Assert.All(allRemoved.Nodes, n => Assert.Equal(0, n.DeclaredLinks));
        remove[(0, 0)] = true;
        Save(empty, new WaWFixedNavigationEdit(pool, allRemoved, remove.Keys.ToDictionary(k => k, _ => false)));
        Assert.Equal(source, File.ReadAllBytes(path));
    }
}
