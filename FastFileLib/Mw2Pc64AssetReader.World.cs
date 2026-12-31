namespace FastFileLib;

internal sealed partial class Mw2Pc64AssetReader
{
    private string? CommonWorld(out WaWPrimaryLight[]? result)
    {
        int world = Take(24);
        string? name = Text(world);
        int count = U(world + 12);
        int lights = ArrayAt(world + 16, count, 72);
        result = lights < 0 ? null : new WaWPrimaryLight[count];
        System.Numerics.Vector3 Vector(int a) => new(Float(a), Float(a + 4), Float(a + 8));
        for (int i = 0; lights >= 0 && i < count; i++)
        {
            int row = lights + 72 * i;
            result![i] = new(i, data[row], Vector(row + 4), Vector(row + 16), Vector(row + 28),
                Float(row + 40), Float(row + 44), Float(row + 48), (uint)Ptr(row + 64), Text(row + 64))
            {
                RecordOffset = row, LittleEndian = true, CanUseShadowMap = data[row + 1] != 0,
                Exponent = data[row + 2], ExpandedCosine = Float(row + 52),
                RotationLimit = Float(row + 56), TranslationLimit = Float(row + 60)
            };
        }
        return name;
    }

    private string? GraphicsWorld(out WaWGraphicsWorld? preview, out string? baseName)
    {
        int g = Take(944);
        string? name = Text(g);
        preview = null;
        baseName = Text(g + 8);
        int skyCount = U(g + 28);
        int skies = ArrayAt(g + 32, skyCount, 32);
        for (int i = 0; skies >= 0 && i < skyCount; i++)
        {
            int sky = skies + i * 32;
            ArrayAt(sky + 8, U(sky), 4);
            Image(sky + 16);
        }
        ArrayAt(g + 0x48, U(g + 16), 20);
        ArrayAt(g + 0x50, U(g + 20), 2);
        int count = U(g + 0x40);
        int counts = ArrayAt(g + 0x60, count, 4);
        int trees = ArrayAt(g + 0x68, count, 8);
        for (int i = 0; trees >= 0 && i < count; i++)
        {
            Require(counts >= 0);
            int n = U(counts + i * 4);
            int nodes = ArrayAt(trees + i * 8, n, 56);
            for (int j = 0; nodes >= 0 && j < n; j++)
                Require(Ptr(nodes + 56 * j + 40) == 0);
        }
        int cells = ArrayAt(g + 0x70, count, 56);
        for (int i = 0; cells >= 0 && i < count; i++)
        {
            int cell = cells + i * 56;
            Require(U(cell + 24) == 0);
            ArrayAt(cell + 48, data[cell + 40], 1);
        }

        int probes = U(g + 0x78);
        int images = ArrayAt(g + 0x80, probes, 8);
        for (int i = 0; images >= 0 && i < probes; i++) Image(images + 8 * i);
        ArrayAt(g + 0x88, probes, 12);
        int maps = U(g + 0x98);
        int lightmaps = ArrayAt(g + 0xA0, maps, 16);
        for (int i = 0; lightmaps >= 0 && i < maps; i++)
        {
            Image(lightmaps + i * 16);
            Image(lightmaps + i * 16 + 8);
        }
        Image(g + 0xB8);
        Image(g + 0xC0);
        int vertices = ArrayAt(g + 0xD0, U(g + 0xC8), 44);
        int layer = ArrayAt(g + 0xE8, U(g + 0xE0), 1);
        int indices = ArrayAt(g + 0x100, U(g + 0xF8), 2);

        int axis = U(g + 0x11C);
        Require(axis is >= 0 and < 3);
        if (HasData(g + 0x128)) Take(H(g + 0x116 + axis * 2) - H(g + 0x110 + axis * 2) + 1, 2);
        ArrayAt(g + 0x138, U(g + 0x130), 1);
        ArrayAt(g + 0x148, U(g + 0x140), 4);
        ArrayAt(g + 0x158, U(g + 0x150), 168);
        ArrayAt(g + 0x168, U(g + 0x160), 60);
        int materialCount = U(g + 0x18C);
        int materials = ArrayAt(g + 0x190, materialCount, 16);
        for (int i = 0; materials >= 0 && i < materialCount; i++)
            if (HasData(materials + i * 16)) Material();
        if (HasData(g + 0x198)) Material();
        if (HasData(g + 0x1A0)) Material();
        Image(g + 0x248);

        int lights = U(g + 0x2C);
        int shadow = ArrayAt(g + 0x290, lights, 24);
        for (int i = 0; shadow >= 0 && i < lights; i++)
            Require(U(shadow + i * 24) == 0);
        int regions = ArrayAt(g + 0x298, lights, 16);
        for (int i = 0; regions >= 0 && i < lights; i++)
            Require(U(regions + i * 16) == 0);
        Require(U(g + 0x2A0) == 0 && U(g + 0x39C) == 0); // no static models or hero lights
        if (HasData(g + 0x308))
        {
            Take(U(g + 0x2A4), 2);
            Take(U(g + 0x2A8), 2);
        }
        int surfaceCount = U(g + 24);
        int surfaces = ArrayAt(g + 0x318, surfaceCount, 32);
        var rows = new WaWWorldSurface[surfaces < 0 ? 0 : surfaceCount];
        int vertexCount = U(g + 0xC8), indexCount = U(g + 0xF8);
        bool valid = vertices >= 0 && indices >= 0 && U(g + 0x160) == 1;
        for (int i = 0; i < rows.Length; i++)
        {
            int row = surfaces + i * 32;
            uint pointer = (uint)Ptr(row + 16);
            var material = HasData(row + 16) ? Material(pointer) : new WaWModelMaterial(pointer, null);
            int first = U(row + 4), index = U(row + 12), n = H(row + 8), triangles = H(row + 10);
            valid &= first >= 0 && first <= vertexCount - n && index >= 0 && index <= indexCount - triangles * 3;
            rows[i] = new((uint)U(row), (uint)first, 0, n, (uint)index, triangles, material)
                { LightmapIndex = data[row + 24], ReflectionProbeIndex = data[row + 25] };
        }
        ArrayAt(g + 0x320, surfaceCount, 24);
        if (valid && rows.Length > 0)
            preview = new WaWGraphicsWorld(vertices, vertexCount, layer, U(g + 0xE0), indices, indexCount,
                rows, [], [], null) { InlineGeometry = new(0, rows.Length, null) };
        return name;
    }

