namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    private WaWNavigationGraph? PreviewNavigation { get; set; }
    internal bool HasNavigationLinks { get; private set; }

    private string GameWorld()
    {
        int h = Temporary(0x2C);
        string name = WorldName(h);
        uint count = Word(h + 4);
        int nodes = InlineArray(h + 8, count, 128);
        int linksStart = _cursor;
        int visibleBytes = count <= ushort.MaxValue ? (int)(((long)count * (count - 1L) + 7) / 8) : -1;
        bool editable = count is > 1 and <= ushort.MaxValue && Word(h + 32) == Inline && Word(h + 28) >= visibleBytes;
        // A previously edited file needs the merged link order to validate its restore records.
        bool decode = collectPreviews || editable && Word(h + 28) > visibleBytes;
        var paths = decode ? new WaWNavigationNode[count] : [];
        var reader = new WaWPathReader(data, pc);
        for (int node = nodes; node >= 0 && node < linksStart; node += 128)
        {
            int n = Half(node + 62);
            int links = InlineArray(node + 64, n, 12);
            if (decode)
            {
                var path = reader.ReadNode(node, links, count);
                paths[(node - nodes) / 128] = path;
                editable &= path.Links.Count == n;
            }
            else if (editable)
            {
                for (int i = 0; i < n; i++)
                {
                    int p = links + i * 12;
                    editable &= reader.IsValidLink(p, count);
                }
            }
        }

        // +12 is a runtime allocation. Chains and visibility are serialized.
        int linksEnd = _cursor;
        int chains = InlineArray(h + 20, count, 2, alignment: 2);
        int reverse = InlineArray(h + 24, count, 2, alignment: 2);
        int visibility = InlineArray(h + 32, Word(h + 28), 1, alignment: 1);
        if (editable && (linksEnd > linksStart || _cursor > visibility + visibleBytes))
        {
            var layout = new WaWNavigationLayout(h, nodes, linksStart, linksEnd, visibility, visibleBytes, _cursor, pc);
            var graph = decode ? WaWNavigationLinkEditor.ReadGraph(data, paths, layout) : null;
            HasNavigationLinks = !decode || graph != null;
            if (collectPreviews) PreviewNavigation = graph;
        }
        var tree = collectPreviews ? new List<WaWPathTreeNode>() : null;
        GameWorldTree(h, tree);
        if (collectPreviews)
        {
            PreviewNavigation ??= new WaWNavigationGraph(paths);
            int length = PreviewNavigation.Layout?.VisibleBytes ?? (int)Word(h + 28);
            PreviewNavigation.Data = new(count, Word(h + 16), PathIndices(chains, count), PathIndices(reverse, count),
                Word(h + 28), visibility < 0 ? default : data.AsMemory(visibility, length), Word(h + 36), tree!.AsReadOnly());
        }
        return name;
    }

    private IReadOnlyList<ushort> PathIndices(int offset, uint count)
    {
        if (offset < 0) return [];
        var indices = new ushort[count];
        for (int i = 0; i < indices.Length; i++) indices[i] = Half(offset + i * 2);
        return Array.AsReadOnly(indices);
    }

    private void GameWorldTree(int h, List<WaWPathTreeNode>? tree)
    {
        int roots = InlineArray(h + 40, Word(h + 36), 16, kind: "path tree");
        int rootsEnd = _cursor;
        var children = new Stack<(int Parent, bool Right)>();
        for (int root = roots; root >= 0 && root < rootsEnd; root += 16)
        {
            int node = root;
            while (true)
            {
                int axis = (int)Word(node);
                int indices = -1;
                if (axis < 0)
                    indices = InlineArray(node + 12, Word(node + 8), 2, alignment: 2);
                else
                {
                    Require(axis <= 2);
                    // Inline children are serialized left first. Keep packed addresses as supplied.
                    for (int i = 12; i >= 8; i -= 4)
                    {
                        Block?.ArrayPointer(node + i, "path tree", 1, 16);
                        uint child = Word(node + i);
                        if (child == Inline) children.Push((tree?.Count ?? 0, i == 12));
                        else Require(child == 0 || IsSharedPointer(child));
                    }
                }
                tree?.Add(new(node, (root - roots) / 16, axis, BitConverter.UInt32BitsToSingle(Word(node + 4)),
                    Word(node + 8), Word(node + 12), PathIndices(indices, Word(node + 8))));
                if (!children.TryPop(out var next)) break;
                if (tree != null)
                {
                    if (next.Right) tree[next.Parent].RightIndex = tree.Count;
                    else tree[next.Parent].LeftIndex = tree.Count;
                }
                node = Take(1, 16, kind: "path tree");
            }
        }
    }

    private readonly Dictionary<uint, string> _worldNames = [];
    private readonly Dictionary<uint, (int Offset, uint Count)> _worldPlanes = [];

    private string WorldName(int h)
    {
        string name = Name(h, allowShared: true);
        return name.Length == 0 ? _worldNames.GetValueOrDefault(Word(h), "") : name;
    }

    internal Dictionary<uint, WaWModel> ModelSlots { get; } = [];
    internal WaWGraphicsWorld? PreviewWorld { get; private set; }

    private const int WiiWorldSurfaceSize = 96;
    private readonly List<(int Table, WaWWiiDraw?[] Draws)> _worldArrays = [];

    private string GraphicsWorld()
    {
        int h = Temporary(wii ? 0x3DC : 0x320);
        string name = Name(h, allowShared: true);
        string baseName = ReadText(h + 4);
        int indices = InlineArray(h + 0x14, Word(h + 0x10), 2, alignment: 2);
        var groups = wii ? WiiWorldGroups(h) : [];
        int sky = h + (wii ? 0x68 : 0x20);
        InlineArray(sky + 4, Word(sky), 4);
        if (Pointer(sky + 8, "image", asset: true) >= Insert) Image();
        ReadText(sky + 16);

        int sun = h + (wii ? 0x120 : 0xD8);
        Block?.InlineOnly(sun);
        if (Word(sun) == Inline)
        {
            int light = Take(64);
            if (Pointer(light + 60, "lightdef", asset: true) >= Insert)
            {
                Require(wii);
                WiiLight();
            }
        }
        uint lights = Word(sun + 20);
        if (pc)
        {
            int probes = InlineArray(h + 0xF8, Word(h + 0xF4), 16);
            int end = _cursor;
            for (int probe = probes; probe >= 0 && probe < end; probe += 16)
                if (Pointer(probe + 12, "image", asset: true) >= Insert) Image();
        }
        int visibility = h + (wii ? 0x144 : 0x108);
        InlineArray(visibility - 4, Word(visibility - 8), 32);
        int planes = InlineArray(visibility + 4, Word(h + 8), 20, shared: true, kind: "plane");
        InlineArray(visibility + 8, Word(h + 12), 2);
        WorldCells(visibility + 20, Word(visibility), 0);
        int maps = InlineArray(visibility + 28, Word(visibility + 24), wii ? 4 : 8);
        int mapsEnd = _cursor;
        for (int field = maps; field >= 0 && field < mapsEnd; field += 4)
            if (Pointer(field, "image", asset: true) >= Insert) Image();

        if (wii)
        {
            Block?.InlineOnly(h + 0x1A4);
            if (Word(h + 0x1A4) == Inline)
            {
                int grid = Take(56);
                InlineArray(grid + 4, Word(grid), 32);
                InlineArray(grid + 12, Word(grid + 8), 8);
                InlineArray(grid + 20, Word(grid + 16), 12);
                InlineArray(grid + 28, Word(grid + 24), 4);
                InlineArray(grid + 36, Word(grid + 32), 40);
                InlineArray(grid + 44, Word(grid + 40), 4);
            }
        }
        else
        {
            int grid = h + 0x128;
            if (Word(grid + 28) != 0)
            {
                Require(Word(grid + 20) <= 2);
                int axis = grid + 8 + (int)Word(grid + 20) * 2;
                InlineArray(grid + 28, Half(axis + 6) - Half(axis) + 1, 2, alignment: 2);
            }
            InlineArray(grid + 36, Word(grid + 32), 1, alignment: 1);
            InlineArray(grid + 44, Word(grid + 40), 4);
            InlineArray(grid + 52, Word(grid + 48), 168);
        }

        int models = h + (wii ? 0x1A8 : 0x168);
        int brushes = InlineArray(models + 4, Word(models), 56);
        int materials = InlineArray(models + 40, Word(models + 36), 8);
        int materialsEnd = _cursor;
        for (int m = materials; m >= 0 && m < materialsEnd; m += 8)
            if (Pointer(m, "material", asset: true) >= Insert) Material();
        int positions = -1;
        if (pc)
        {
            positions = InlineArray(h + 0x38, Word(h + 0x34), 44);
            InlineArray(h + 0x44, Word(h + 0x40), 1);
        }
        if (Pointer(models + 48, "material", asset: true) >= Insert) Material();
        if (Pointer(models + 52, "material", asset: true) >= Insert) Material();
        if (pc && Pointer(h + 0x234, "image", asset: true) >= Insert) Image();

        int draw = h + (wii ? 0x288 : 0x25C);
        if (pc && Word(draw - 8) != 0)
        {
            int shadows = InlineArray(draw - 8, lights, 12);
            int end = _cursor;
            for (int s = shadows; s < end; s += 12)
            {
                InlineArray(s + 4, Half(s), 2);
                InlineArray(s + 8, Half(s + 2), 2);
            }
        }
        if (Word(draw - 4) != 0)
        {
            int regions = InlineArray(draw - 4, lights, 8);
            int end = _cursor;
            for (int r = regions; r < end; r += 8)
            {
                int hulls = InlineArray(r + 4, Word(r), 80);
                int hullEnd = _cursor;
                for (int hull = hulls; hull >= 0 && hull < hullEnd; hull += 80)
                    InlineArray(hull + 76, Word(hull + 72), 20);
            }
        }
        InlineArray(draw + 68, Word(draw + 4), 2);
        int bounds = InlineArray(draw + 72, Word(draw), 28);
        int stride = wii ? WiiWorldSurfaceSize : 52, materialOffset = wii ? 44 : 20;
        int surfaces = InlineArray(draw + 76, Word(h + 24), stride);
        int surfacesEnd = _cursor;
        int total = (int)Word(h + 24);
        uint first = brushes >= 0 && Word(models) > 0 ? Word(brushes + 52) : 0;
        uint count = brushes >= 0 && Word(models) > 0 ? Word(brushes + 48) : (uint)total;
        Require(first <= total && count <= total - first);
        var records = collectPreviews ? new WaWWorldSurface[total] : null;
        var draws = wii && collectPreviews ? new WaWWiiDraw?[total] : null;
        for (int s = surfaces; s >= 0 && s < surfacesEnd; s += stride)
        {
            int i = (s - surfaces) / stride;
            uint material = Pointer(s + materialOffset, "material", asset: true);
            var binding = MaterialBinding(material);
            if (wii)
            {
                var batch = WiiSurfaceStreams(s + 16, out _, world: true);
                if (draws != null) draws[i] = batch;
            }
            else
            {
                Require((ulong)Word(s + 4) + Half(s + 8) <= Word(h + 52));
                Require((ulong)Word(s + 12) + 3u * Half(s + 10) <= Word(h + 16));
            }
            if (records != null)
                records[i] = new(Word(s), Word(s + 4), 0, Half(s + 8), Word(s + 12), Half(s + 10), binding);
        }
        if (draws != null && surfaces >= 0) _worldArrays.Add((surfaces, draws));
        InlineArray(draw + 80, Word(sun + 24), 32);
        int instanceSize = wii ? 64 : 92;
        int instances = InlineArray(draw + 84, Word(draw), instanceSize);
        int instancesEnd = _cursor;
        var placements = collectPreviews ? new WaWWorldModel[(int)Word(draw)] : [];
        for (int i = instances; i >= 0 && i < instancesEnd; i += instanceSize)
        {
            uint pointer = Pointer(i + 56, "xmodel", asset: true);
            if (bounds >= 0 && count > 0 && IsSharedPointer(pointer)) HasPlacements = true;
            if (pointer >= Insert) Model(preview: collectPreviews);
            if (!collectPreviews) continue;
            int index = (i - instances) / instanceSize;
            var model = pointer >= Insert ? PreviewModel : ModelSlots.GetValueOrDefault(pointer);
            placements[index] = new(i, model)
            {
                InlinePlatform = pc ? Platform.PC : Platform.Wii,
                BoundsOffset = bounds < 0 ? -1 : bounds + index * 28
            };
        }
        if (wii)
        {
            InlineArray(h + 0x2EC, Word(h + 0x2E8), 4);
            InlineArray(h + 0x2F4, Word(h + 0x2F0), 8);
        }
        int lod = h + (wii ? 0x344 : 0x2F0);
        InlineArray(lod + 4, Word(lod), 24);
        InlineArray(lod + 12, Word(lod + 8), 12);
        InlineArray(lod + 20, Word(lod + 16), 4);
        if (wii)
        {
            if (Pointer(h + 0x3C4, "material", asset: true) >= Insert) Material();
            InlineArray(h + 0x3CC, Word(h + 0x3C8), 24 + 13 * 13 * 4);
            InlineArray(h + 0x3D8, Word(h + 0x3D4), 24);
        }
        if (records != null && count > 0)
            PreviewWorld = new WaWGraphicsWorld(positions, pc ? (int)Word(h + 52) : 0, -1, 0,
                indices, (int)Word(h + 16), records, placements, [], null)
                {
                    InlineGeometry = new((int)first, (int)count, draws), SurfaceGroups = groups.AsReadOnly(),
                    MaterialFields = (surfaces + materialOffset, stride)
                };
        if (IsSharedPointer(Word(h)))
        {
            if (baseName.Length > 0) _worldNames[Word(h)] = baseName;
            if (!_worldPlanes.TryAdd(Word(h), (planes, Word(h + 8))))
                _worldPlanes[Word(h)] = (-1, 0); // Multiple possible owners.
        }
        return name.Length != 0 ? name : baseName;
    }

    private List<WaWWorldSurfaceGroup> WiiWorldGroups(int h)
    {
        var result = new List<WaWWorldSurfaceGroup>();
        InlineArray(h + 32, Word(h + 28), 32);
        InlineArray(h + 40, Word(h + 36), 4);
        InlineArray(h + 52, Word(h + 48), 32);
        InlineArray(h + 60, Word(h + 56), 2);
        int groups = InlineArray(h + 68, Word(h + 64), 36);
        int end = _cursor;
        for (int g = groups; g >= 0 && g < end; g += 36)
        {
            int count = Half(g + 32);
            int start = InlineArray(g + 20, count, 2, shared: true, alignment: 2, kind: "group surfaces");
            string name = ReadText(g + 24);
            ushort[] ids = collectPreviews && start >= 0 ? new ushort[count] : [];
            for (int i = 0; start >= 0 && i < count; i++)
            {
                ushort id = Half(start + 2 * i);
                Require(id < Word(h + 24));
                if (collectPreviews) ids[i] = id;
            }
            if (collectPreviews)
                result.Add(new(name, Word(g + 28), count, Array.AsReadOnly(ids)));
        }
        InlineArray(h + 76, Word(h + 72), 48);
        InlineArray(h + 88, Word(h + 84), 32);
        InlineArray(h + 96, Word(h + 92), 2);
        return result;
    }

    private void WorldCells(int field, uint count, int depth)
    {
        Require(depth <= 64);
        int size = wii ? 48 : 56;
        int cells = InlineArray(field, count, size, kind: "world cells");
        int end = _cursor;
        for (int c = cells; c >= 0 && c < end; c += size)
        {
            int trees = InlineArray(c + 28, Word(c + 24), wii ? 48 : 40);
            int treeEnd = _cursor;
            for (int t = trees; t >= 0 && t < treeEnd; t += wii ? 48 : 40)
            {
                InlineArray(t + 32, Half(t + 30), 2, shared: true, alignment: 2, kind: "cell models");
                if (wii) InlineArray(t + 40, Half(t + 36), 2, shared: true, alignment: 2, kind: "cell surfaces");
            }
            int portals = InlineArray(c + 36, Word(c + 32), 68);
            int portalEnd = _cursor;
            for (int p = portals; p >= 0 && p < portalEnd; p += 68)
            {
                Block?.ArrayPointer(p + 32, "world cells", 1, size);
                if (Word(p + 32) == Inline) WorldCells(p + 32, 1, depth + 1);
                InlineArray(p + 36, data[p + 40], 12);
            }
            InlineArray(c + 44, Word(c + 40), 4);
            if (pc) InlineArray(c + 52, data[c + 48], 1, alignment: 1);
        }
    }
}
