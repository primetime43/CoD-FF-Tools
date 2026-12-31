namespace FastFileLib.Iw4;

public sealed class LightDefinition(ZonePointer<string> name, ZonePointer<GfxImage> image,
    byte sampler, int lookup) : BaseAsset(XAssetType.LightDef)
{
    public ZonePointer<string> NamePtr { get; } = name;
    public ZonePointer<GfxImage> Attenuation { get; } = image;
    public string? InferredName { get; internal set; }
    public override string? GetDisplayName => NamePtr.Result;
    public WaWLightDefinition Preview => new((uint)Attenuation.Raw, Attenuation.Result?.DisplayName,
        Attenuation.Result?.Preview, sampler, lookup);
}

public sealed class CommonWorld(ZonePointer<string> name, int inUse, WaWPrimaryLight[] lights)
    : BaseAsset(XAssetType.ComMap)
{
    public override string? GetDisplayName => name.Result;
    public int InUse { get; } = inUse;
    public WaWPrimaryLight[] Lights { get; } = lights;

    // In the sampled maps the graphics name points to the inline Common World name.
    // Its aligned end precedes the light array, then the first inline definition name.
    // Require corroboration from both a later light and a unique LightDef. Leave the
    // original pointers unbound so this preview inference cannot become a verified alias.
    internal void MatchDefinitions(GfxWorldHeader world, IEnumerable<LightDefinition> definitions, int capacity)
    {
        if (name.Kind != PointerKind.Inline || name.Result is not { Length: > 0 } path ||
            path.Any(c => c > 127) || world.Name.Kind != PointerKind.Offset ||
            world.Name.StreamBlockIndex != (int)ZoneStreamBlock.Large || Offset >= world.Offset ||
            !path.EndsWith(".d3dbsp", StringComparison.OrdinalIgnoreCase)) return;

        long first = (world.Name.Offset + path.Length + 4L) & ~3L;
        long address = first + Lights.Length * 68L;
        int index = Array.FindIndex(Lights, l => l.DefinitionNamePointer == uint.MaxValue);
        if (index < 0 || Lights[index].DefinitionName is not { Length: > 0 } text ||
            address + text.Length + 1 > capacity) return;
        var matches = definitions.Where(d => d.Offset > Offset && d.NamePtr.Kind == PointerKind.Offset &&
            d.NamePtr.StreamBlockIndex == (int)ZoneStreamBlock.Large && d.NamePtr.Offset == address).Take(2).ToArray();
        if (matches is not [var definition]) return;
        for (int i = index + 1; i < Lights.Length; i++)
        {
            if (Lights[i].DefinitionNamePointer != (uint)definition.NamePtr.Raw) continue;
            definition.InferredName = text;
            Lights[i] = Lights[i] with { DefinitionName = text, InferredDefinitionName = true };
        }
    }
}
