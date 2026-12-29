using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    private WaWEffect? PreviewEffect { get; set; }
    private WaWImpactEffects? PreviewImpact { get; set; }
    internal bool HasLocalEmitters { get; private set; }
    private readonly Dictionary<uint, (string? Name, int Header)> _effectSlots = [];

    private string Effect(bool preview = false)
    {
        int h = Temporary(0x24);
        int nameAddress = Block?.Cursor ?? 0;
        string name = ReadText(h);
        RecordName(CoD5AssetTypePS3.fx, Word(h), name);
        uint looping = Word(h + 16), once = Word(h + 20), emission = Word(h + 24);
        long count = (long)looping + once + emission;
        // A zero-element Wii effect can reuse the current allocation boundary,
        // which is also its inline name start. There is no element data to read.
        if (Block != null && wii && count == 0 && Word(h) == Inline && Word(h + 32) == 0x80000001u + nameAddress)
            Block.Pointer(h + 32, "string");
        else
            Block?.InlineOnly(h + 32);
        Require(Word(h + 32) == Inline || count == 0);
        int elements = Take(count, 0x100);
        int end = _cursor;
        var records = preview ? new WaWEffectElement[(int)count] : null;
        for (int e = elements; e < end; e += 0x100)
        {
            Block?.InlineOnly(e + 0xB8);
            Block?.InlineOnly(e + 0xBC);
            Block?.InlineOnly(e + 0xF8);
            int velocity = Word(e + 0xB8) == 0 ? -1 : Take(data[e + 0xB6] + 1, WaWEffectElement.VelocityStride);
            int appearance = Word(e + 0xBC) == 0 ? -1 : Take(data[e + 0xB7] + 1, WaWEffectElement.AppearanceStride);
            List<WaWEffectReference>? references = preview ? [] : null;
            EffectVisuals(e, references);
            int slots = references?.Count ?? 0;
            for (int field = e + 0xDC; field <= e + 0xE4; field += 4)
            {
                uint pointer = Word(field);
                if (pointer == 0) continue;
                string target = ReadText(field);
                RecordName(CoD5AssetTypePS3.fx, pointer, target, lookup: true);
                references?.Add(new((field - e) switch { 0xDC => "On impact", 0xE0 => "On death", _ => "Emitted effect" },
                    field, WaWEffectReferenceKind.Effect, pointer, pointer == Inline ? target : null));
            }
            var trail = Word(e + 0xF8) == 0 ? null : EffectTrail(preview);
            if (records != null)
            {
                int index = (e - elements) / 0x100;
                records[index] = new WaWNativeFields(data, pc).Element(e, index, looping, once, slots,
                    velocity, appearance, trail, references!.AsReadOnly());
            }
        }
        HasLocalEmitters |= count > 0 && name.Length > 0 && name[0] != ',';
        if (records != null)
            PreviewEffect = new((int)looping, (int)once, (int)emission, Array.AsReadOnly(records))
            {
                NativePlatform = pc ? Platform.PC : Platform.Wii, Flags = Word(h + 4), TotalSize = Word(h + 8),
                LoopingLife = (int)Word(h + 12), Priority = data[h + 0x1C]
            };
        return name;
    }

    private void EffectVisuals(int element, List<WaWEffectReference>? references)
    {
        int type = data[element + 0xB4], count = data[element + 0xB5];
        Require(type <= 11);
        int field = element + 0xC0;
        if (type == 10 || count > 1)
        {
            Block?.InlineOnly(field);
            if (Word(field) == 0) return;
            if (type == 10) count *= 2;
            field = Take(count, 4);
        }
        else if (count == 0)
        {
            // The union can still own an inline child even without a visible slot.
            references = null;
            count = 1;
        }
        if (type is 7 or 8) return;
        for (int i = 0; i < count; i++, field += 4)
        {
            uint pointer = Word(field);
            string slot = references == null ? "" : type == 10 ? $"Decal {i / 2 + 1}, material {i % 2 + 1}" : $"Visual {i + 1}";
            if (type == 6)
            {
                Block?.Pointer(field, "xmodel", asset: true);
                if (pointer >= Insert) Model(preview: references != null);
                var model = pointer >= Insert ? PreviewModel : ModelSlots.GetValueOrDefault(pointer);
                references?.Add(new WaWEffectReference(slot, field, WaWEffectReferenceKind.Model, pointer, model?.AssetName)
                    { Model = model });
            }
            else if (type is 9 or 11)
            {
                string name = ReadText(field);
                RecordName(type == 9 ? CoD5AssetTypePS3.sound : CoD5AssetTypePS3.fx, pointer, name, lookup: true);
                references?.Add(new(slot, field, type == 9 ? WaWEffectReferenceKind.SoundAlias : WaWEffectReferenceKind.Effect,
                    pointer, pointer == Inline ? name : null));
            }
            else
            {
                Pointer(field, "material", asset: true);
                var material = MaterialBinding(pointer);
                references?.Add(new WaWEffectReference(slot, field, WaWEffectReferenceKind.Material, pointer, material.Name)
                    { Material = material });
            }
        }
    }

    private WaWEffectTrail? EffectTrail(bool preview)
    {
        int trail = Take(0x1C);
        Block?.InlineOnly(trail + 16);
        Block?.InlineOnly(trail + 24);
        uint vertices = Word(trail + 12), indices = Word(trail + 20);
        int vertexOffset = Word(trail + 16) == 0 ? -1 : Take(vertices, WaWEffectTrail.VertexStride);
        int indexOffset = Word(trail + 24) == 0 ? -1 : Take(indices, 2, 2);
        Require((vertices == 0 || vertexOffset >= 0) && (indices == 0 || indexOffset >= 0));
        for (int i = 0; i < indices; i++) Require(Half(indexOffset + i * 2) < vertices);
        return preview ? new(trail, (int)Word(trail), (int)Word(trail + 4), (int)Word(trail + 8),
            vertexOffset, (int)vertices, indexOffset, (int)indices) { LittleEndian = pc } : null;
    }

    private string WiiImpactEffects()
    {
        int h = Temporary(8);
        string name = ReadText(h);
        List<WaWImpactEffectRow>? rows = collectPreviews ? [] : null;
        if (Word(h + 4) != 0)
        {
            Require(Word(h + 4) == Inline);
            int field = Take(WaWImpactEffects.RowCount * WaWImpactEffects.SlotsPerRow, 4);
            for (int r = 0; r < WaWImpactEffects.RowCount; r++)
            {
                var slots = collectPreviews ? new WaWImpactEffectSlot[WaWImpactEffects.SlotsPerRow] : null;
                for (int i = 0; i < WaWImpactEffects.SlotsPerRow; i++, field += 4)
                {
                    uint pointer = Pointer(field, "fx", asset: true);
                    string? target = null;
                    int? header = null;
                    if (pointer >= Insert)
                    {
                        header = _cursor;
                        target = Effect();
                    }
                    else if (_effectSlots.TryGetValue(pointer, out var found))
                        (target, header) = found;
                    if (slots != null) slots[i] = new(field, pointer, target, header);
                }
                rows?.Add(new(r, Array.AsReadOnly(slots!)));
            }
        }
        if (rows != null) PreviewImpact = new(rows.AsReadOnly()) { NamePointer = Word(h) };
        return name;
    }
}