    private string? GameWorld(out WaWNavigationGraph? graph)
    {
        int world = Take(112);
        string? name = Text(world);
        int count = U(world + 8);
        int nodes = ArrayAt(world + 16, count, 168);
        var paths = new WaWNavigationNode[nodes < 0 ? 0 : count];
        for (int i = 0; i < paths.Length; i++)
        {
            int node = nodes + 168 * i;
            int links = ArrayAt(node + 64, H(node + 56), 12);
            var edges = new WaWNavigationLink[links < 0 ? 0 : H(node + 56)];
            for (int j = 0; j < edges.Length; j++)
            {
                int link = links + j * 12;
                edges[j] = new(H(link + 4), Float(link), data[link + 7] != 0)
                {
                    Offset = link, DisconnectCount = data[link + 6], BadPlaceCounts = (uint)U(link + 8) >> 8
                };
            }
            paths[i] = new(new(Float(node + 20), Float(node + 24), Float(node + 28)), (uint)U(node), edges)
            {
                SpawnFlags = (ushort)H(node + 4), TargetName = (ushort)H(node + 6),
                LinkName = (ushort)H(node + 8), Noteworthy = (ushort)H(node + 10),
                Target = (ushort)H(node + 12), AnimationScript = (ushort)H(node + 14),
                AnimationFunction = U(node + 16), Angle = Float(node + 32),
                Forward = new(Float(node + 36), Float(node + 40)), Radius = Float(node + 44),
                OverlapFirst = (short)H(node + 52), OverlapSecond = (short)H(node + 54),
                DeclaredLinks = (ushort)H(node + 56)
            };
        }
        graph = paths.Length > 0 ? new WaWNavigationGraph(paths) : null;
        // Base nodes are runtime allocations. Chain and vehicle data are unsupported.
        Require(U(world + 32) == 0 && Ptr(world + 88) == 0);
        ArrayAt(world + 64, U(world + 56), 1);
        int trees = U(world + 72);
        int tree = ArrayAt(world + 80, trees, 24);
        for (int i = 0; tree >= 0 && i < trees; i++)
        {
            int node = tree + 24 * i;
            if (U(node) == -1) ArrayAt(node + 16, U(node + 8), 2);
            else Require(!HasData(node + 8) && !HasData(node + 16));
        }
        if (HasData(world + 104))
        {
            int glass = Take(144);
            Require(U(glass + 8) == 0 && U(glass + 16) == 0);
        }
        return name;
    }

