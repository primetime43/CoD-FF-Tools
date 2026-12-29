using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    internal WaWWeaponPreview? PreviewWeapon { get; private set; }

    private readonly Dictionary<int, int> _weaponArrays = [];
    private readonly Dictionary<int, WaWModelMaterial> _flameMaterials = [];

    // Attach shared names and children only after the allocation walk agrees with every catalog boundary.
    internal void ResolveWeapons(List<WaWAssetRange> ranges, WaWNativeBlock trace)
    {
        for (int i = 0; i < ranges.Count; i++)
        {
            var asset = ranges[i];
            if (asset.WeaponPreview is not { } preview) continue;
            int header = asset.StartOffset;
            int Child(int field) => _weaponArrays.TryGetValue(header + field, out int file)
                ? file : trace.SharedArrays!.GetValueOrDefault(header + field, -1);
            var names = new Dictionary<int, string>(preview.FieldNames);
            var addresses = new Dictionary<int, WaWWeaponAddress>();
            foreach (var field in WaWWeaponDefinition.Fields)
            {
                if (field.Kind == WaWWeaponKind.ScriptId)
                {
                    int id = field.ReadBits(data.AsSpan(header), pc);
                    if (trace.WeaponScript(id) is { } script) names[field.Offset] = script;
                    continue;
                }
                if (field.Kind != WaWWeaponKind.Reference) continue;
                int offset = field.Offset;
                if (trace.WeaponText(header + offset, out uint address) is { Length: > 0 } text)
                {
                    names[offset] = text;
                    addresses[offset] = new(address);
                }
            }
            // Asset slots use the earlier model or effect binding directly. Never reuse
            // the address of a temporary header or an inline marker.
            foreach (var link in preview.Links())
                if (link.Type is CoD5AssetTypePS3.xmodel or CoD5AssetTypePS3.fx &&
                    link.HeaderOffset is int offset && IsSharedPointer(Word(header + offset)))
                    addresses[offset] = new(Word(header + offset));

            var refs = new WaWWeaponPreviewReferences(header);
            for (int field = 0x888; field <= 0x894; field += 4)
            {
                int start = Child(field);
                if (start >= 0) refs.KnotOffsets[field] = start;
            }

            var tableSounds = new Dictionary<int, WaWWeaponAddress>();
            Dictionary<int, string> Sounds(int start, int count)
            {
                var sounds = new Dictionary<int, string>();
                if (start >= 0)
                    for (int j = 0; j < count; j++)
                    {
                        int slot = start + j * 4;
                        if (trace.WeaponText(slot, out _) is not { Length: > 0 } sound) continue;
                        sounds[j] = sound;
                        tableSounds[slot] = trace.WeaponSound(slot);
                    }
                return sounds;
            }
            var flames = new List<WaWFlameTable>();
            for (int field = 0x99C; wii && field <= 0x9A0; field += 4)
            {
                int table = Child(field);
                if (table < 0) continue;
                var values = new float[WaWFlameTable.Parameters.Count];
                for (int j = 0; j < values.Length; j++)
                    values[j] = BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(table + j * 4));
                var materials = new Dictionary<int, WaWModelMaterial>();
                for (int j = 0; j < WaWFlameTable.MaterialSlots.Count; j++)
                    if (_flameMaterials.TryGetValue(table + 428 + j * 4, out var binding)) materials[j] = binding;
                flames.Add(new(field == 0x99C, table, trace.WeaponText(table + 424, out _), Array.AsReadOnly(values),
                    materials, Sounds(table + 460, 4)));
            }
            int bounce = Child(0x270);
            string? name = names.GetValueOrDefault(0);
            ranges[i] = asset with
            {
                Name = name ?? asset.Name, UnresolvedNamePointer = name == null ? asset.UnresolvedNamePointer : null,
                WeaponDisplayName = names.GetValueOrDefault(4),
                WeaponPreview = preview with
                {
                    FieldNames = names, Addresses = addresses,
                    Animations = Enumerable.Range(0, WaWWeaponDefinition.AnimationCount)
                        .Select(j => names.GetValueOrDefault(0x50 + j * 4, "")).ToArray(),
                    Accuracy = WaWWeaponAccuracyCurve.Read(data, refs, names, pc),
                    FlameTables = flames, BounceOffset = bounce, BounceSounds = Sounds(bounce, 31), TableSounds = tableSounds
                }
            };
        }
    }

    // The Wii header has a larger fixed tail. Both platforms stop on unsupported child streams.
    private string WaWWeapon()
    {
        int h = Temporary(wii ? WaWWeaponDefinition.WiiHeaderSize : WaWWeaponDefinition.HeaderSize);
        Dictionary<int, string>? fields = collectPreviews ? [] : null;
        List<(string Name, WaWModel Model)>? embedded = collectPreviews ? [] : null;
        void Remember(int offset, string value)
        {
            if (fields != null && value.Length > 0) fields[offset] = value;
        }
        Dictionary<int, WaWModelMaterial>? materials = collectPreviews ? [] : null;
        void Track(int field, uint pointer, string value)
        {
            if (Block?.SharedArrays == null || pointer == 0) return;
            uint address = pointer == Inline
                ? WaWModelReadContext.Block4Pointer(Block.Cursor - value.Length - 1) : pointer;
            Block.RememberWeaponText(field, address, new(pointer, pointer == Inline ? _cursor - value.Length - 1 : -1, value.Length));
        }
        string name = Name(h, allowShared: wii);
        Track(h, Word(h), name);
        void Strings(int start, int count)
        {
            for (int i = 0; i < count; i++)
            {
                uint pointer = Pointer(h + start + 4 * i, "string");
                Require(pointer != Insert);
                string text = Text(pointer);
                Remember(start + i * 4, text);
                Track(h + start + i * 4, pointer, text);
                if (start == 80 && i < WaWWeaponDefinition.AnimationCount)
                    RecordName(CoD5AssetTypePS3.xanim, pointer, text, lookup: true);
                else if (start is 628 or 1592)
                    RecordName(CoD5AssetTypePS3.weapon, pointer, text, lookup: true);
            }
        }
        void Models(int start, int count)
        {
            for (int i = 0; i < count; i++)
            {
                int offset = start + 4 * i;
                uint pointer = Pointer(h + offset, "xmodel", asset: true);
                if (pointer >= Insert)
                {
                    string modelName = Model(preview: collectPreviews);
                    Remember(offset, modelName);
                    if (PreviewModel is { } model && modelName.Length != 0)
                        embedded!.Add((modelName, model));
                }
                else if (ModelSlots.TryGetValue(pointer, out var linked) && linked.AssetName != null)
                    Remember(offset, linked.AssetName);
            }
        }
        void Materials(params int[] offsets)
        {
            foreach (int offset in offsets)
            {
                uint pointer = Pointer(h + offset, "material", asset: true);
                if (pointer == 0) continue;
                var material = MaterialBinding(pointer);
                if (materials != null) materials[offset] = material;
                Remember(offset, material.Name ?? "");
            }
        }
        void Effects(params int[] offsets)
        {
            foreach (int offset in offsets)
            {
                uint pointer = Pointer(h + offset, "fx", asset: true);
                if (pointer >= Insert)
                {
                    Require(wii);
                    Remember(offset, Effect());
                }
                else if (_effectSlots.TryGetValue(pointer, out var effect))
                    Remember(offset, effect.Name ?? "");
            }
        }
        Remember(0, name);
        Strings(4, 2);
        Models(12, 17);
        Strings(80, 36);
        Effects(380, 384);
        Aliases(h + 388, 59);
        Require(Word(h + 624) != Insert);
        Block?.ArrayPointer(h + 624, "sound table", 31, 4);
        if (Word(h + 624) == Inline)
        {
            int bounce = Take(31, 4, kind: "sound table");
            if (collectPreviews) _weaponArrays[h + 624] = bounce;
            Aliases(bounce, 31);
        }
        Strings(628, 3);
        Effects(652, 656, 660, 664);
        Materials(668, 672);
        Models(900, 21);
        Materials(984, 992);
        Strings(1008, 1);
        Strings(1016, 1);
        Strings(1040, 1);
        Materials(1308, 1312, 1552, 1564);
        Strings(1592, 1);
        Models(1664, 1);
        Effects(1672, 1680);
        Aliases(h + 1684, 4);
        Effects(1980, 2008);
        Aliases(h + 2012, 1);
        for (int i = 0; i < 8; i += 4)
        {
            Strings(2176 + i, 1);
            uint count = Word(h + 2200 + i);
            for (int field = h + 2184 + i; field <= h + 2192 + i; field += 8)
            {
                Block?.ArrayPointer(field, "knots", count, 8);
                if (Word(field) != Inline) continue;
                int start = Take(count, 8, kind: "knots");
                if (collectPreviews) _weaponArrays[field] = start;
            }
        }
        Strings(2288, 2);
        Strings(2312, 1);
        Strings(2428, 2);
        Strings(2452, 2);
        for (int offset = 2460; offset <= 2464; offset += 4)
        {
            Block?.ArrayPointer(h + offset, "flame table", 1, WaWFlameTable.Size);
            if (Word(h + offset) < Insert) continue;
            Require(wii && Word(h + offset) == Inline);
            int table = Take(1, WaWFlameTable.Size, kind: "flame table");
            string flameName = ReadText(table + 424);
            Track(table + 424, Word(table + 424), flameName);
            if (collectPreviews) _weaponArrays[h + offset] = table;
            for (int field = 428; field <= 456; field += 4)
            {
                uint pointer = Pointer(table + field, "material", asset: true);
                if (pointer == 0) continue;
                var material = MaterialBinding(pointer);
                if (collectPreviews) _flameMaterials[table + field] = material;
            }
            Aliases(table + 460, 4);
        }
        Effects(2468, 2472);
        if (fields != null)
        {
            string[] Slots(int start, int count) => Enumerable.Range(0, count)
                .Select(i => fields.GetValueOrDefault(start + 4 * i, "")).ToArray();
            PreviewWeapon = new(Slots(80, WaWWeaponDefinition.AnimationCount), fields.GetValueOrDefault(76),
                Slots(12, 16), Slots(900, 16)) { FieldNames = fields, EmbeddedModels = embedded!.AsReadOnly(), Materials = materials! };
        }
        return name;
    }
}
