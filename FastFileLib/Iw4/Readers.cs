// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Logic/Assets/Readers/Generic/GenericReader.cs and the flat-type
// body readers RawFileReader / LocalizeReader / TechsetReader / StringTableReader,
// plus XAssetReaderRegistry. Faithful ports.
//
// Only register types whose inline children can be consumed in loader order.
// =============================================================================

using System.Buffers.Binary;

namespace FastFileLib.Iw4;

internal static class GenericReader
{
    public static ZonePointer<string> ReadStringPointer(ref ZoneReadContext context, bool resolve = true)
    {
        // Shared strings are resolved after a complete LARGE replay. Their
        // block addresses are never used as offsets into the serialized zone.
        return resolve
            ? context.ReadPointer<string>(ReadStringPointerValue)
            : context.ReadPointer<string>();
    }

    public static void ReadStringPointerValue(ref ZoneReadContext context, ZonePointer<string> pointer)
    {
        pointer.SetResult(context.ReadPointerValue(pointer, ReadCString));
    }

    public static string ReadCString(ref ZoneReadContext context) => context.ReadCString();

    public static ZonePointer<ZonePointer<string>[]> ReadStringPointerArrayPointer(ref ZoneReadContext context, int count, bool sound = false)
    {
        var pointer = context.ReadPointer<ZonePointer<string>[]>();
        context.Blocks?.LargeWalk?.ArrayReference(context.Position - 4, pointer, count);
        context.ResolveInlinePointer(pointer,
            (ref ZoneReadContext pc, ZonePointer<ZonePointer<string>[]> p) =>
            {
                var values = new ZonePointer<string>[Math.Max(0, count)];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = pc.ReadPointer<string>();
                    if (sound) pc.Blocks?.LargeWalk?.Sound(values[i]);
                }
                p.SetResult(values);
                foreach (var v in values)
                    ResolveStringPointerNow(ref pc, v);
            });
        return pointer;
    }

    public static void ResolveStringPointerNow(ref ZoneReadContext context, ZonePointer<string> pointer)
    {
        if (pointer.Kind != PointerKind.Inline) { pointer.SetResult(default); return; }
        context.ResolveInlinePointerNow(pointer, ReadStringPointerValue);
    }
}

internal static class RawFileReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        var asset = new RawFile
        {
            Offset = context.Position,
            NamePtr = GenericReader.ReadStringPointer(ref context),
            CompressedLen = context.ReadInt32(),
            Len = context.ReadInt32(),
        };

        if (asset.CompressedLen < 0 || asset.Len < 0)
            throw new InvalidDataException($"Negative rawfile size at 0x{asset.Offset:X}.");
        asset.BufferPtr = context.ReadPointer<byte[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<byte[]> pointer) =>
            {
                asset.DataOffset = pointerContext.Position; // zone offset where the body begins
                var contentLength = asset.CompressedLen > 0 ? asset.CompressedLen : asset.Len;
                asset.OnDiskSize = contentLength;
                var value = pointerContext.ReadPointerValue(
                    pointer,
                    (ref ZoneReadContext bufferContext) =>
                    {
                        var bytes = bufferContext.ReadBytes(contentLength);
                        // Uncompressed rawfile buffers are stored as content + a trailing null
                        // (EBOOT reads Len+1, e.g. savedata/icon0.png). Consume that null so the
                        // next asset stays aligned; it's not part of the content. Compressed buffers
                        // (CompressedLen > 0) are exactly CompressedLen bytes with no trailing null.
                        if (asset.CompressedLen == 0 && bufferContext.ReadByte() != 0)
                            throw new InvalidDataException($"Missing rawfile terminator at 0x{bufferContext.Position - 1:X}.");
                        return bytes;
                    });
                pointer.SetResult(value);
            });

        return asset;
    }
}

internal static class LocalizeReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        return new LocalizeEntry
        {
            Offset = context.Position,
            ValuePtr = GenericReader.ReadStringPointer(ref context),
            NamePtr = GenericReader.ReadStringPointer(ref context),
        };
    }
}

internal static class TechsetReader
{
    // Returns the concrete type (not BaseAsset) so MaterialReader can use it as a
    // ZoneValueReader<MaterialTechniqueSet>; the registry assignment relies on method-group
    // return-type covariance (MaterialTechniqueSet : BaseAsset).
    public static MaterialTechniqueSet Read(ref ZoneReadContext context)
    {
        var asset = new MaterialTechniqueSet
        {
            Offset = context.Position,
            NamePtr = GenericReader.ReadStringPointer(ref context),
            WorldVertexFormat = (MaterialWorldVertexFormat)context.ReadByte(),
            HasBeenUploaded = context.ReadByte() != 0,
            Unused = context.ReadBytes(2),
        };

        // Resolve each technique pointer in the LARGE block. Shared (offset) technique pointers
        // resolve to default; inline ones pull in the technique/pass/shader bodies (which the
        // multi-block engine reads from LARGE/TEMP), keeping the next asset aligned.
        for (var i = 0; i < asset.Techniques.Length; i++)
        {
            asset.Techniques[i] = context.ReadPointer<MaterialTechnique>();
            context.ResolvePointerInBlock(asset.Techniques[i], ZoneStreamBlock.Large, TechniqueReader.ResolveTechnique);
        }

        return asset;
    }
}