    private string? ClipMap(out WaWMapEntities? mapEntities)
    {
        mapEntities = null;
        int c = Take(512);
        string? name = Text(c);
        ArrayAt(c + 16, U(c + 12), 20);
        Require(U(c + 24) == 0);
        int n = U(c + 40);
        int materials = ArrayAt(c + 48, n, 16);
        for (int i = 0; materials >= 0 && i < n; i++) Text(materials + 16 * i);
        Require(U(c + 56) == 0);
        ArrayAt(c + 80, U(c + 72), 1);
        int nodes = ArrayAt(c + 96, U(c + 88), 16);
        for (int i = 0; nodes >= 0 && i < U(c + 88); i++)
            Require(!HasData(nodes + 16 * i));
        ArrayAt(c + 112, U(c + 104), 40);
        int leafBrushes = ArrayAt(c + 144, U(c + 136), 2);
        int leaves = ArrayAt(c + 128, U(c + 120), 24);
        for (int i = 0; leaves >= 0 && i < U(c + 120); i++)
        {
            int leaf = leaves + i * 24;
            if ((short)H(leaf + 2) > 0) ArrayAt(leaf + 8, H(leaf + 2), 2);
        }
        Require(U(c + 152) == 0 && U(c + 168) == 0 && U(c + 184) == 0 &&
            U(c + 208) == 0 && U(c + 224) == 0 && U(c + 240) == 0 && U(c + 328) == 0);
        AnchorLeaves(c, leaves, leafBrushes);
        ArrayAt(c + 264, U(c + 256), 68);
        int count = H(c + 272);
        int brushes = ArrayAt(c + 280, count, 48, 128);
        for (int i = 0; brushes >= 0 && i < count; i++)
            Require(!HasData(brushes + 48 * i + 8) && !HasData(brushes + 48 * i + 16));
        ArrayAt(c + 288, count, 24, 128);
        ArrayAt(c + 296, count, 4);
        ArrayAt(c + 320, H(c + 312), 28);
        if (HasData(c + 304))
        {
            int entities = Take(88);
            if (Ptr(c + 304) == Inline - 1) Allocate(8, 8);
            Text(entities);
            int size = U(entities + 16);
            int text = ArrayAt(entities + 8, size, 1, 1);
            if (text >= 0 && size > 0 && data[text + size - 1] == 0)
                mapEntities = new(entities, text, size);
            Require(U(entities + 24) == 0 && U(entities + 40) == 0 && U(entities + 56) == 0);
            int stages = ArrayAt(entities + 72, data[entities + 80], 24);
            for (int i = 0; stages >= 0 && i < data[entities + 80]; i++) Text(stages + 24 * i);
        }
        return name;
    }
}
