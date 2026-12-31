namespace FastFileLib.Iw4;

public sealed record LeaderboardColumn(int Offset, ZonePointer<string> Name, int Id, int PropertyId,
    byte Hidden, ZonePointer<string> StatName, int ColumnType, int Precision, int Aggregation);

public sealed class Leaderboard(ZonePointer<string> name, int id, int xpColumn, int prestigeColumn,
    IReadOnlyList<LeaderboardColumn> columns) : BaseAsset(XAssetType.LeaderboardDef)
{
    public ZonePointer<string> Name => name;
    public override string? GetDisplayName => Name.Result;
    public int Id => id;
    public int XpColumnId => xpColumn;
    public int PrestigeColumnId => prestigeColumn;
    public IReadOnlyList<LeaderboardColumn> Columns => columns;
}

public sealed class SoundDriverGlobals(ZonePointer<string> name) : BaseAsset(XAssetType.SndDriverGlobals)
{
    public ZonePointer<string> Name => name;
    public override string? GetDisplayName => Name.Result;
}

public sealed class ImpactTable(ZonePointer<string> name, int tableOffset, ZonePointer<FxEffectDef>[] slots)
    : BaseAsset(XAssetType.ImpactFx)
{
    public const int RowCount = 15;
    public const int SlotsPerRow = 35;
    public ZonePointer<string> Name => name;
    public override string? GetDisplayName => Name.Result;
    public int TableOffset => tableOffset;
    public IReadOnlyList<ZonePointer<FxEffectDef>> Slots => slots;

    public WaWImpactEffects Preview()
    {
        var rows = new List<WaWImpactEffectRow>();
        for (int first = 0; first < slots.Length; first += SlotsPerRow)
        {
            var row = new WaWImpactEffectSlot[SlotsPerRow];
            for (int i = 0; i < row.Length; i++)
            {
                var p = slots[first + i];
                row[i] = new(tableOffset + (first + i) * 4, (uint)p.Raw,
                    p.Result?.NamePtr?.Result, p.Result?.Offset);
            }
            rows.Add(new(rows.Count, row));
        }
        return new(rows) { NamePointer = (uint)name.Raw };
    }
}