internal static class StringTableReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        var asset = new StringTable
        {
            Offset = context.Position,
            NamePtr = GenericReader.ReadStringPointer(ref context),
            ColumnCount = context.ReadInt32(),
            RowCount = context.ReadInt32(),
        };

        long count = (long)asset.ColumnCount * asset.RowCount;
        if (asset.ColumnCount < 0 || asset.RowCount < 0 || count > int.MaxValue)
            throw new InvalidDataException($"Invalid string table dimensions at 0x{asset.Offset:X}.");
        asset.StringsPtr = context.ReadPointer<StringTableCell[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<StringTableCell[]> pointer) =>
            {
                if (count > (pointerContext.Span.Length - pointerContext.Position) / 8)
                    throw new InvalidDataException($"Truncated string table at 0x{asset.Offset:X}.");
                var cells = ReadCells(ref pointerContext, (int)count);
                pointer.SetResult(cells);
            });

        return asset;
    }

    private static StringTableCell[] ReadCells(ref ZoneReadContext context, int count)
    {
        var cells = new StringTableCell[count];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = ReadCell(ref context);
        return cells;
    }

    private static StringTableCell ReadCell(ref ZoneReadContext context)
    {
        return new StringTableCell
        {
            StringPtr = GenericReader.ReadStringPointer(ref context),
            Hash = context.ReadInt32(),
        };
    }
}

internal static class LeaderboardReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        int id = context.ReadInt32();
        int count = context.ReadInt32();
        int xp = context.ReadInt32();
        int prestige = context.ReadInt32();
        if (context.ReadInt32() != (count == 0 ? 0 : -1) || count < 0)
            throw new InvalidDataException($"Invalid leaderboard columns at 0x{start:X}.");
        GenericReader.ResolveStringPointerNow(ref context, name);
        if (count > (context.Span.Length - context.Position) / 32)
            throw new InvalidDataException($"Truncated leaderboard columns at 0x{start:X}.");
        var columns = new LeaderboardColumn[count];
        context.Blocks?.LargeWalk?.InlineRows(context.Position, 32, columns);
        for (int i = 0; i < count; i++)
        {
            int offset = context.Position;
            var label = context.ReadPointer<string>();
            int columnId = context.ReadInt32();
            int property = context.ReadInt32();
            byte hidden = context.ReadByte();
            context.Skip(3);
            columns[i] = new(offset, label, columnId, property, hidden, context.ReadPointer<string>(),
                context.ReadInt32(), context.ReadInt32(), context.ReadInt32());
        }
        foreach (var column in columns)
        {
            GenericReader.ResolveStringPointerNow(ref context, column.Name);
            GenericReader.ResolveStringPointerNow(ref context, column.StatName);
        }
        return new Leaderboard(name, id, xp, prestige, columns) { Offset = start };
    }
}

internal delegate BaseAsset XAssetReader(ref ZoneReadContext context);

internal static class XAssetReaderRegistry
{
    private static readonly IReadOnlyDictionary<XAssetType, XAssetReader> Readers =
        new Dictionary<XAssetType, XAssetReader>
        {
            [XAssetType.PhysCollmap] = PhysicsReader.ReadCollmap,
            [XAssetType.XModelSurfs] = XSurfaceReader.Read,
            [XAssetType.PixelShader] = TechniqueReader.ReadPixelShader,
            [XAssetType.VertexShader] = TechniqueReader.ReadVertexShader,
            [XAssetType.Menu] = MenuReader.Read,
            [XAssetType.MapEnts] = CollisionMapReader.ReadMapEntities,
            [XAssetType.XAnim] = XAnimReader.Read,
            [XAssetType.PhysPreset] = PhysicsReader.ReadPreset,
            [XAssetType.XModel] = XModelReader.Read,
            [XAssetType.Fx] = FxReader.Read,
            [XAssetType.Image] = ImageReader.Read,
            [XAssetType.ImpactFx] = ReadImpactEffects,
            [XAssetType.LightDef] = ReadLight,
            [XAssetType.Tracer] = TracerReader.Read,
            [XAssetType.FxMap] = FxWorldReader.Read,
            [XAssetType.GfxMap] = GfxWorldHeader.Read,
            [XAssetType.ColMapSp] = CollisionMapReader.ReadSp,
            [XAssetType.GameMapSp] = CollisionMapReader.ReadGameMapSp,
            [XAssetType.Vehicle] = VehicleDef.Read,
            [XAssetType.SndDriverGlobals] = ReadSoundGlobals,
            [XAssetType.GameMapMp] = CollisionMapReader.ReadGameMap,
            [XAssetType.ColMapMp] = CollisionMapReader.Read,
            [XAssetType.ComMap] = ReadCommonWorld,
            [XAssetType.Sound] = SoundReader.Read,
            [XAssetType.SndCurve] = SoundReader.Curve,
            [XAssetType.LoadedSound] = SoundReader.Loaded,
            [XAssetType.LeaderboardDef] = LeaderboardReader.Read,
            [XAssetType.AddonMapEnts] = CollisionMapReader.ReadAddonEntities,
            [XAssetType.RawFile] = RawFileReader.Read,
            [XAssetType.Localize] = LocalizeReader.Read,
            [XAssetType.Techset] = TechsetReader.Read,
            [XAssetType.StringTable] = StringTableReader.Read,
            [XAssetType.MenuFile] = MenufileReader.Read,
            [XAssetType.StructuredDataDef] = StructuredDataReader.Read,
            [XAssetType.Weapon] = WeaponReader.Read,
            [XAssetType.Material] = MaterialReader.Read,
            [XAssetType.Font] = FontReader.Read, // 24-byte root; lets language zones walk past fonts to localize
        };

