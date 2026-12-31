namespace FastFileLib;

internal sealed partial class Mw2Pc64AssetReader
{
    private readonly Dictionary<ulong, string> techniqueNames = [];

    private string? TechSet()
    {
        int set = Take(408);
        string? name = Text(set);
        Require(!HasData(set + 16));
        for (int slot = 0; slot < 48; slot++)
        {
            if (!HasData(set + 24 + slot * 8)) continue;
            virtualOffset = null; // technique pass allocations are not tracked
            int technique = Take(16);
            int count = H(technique + 10);
            Require(count > 0);
            int passes = Take(count, 40);
            for (int i = 0; i < count; i++)
            {
                int pass = passes + i * 40;
                if (HasData(pass)) Text(Take(176)); // vertex declaration
                for (int stage = 1; stage <= 2; stage++)
                {
                    if (!HasData(pass + stage * 8)) continue;
                    int shader = Take(32);
                    Text(shader);
                    ArrayAt(shader + 16, H(shader + 24), 4);
                }
                int n = data[pass + 24] + data[pass + 25] + data[pass + 26];
                int args = ArrayAt(pass + 32, n, 16);
                for (int j = 0; args >= 0 && j < n; j++)
                {
                    int arg = args + j * 16;
                    if (H(arg) is 1 or 7 && HasData(arg + 8)) Take(16);
                }
            }
            Text(technique);
        }
        return name;
    }

    private readonly List<WaWMaterialDetails> materialDetails = [];

    private string? Image(int field)
    {
        if (!HasData(field)) return null;
        int image = Take(40);
        string? name = Text(image + 32);
        if (HasData(image)) Take(U(Take(16) + 12));
        return name;
    }

    private WaWModelMaterial Material(uint pointer = uint.MaxValue)
    {
        int mat = Take(120);
        string? name = Text(mat);
        string? technique = HasData(mat + 88) ? TechSet() : techniqueNames.GetValueOrDefault(Ptr(mat + 88));
        int count = data[mat + 80];
        int textures = ArrayAt(mat + 96, count, 16);
        var slots = new WaWMaterialTexture[textures < 0 ? 0 : count];
        for (int i = 0; i < slots.Length; i++)
        {
            int t = textures + i * 16;
            Require(data[t + 7] != 11); // water has a separate union layout
            slots[i] = new((uint)U(t), data[t + 4], data[t + 5], data[t + 6], data[t + 7], 0,
                (uint)Ptr(t + 8), Image(t + 8), null) { NativePlatform = Platform.PC };
        }
        int constants = ArrayAt(mat + 104, data[mat + 81], 32);
        var values = new WaWMaterialConstant[constants < 0 ? 0 : data[mat + 81]];
        for (int i = 0; i < values.Length; i++)
        {
            int c = constants + i * 32;
            string label = System.Text.Encoding.ASCII.GetString(data, c + 4, 12).TrimEnd('\0');
            values[i] = new((uint)U(c), label, WaWMaterialConstant.ReadValue(data, c + 16, true));
        }
        int states = ArrayAt(mat + 112, data[mat + 82], 8);
        var words = new WaWMaterialState[states < 0 ? 0 : data[mat + 82]];
        for (int i = 0; i < words.Length; i++)
        {
            int state = states + i * 8;
            words[i] = new(0, new WaWMaterialStateWords((uint)U(state), (uint)U(state + 4)));
        }
        var settings = new WaWMaterialSettings(data[mat + 8], data[mat + 9], data[mat + 10], data[mat + 11],
            Ptr(mat + 16), (uint)U(mat + 24), (uint)H(mat + 28), (WaWMaterialFlags)data[mat + 83],
            (WaWCameraRegion)data[mat + 84], data.AsSpan(mat + 32, 48).ToArray());
        var details = new WaWMaterialDetails(mat, pos, (uint)Ptr(mat), name, (uint)Ptr(mat + 88), null,
            new((uint)Ptr(mat + 96), count, slots), new((uint)Ptr(mat + 104), data[mat + 81], values),
            new((uint)Ptr(mat + 112), data[mat + 82], words), settings)
            { NativePlatform = Platform.PC, TechniqueSetName = technique };
        materialDetails.Add(details);
        return new(pointer, name) { Details = details };
    }

    private string? Model(out WaWModel preview)
    {
        int model = Take(408);
        string? name = Text(model);
        int bones = data[model + 8], children = bones - data[model + 9], count = data[model + 10];
        int boneNames = ArrayAt(model + 40, bones, 2);
        int parents = ArrayAt(model + 48, children, 1);
        ArrayAt(model + 56, children, 8);
        ArrayAt(model + 64, children, 12);
        int classes = ArrayAt(model + 72, bones, 1);
        int poses = ArrayAt(model + 80, bones, 32);
        var slots = new WaWModelMaterial[count];
        var meshes = new WaWModelSurface[count];
        var lods = new List<WaWModelLod>();
        int materials = ArrayAt(model + 88, count, 8);
        for (int i = 0; materials >= 0 && i < count; i++)
        {
            int field = materials + i * 8;
            uint pointer = (uint)Ptr(field);
            slots[i] = HasData(field) ? Material(pointer) : new(pointer, null);
        }
        for (int i = 0; i < 4; i++)
        {
            int lod = model + 96 + 56 * i;
            if (!HasData(lod + 8)) continue;
            int mesh = Take(48);
            Text(mesh);
            int n = H(mesh + 16);
            int first = H(lod + 6);
            Require(n == H(lod + 4) && first + n <= count);
            lods.Add(new(i, Float(lod), first, n));
            int surfaces = ArrayAt(mesh + 8, n, 88);
            for (int j = 0; surfaces >= 0 && j < n; j++)
            {
                int surface = surfaces + j * 88;
                int blends = 0;
                for (int k = 0; k < 4; k++) blends += (2 * k + 1) * H(surface + 24 + k * 2);
                ArrayAt(surface + 32, blends, 2);
                int vertices = ArrayAt(surface + 40, H(surface + 2), 32);
                int rigidCount = U(surface + 48);
                int rigid = ArrayAt(surface + 56, rigidCount, 16);
                for (int k = 0; rigid >= 0 && k < rigidCount; k++)
                    Require(!HasData(rigid + k * 16 + 8));
                int indices = ArrayAt(surface + 16, H(surface + 4), 6);
                meshes[first + j] = new(H(surface + 2), H(surface + 4), vertices, indices,
                    vertices < 0 ? -1 : vertices + 16)
                    { Interleaved = true, LittleEndian = true, TileMode = data[surface], Flags = data[surface + 1] };
            }
        }
        Require(Ptr(model + 328) == 0 && U(model + 336) == 0);
        ArrayAt(model + 344, bones, 28);
        Require(!HasData(model + 392) && !HasData(model + 400));
        var center = new System.Numerics.Vector3(Float(model + 356), Float(model + 360), Float(model + 364));
        var half = new System.Numerics.Vector3(Float(model + 368), Float(model + 372), Float(model + 376));
        preview = new(bones, data[model + 9], boneNames, parents, poses, meshes, slots, lods)
        {
            InlinePlatform = Platform.PC, ScriptGame = GameVersion.MW2, AssetName = name,
            ClassificationOffset = classes, DeclaredSurfaces = (byte)count, DeclaredLods = data[model + 321],
            Radius = Float(model + 352), Bounds = new(center - half, center + half), MemoryUsage = U(model + 380)
        };
        return name;
    }
}
