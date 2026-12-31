namespace FastFileLib.Iw4;

/// <summary>Read-only preview candidates. A name match does not establish runtime load order.</summary>
public sealed class Iw4TechSetSearch
{
    public sealed record Match(string Path, MaterialTechniqueSet Definition, int DecodedSlots);
    private readonly Dictionary<string, Match> _matches = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _wanted;
    public IReadOnlyDictionary<string, Match> Matches => _matches;
    public int FilesRead { get; private set; }
    public int Skipped { get; private set; }

    public Iw4TechSetSearch(IEnumerable<string> names) =>
        _wanted = new(names, StringComparer.OrdinalIgnoreCase);

    public void Search(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (bytes, _) = WaWDependencyFiles.TryReadZone(path, Platform.PS3, GameVersion.MW2);
            if (bytes == null) { Skipped++; continue; }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Add(path, new Iw4ZoneReader(bytes).Read());
            }
            catch (InvalidDataException) { Skipped++; }
        }
    }

    public void Add(string path, Iw4ZoneReadResult walk)
    {
        if (!walk.ReachedPayloadEnd) { Skipped++; return; }
        FilesRead++;
        var roots = walk.AssetList.Assets.Select(a => a.XAssetPtr?.Result).OfType<MaterialTechniqueSet>();
        var nested = walk.Materials.Select(m => m.TechniqueSet?.Result).OfType<MaterialTechniqueSet>();
        foreach (var set in roots.Concat(nested).Distinct())
        {
            if (set.Name.Length == 0 || set.Name.StartsWith(',') || !_wanted.Contains(set.Name)) continue;
            int decoded = set.Techniques.Count(p => p?.Result is { Passes.Length: > 0 });
            if (decoded == 0 || _matches.TryGetValue(set.Name, out var prior) && prior.DecodedSlots >= decoded)
                continue;
            _matches[set.Name] = new(path, set, decoded);
        }
    }
}