    private static BaseAsset ReadImpactEffects(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        int table = context.ReadInt32();
        GenericReader.ResolveStringPointerNow(ref context, name);
        if (table is not (0 or -1))
            throw new InvalidDataException($"Unsupported impact table at 0x{start:X}.");
        int offset = table == 0 ? -1 : context.Position;
        var slots = new ZonePointer<FxEffectDef>[table == 0 ? 0 : ImpactTable.RowCount * ImpactTable.SlotsPerRow];
        context.Blocks?.LargeWalk?.InlineRows(context.Position, 4, slots);
        for (int i = 0; i < slots.Length; i++)
            slots[i] = FxReader.ReadFxPointer(ref context);
        return new ImpactTable(name, offset, slots) { Offset = start };
    }

    private static BaseAsset ReadLight(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        var image = ImageReader.ReadImagePointer(ref context);
        byte sampler = context.ReadByte();
        context.Skip(3);
        int lookup = context.ReadInt32();
        GenericReader.ResolveStringPointerNow(ref context, name);
        return new LightDefinition(name, image, sampler, lookup) { Offset = start };
    }

    // IW4x describes a single XString. Require a local name until PS3 examples are available.
    private static BaseAsset ReadSoundGlobals(ref ZoneReadContext c)
    {
        int start = c.Position;
        var name = c.ReadPointer<string>();
        GenericReader.ResolveStringPointerNow(ref c, name);
        if (name.Raw != -1 || string.IsNullOrWhiteSpace(name.Result))
            throw new InvalidDataException($"Invalid sound globals name at 0x{start:X}.");
        return new SoundDriverGlobals(name) { Offset = start };
    }

    private static BaseAsset ReadCommonWorld(ref ZoneReadContext context)
    {
        int start = context.Position;
        var name = context.ReadPointer<string>();
        int inUse = context.ReadInt32();
        int count = context.ReadInt32();
        if (count < 0 || context.ReadInt32() != (count == 0 ? 0 : -1))
            throw new InvalidDataException($"Invalid ComWorld primary lights at 0x{start:X}.");
        GenericReader.ResolveStringPointerNow(ref context, name);
        int lights = context.Position;
        context.Skip(checked(count * 68));
        var entries = new WaWPrimaryLight[count];
        var names = new ZonePointer<string>[count];
        for (int i = 0; i < count; i++)
        {
            var row = context.Span.Slice(lights + i * 68, 68);
            uint pointer = BinaryPrimitives.ReadUInt32BigEndian(row[64..]);
            names[i] = new((int)pointer);
            context.Blocks?.LargeWalk?.Track(lights + i * 68 + 64, names[i], "Light definition name");
            GenericReader.ResolveStringPointerNow(ref context, names[i]);
            entries[i] = new(i, row[0], WaWGraphicsWorld.ReadVector(row[4..]), WaWGraphicsWorld.ReadVector(row[16..]),
                WaWGraphicsWorld.ReadVector(row[28..]), BinaryPrimitives.ReadSingleBigEndian(row[40..]),
                BinaryPrimitives.ReadSingleBigEndian(row[44..]), BinaryPrimitives.ReadSingleBigEndian(row[48..]),
                pointer, names[i].Result)
            {
                RecordOffset = lights + i * 68, CanUseShadowMap = row[1] != 0, Exponent = row[2],
                ExpandedCosine = BinaryPrimitives.ReadSingleBigEndian(row[52..]),
                RotationLimit = BinaryPrimitives.ReadSingleBigEndian(row[56..]),
                TranslationLimit = BinaryPrimitives.ReadSingleBigEndian(row[60..])
            };
        }
        return new CommonWorld(name, inUse, entries) { Offset = start, DefinitionNames = names };
    }

    public static bool TryGetReader(XAssetType type, out XAssetReader reader)
        => Readers.TryGetValue(type, out reader!);
}
