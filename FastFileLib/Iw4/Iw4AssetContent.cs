namespace FastFileLib.Iw4;

// A complete byte range alone says nothing about shared fields or opaque data.
internal static class Iw4AssetContent
{
    public static bool Complete(BaseAsset asset, Iw4ZoneReadResult walk, byte[] zone) => asset switch
    {
        MenuList list => walk.Allocations.ReplayedLargeBytes != null && list.IsComplete,
        MenuDef menu => walk.Allocations.ReplayedLargeBytes != null && menu.IsComplete,
        WeaponVariantDef weapon => walk.Allocations.ReplayedLargeBytes != null && weapon.IsComplete,
        SoundList sound => sound.IsComplete,
        StringTable table => table.IsComplete,
        StructuredDataDefSet definitions => definitions.IsComplete,
        MapEntities map => map.EntityTextOffset >= 0 && map.EntityTextLength >= 0,
        SoundDriverGlobals or SoundCurve or PhysPreset => true,
        Leaderboard board => board.Columns.All(c => c.Name.Result != null &&
            (c.StatName.Raw == 0 || c.StatName.Result != null)),
        FontAsset font => font.Name.Length > 0 && font.GlyphCount == (font.Glyphs?.Result?.Length ?? 0) &&
            Linked(font.Material) && Linked(font.GlowMaterial),
        CommonWorld world => world.Lights.All(l => l.DefinitionNamePointer == 0 || l.DefinitionName != null),
        LightDefinition light => Linked(light.Attenuation),
        TracerDef tracer => Linked(tracer.Material),
        ImpactTable table => table.Slots.Count == ImpactTable.RowCount * ImpactTable.SlotsPerRow &&
            table.Slots.All(Linked),
        XAnimParts clip => WaWAssetContent.AnimationComplete(clip.Preview(walk.AssetList.ScriptStrings), zone),
        _ => false
    };

    private static bool Linked<T>(ZonePointer<T>? link) where T : BaseAsset =>
        link is { Raw: 0 } || !string.IsNullOrEmpty(link?.Result?.GetDisplayName);

    public static string Detail(BaseAsset value, XAsset slot, bool full)
    {
        if (value is not LocalizeEntry && value.GetDisplayName?.StartsWith(',') == true)
            return value is MaterialTechniqueSet ? "External techset reference" : "External asset reference";
        if (slot.MissingFields is [var first, ..])
            return $"{slot.MissingFields.Count:N0} unresolved · {first.Target} at 0x{first.Offset:X}";
        if (full) return value switch
        {
            SoundList => "Sound metadata decoded",
            StringTable => "String table decoded",
            StructuredDataDefSet => "Schema decoded",
            MenuList or MenuDef => "Menu definitions decoded",
            WeaponVariantDef => "Weapon definition decoded",
            _ => "IW4 record decoded"
        };
        return value switch
        {
            RawFile => "Raw file name or payload unavailable",
            LocalizeEntry => "Missing localized name or value",
            MaterialTechniqueSet => "Technique slots read · shader data partially decoded",
            Material => "Material tables read · packed state fields remain",
            MaterialVertexShader or MaterialPixelShader => "Compiled shader program retained",
            GfxImage => "Image payload located · header fields remain opaque",
            XModel or XModelSurfs => "Model geometry read · surface data partially decoded",
            CollisionMap => "Collision preview · remaining tree data not decoded",
            GfxWorld => "World preview · rendering buffers partially decoded",
            FxWorld => "Glass geometry read · simulation data incomplete",
            GameWorldMp or GameWorldSp => "Game world data partially decoded",
            FxEffectDef => "Effect elements read · visual data partially decoded",
            XAnimParts => "Bone IDs, notifications or pose not verified",
            SoundList or LoadedAudio => "Sound metadata read · audio links not verified",
            StringTable => "Unresolved table cells or name",
            StructuredDataDefSet => "Incomplete schema or unresolved names",
            MenuList or MenuDef => "Menu layout or LARGE replay incomplete",
            WeaponVariantDef => "Weapon definition or LARGE replay incomplete",
            VehicleDef => "Vehicle tuning fields partially identified",
            PhysCollmap => "Brush layout not fully verified",
            FontAsset => "Glyph count, font name or material link incomplete",
            CommonWorld or LightDefinition => "Light names or attenuation unresolved",
            Leaderboard => "Column names incomplete",
            ImpactTable => "Impact slots or effect names incomplete",
            _ => string.IsNullOrEmpty(value.GetDisplayName) ? "Unresolved asset name" : "Definition not fully verified"
        };
    }
}
