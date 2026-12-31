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
        // Offset (deduplicated/shared) strings are left unresolved — like the reference reader.
        // Resolving them correctly requires demultiplexing the zone into the 7 block streams and
        // indexing block[offset]; the file position is NOT a simple base+offset formula (a pointer
        // refers to runtime block memory, and an asset is split across VIRTUAL/LARGE blocks).
        // See docs/MW2_PS3_Pointer_Fixup_Comparison.md.
        return resolve
            ? context.ReadPointer<string>(ReadStringPointerValue)
            : context.ReadPointer<string>();
    }

    public static void ReadStringPointerValue(ref ZoneReadContext context, ZonePointer<string> pointer)
    {
        pointer.SetResult(context.ReadPointerValue(pointer, ReadCString));
    }

    public static string ReadCString(ref ZoneReadContext context) => context.ReadCString();

    public static ZonePointer<ZonePointer<string>[]> ReadStringPointerArrayPointer(ref ZoneReadContext context, int count)
    {
        var pointer = context.ReadPointer<ZonePointer<string>[]>();
        context.ResolveInlinePointer(pointer,
            (ref ZoneReadContext pc, ZonePointer<ZonePointer<string>[]> p) =>
            {
                var values = new ZonePointer<string>[Math.Max(0, count)];
                for (var i = 0; i < values.Length; i++)
                    values[i] = pc.ReadPointer<string>();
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

        asset.StringsPtr = context.ReadPointer<StringTableCell[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<StringTableCell[]> pointer) =>
            {
                var valueCount = asset.ColumnCount * asset.RowCount;
                var cells = ReadCells(ref pointerContext, valueCount);
                pointer.SetResult(cells);
            });

        return asset;
    }

    private static StringTableCell[] ReadCells(ref ZoneReadContext context, int count)
    {
        var cells = new StringTableCell[Math.Max(0, count)];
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

internal sealed class NamedAsset(XAssetType type, string? name) : BaseAsset(type)
{
    public override string? GetDisplayName => name;
}

internal static class LeaderboardReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        int namePointer = context.ReadInt32();
        context.Skip(4);
        int count = context.ReadInt32();
        context.Skip(8);
        if (context.ReadInt32() != (count == 0 ? 0 : -1) || count < 0 || count > context.Span.Length / 32)
            throw new InvalidDataException($"Invalid leaderboard columns at 0x{start:X}.");
        string? name = namePointer == -1 ? context.ReadCString() : null;
        int columns = context.Position;
        context.Skip(count * 32);
        for (int i = 0; i < count; i++)
        {
            var column = context.Span.Slice(columns + i * 32, 32);
            if (BinaryPrimitives.ReadInt32BigEndian(column) == -1) context.ReadCString();
            if (BinaryPrimitives.ReadInt32BigEndian(column[16..]) == -1) context.ReadCString();
        }
        return new NamedAsset(XAssetType.LeaderboardDef, name) { Offset = start };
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
            [XAssetType.AddonMapEnts] = AddonMapEntsReader.Read,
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
        if (table == -1)
        {
            // PS3 code_post_gfx_mp has 15 rows of 35 effect slots.
            for (int i = 0; i < 15 * 35; i++)
                FxReader.ReadFxPointer(ref context);
        }
        else if (table != 0)
            throw new InvalidDataException($"Unsupported impact table at 0x{start:X}.");
        return new NamedAsset(XAssetType.ImpactFx, name.Result) { Offset = start };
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
        string? name = c.ReadInt32() == -1 ? c.ReadCString() : null;
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException($"Invalid sound globals name at 0x{start:X}.");
        return new NamedAsset(XAssetType.SndDriverGlobals, name) { Offset = start };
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
        for (int i = 0; i < count; i++)
        {
            var row = context.Span.Slice(lights + i * 68, 68);
            uint pointer = BinaryPrimitives.ReadUInt32BigEndian(row[64..]);
            entries[i] = new(i, row[0], WaWGraphicsWorld.ReadVector(row[4..]), WaWGraphicsWorld.ReadVector(row[16..]),
                WaWGraphicsWorld.ReadVector(row[28..]), BinaryPrimitives.ReadSingleBigEndian(row[40..]),
                BinaryPrimitives.ReadSingleBigEndian(row[44..]), BinaryPrimitives.ReadSingleBigEndian(row[48..]),
                pointer, pointer == uint.MaxValue ? context.ReadCString() : null)
            {
                RecordOffset = lights + i * 68, CanUseShadowMap = row[1] != 0, Exponent = row[2],
                ExpandedCosine = BinaryPrimitives.ReadSingleBigEndian(row[52..]),
                RotationLimit = BinaryPrimitives.ReadSingleBigEndian(row[56..]),
                TranslationLimit = BinaryPrimitives.ReadSingleBigEndian(row[60..])
            };
        }
        return new CommonWorld(name, inUse, entries) { Offset = start };
    }

    public static bool TryGetReader(XAssetType type, out XAssetReader reader)
        => Readers.TryGetValue(type, out reader!);
}
