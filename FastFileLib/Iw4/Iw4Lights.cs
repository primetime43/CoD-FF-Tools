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

    internal ZonePointer<string>[] DefinitionNames { get; init; } = [];

    // In the sampled maps the graphics name points to the inline Common World name.
    // Its aligned end precedes the light array, then the first inline definition name.
    // Require corroboration from both a later light and a unique LightDef. Leave the
    // original pointers unbound unless the prefix reaches the same boundary.
    internal void MatchDefinitions(GfxWorldHeader world, IEnumerable<LightDefinition> definitions, int capacity,
        Iw4Allocations stats, LargeAllocationWalk? links)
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
        if (!Lights.Skip(index + 1).Any(l => l.DefinitionNamePointer == (uint)definition.NamePtr.Raw)) return;
        if (links != null && stats.LargePrefixFileEnd == Offset && stats.LargePrefixEnd == world.Name.Offset &&
            DefinitionNames.Length == Lights.Length && name.Raw == -1 && name.SourceLength == path.Length + 1 &&
            DefinitionNames[index] is { Raw: -1 } inline && address + inline.SourceLength <= capacity)
        {
            links.ResolveTextRange(new() { [world.Name.Offset] = name, [(int)address] = inline }, 0, stats);
            for (int i = index + 1; i < Lights.Length; i++)
            {
                if (DefinitionNames[i].Raw != definition.NamePtr.Raw) continue;
                DefinitionNames[i].SetResult(text);
                Lights[i] = Lights[i] with { DefinitionName = text };
                stats.ResolvedLargeDirect++;
            }
            if (world.GlassWorld is { } fx && fx.Offset == inline.SourceOffset + inline.SourceLength &&
                DefinitionNames.Count(n => n.Kind == PointerKind.Inline) == 1)
            {
                stats.LargePrefixFileEnd = fx.Offset;
                stats.LargePrefixEnd = (int)address + inline.SourceLength;
                fx.ResolveDefinitionCells(stats, capacity);
            }
            return;
        }
        for (int i = index + 1; i < Lights.Length; i++)
        {
            if (Lights[i].DefinitionNamePointer != (uint)definition.NamePtr.Raw) continue;
            definition.InferredName = text;
            Lights[i] = Lights[i] with { DefinitionName = text, InferredDefinitionName = true };
        }
    }
}
