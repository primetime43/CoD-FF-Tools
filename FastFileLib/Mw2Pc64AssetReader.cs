using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Steam IW4 loader. File bytes are contiguous even when the
/// destination structures are aligned. Packed pointers consume no inline data.</summary>
internal sealed partial class Mw2Pc64AssetReader(byte[] data, int end)
{
    private const ulong Inline = ulong.MaxValue;
    private int pos;

    private Mw2Pc64RawFileEditor.Trace? trace;

    internal static IEnumerable<ZoneAssetBody> Read(byte[] zone, int table, int count,
        Mw2Pc64RawFileEditor.Trace? trace = null)
    {
        int stride = Mw2Pc64ZoneLayout.Layout.RecordSize;
        if (!Mw2Pc64ZoneLayout.TryGetPayloadEnd(zone, out int limit) || table < 0 ||
            count > (limit - table) / stride) yield break;
        var reader = new Mw2Pc64AssetReader(zone, limit) { pos = table + count * stride, trace = trace };
        long pool = (table - Mw2Pc64ZoneLayout.Layout.HeaderSize + 3L) & ~3L;
        reader.Anchor(pool + count * stride);
        for (int i = 0; i < count; i++)
        {
            int slot = table + i * stride;
            if (!Mw2Pc64ZoneLayout.TryReadPoolRecord(zone, slot, out uint type)) yield break;
            ZoneAssetBody body;
            try { body = reader.Asset(slot, type); }
            catch (InvalidDataException) { yield break; } // Never resynchronize inside a payload.
            if (i == count - 1 && reader.pos != limit) yield break;
            if (type == 9 && body.Name != null && pool + count * stride <= reader.U(0x14))
                reader.techniqueNames[(ulong)(Block3 + pool + i * stride + 8 + 1)] = body.Name;
            yield return body;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException();
    }

    private int Take(int count, int stride = 1)
    {
        Require(count >= 0 && count <= (end - pos) / stride);
        int start = pos;
        pos += count * stride;
        return start;
    }

    // Field offsets always belong to a previously consumed header or array.
    private int U(int a) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(a));
    private float Float(int a) => BitConverter.Int32BitsToSingle(U(a));
    private int H(int a) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(a));
    private ulong Ptr(int a) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(a));
    private bool HasData(int a)
    {
        ulong value = Ptr(a);
        if (value >= Inline - 1) return true;
        Require(value < 0x80000000); // packed offset into one of eight zone blocks
        if (value >> 28 == 3) trace?.Pointers.Add(a);
        return false;
    }

    private int ArrayAt(int field, int count, int stride, int alignment = 4)
    {
        Require(count >= 0 && (count == 0 || Ptr(field) != 0));
        if (!HasData(field)) return -1;
        int start = Take(count, stride);
        if (alignment > 0) Allocate(pos - start, alignment);
        return start;
    }

    private string? Text(int field, bool track = true)
    {
        if (!HasData(field)) return SharedString(Ptr(field));
        int start = pos;
        int nul = Array.IndexOf(data, (byte)0, start, end - start);
        Require(nul >= 0);
        pos = nul + 1;
        if (track) RememberString(start, nul - start);
        return Encoding.UTF8.GetString(data, start, nul - start);
    }

    private ZoneAssetBody Asset(int slot, uint type)
    {
        int start = pos;
        WaWLocalizedText? localized = null;
        WaWSoundAliasList? sound = null;
        WaWPrimaryLight[]? lights = null;
        WaWModel? model = null;
        WaWModelMaterial? material = null;
        WaWGraphicsWorld? graphics = null;
        WaWNavigationGraph? graph = null;
        WaWMapEntities? entities = null;
        string? baseName = null;
        materialDetails.Clear();
        string? name;
        bool full = false;
        bool sharedFooter = false, editable = false, canResize = false;
        Require(end - start >= 8 && Ptr(start) != 0);
        if (type is not (27 or 36 or 11 or 9)) virtualOffset = null;
        switch (type)
        {
            case 4: name = Model(out model); break;
            case 5: material = Material(); name = material.Value.Name; break;
            case 9: name = TechSet(); break;
            case 11:
                name = Sound(out sound);
                full = HasSoundMetadata(name, sound);
                break;
            case 14: name = ClipMap(out entities); break;
            case 16: name = CommonWorld(out lights); break;
            case 17: name = GameWorld(out graph); break;
            case 20:
                int fx = Take(176);
                Require(data.AsSpan(fx + 8, 32).IndexOfAnyExcept((byte)0) < 0 &&
                    data.AsSpan(fx + 42, 134).IndexOfAnyExcept((byte)0) < 0);
                name = Text(fx);
                break;
            case 21: name = GraphicsWorld(out graphics, out baseName); break;
            case 27:
                int loc = Take(16);
                Require(Ptr(loc + 8) != 0);
                int value = pos;
                if (HasData(loc)) Text(loc);
                int valueLength = pos - value - 1;
                int key = pos;
                name = Text(loc + 8);
                if (!string.IsNullOrEmpty(name))
                {
                    if (pos == key) key = strings[Ptr(loc + 8)].Start;
                    if (valueLength >= 0)
                        localized = new(value, valueLength, key, null, false);
                    else if (strings.TryGetValue(Ptr(loc), out var source) && source.Start >= 0 && source.Start < loc)
                        localized = new(source.Start, source.Length, key, (uint)Ptr(loc), true);
                    full = localized != null;
                }
                break;
            case 36:
                int raw = Take(24);
                int compressed = U(raw + 8), size = U(raw + 12);
                Require(compressed >= 0 && size >= 0 && size < int.MaxValue && HasData(raw + 16));
                name = Text(raw);
                if (trace != null && virtualOffset is long address)
                    trace.Buffers[raw] = (int)address;
                int payload = Take(compressed > 0 ? compressed : size + 1);
                Allocate(pos - payload, 1);
                Require(compressed > 0 || data[pos - 1] == 0);
                sharedFooter = name == null && size == 0 && compressed == 0 && pos == end &&
                    Ptr(raw) >> 28 == 3 && ((int)Ptr(raw) & 0x0FFFFFFF) - 1 is >= 0 and var offset &&
                    offset < U(0x14);
                if (HasData(raw) && name is { Length: > 0 } &&
                    RawFileScanner.ReadMw2Pc64(data, raw, pos, name) is { } file)
                {
                    full = true;
                    editable = Ptr(raw) == Inline && Ptr(raw + 16) == Inline && !name.StartsWith(',') &&
                        Path.GetExtension(name).Length > 0 && Mw2Pc64RawFileEditor.IsText(file.Data);
                    canResize = editable && virtualOffset.HasValue;
                }
                break;
            default: throw new InvalidDataException();
        }
        string detail = full ? "64-bit decoded" : "64-bit range verified";
        if (sound != null && full) detail = "64-bit sound metadata decoded";
        if (localized?.TextPointer is uint shared) detail += $" (shared text 0x{shared:X8})";
        if (name == null) detail += $" (unresolved name 0x{Ptr(start + (type == 27 ? 8 : 0)):X})";
        else if (type == 27 && !full) detail += $" (unresolved text 0x{Ptr(start):X})";
        return new(slot, type, start, pos, name, Verified: true, Full: full, Editable: editable, Detail: detail)
        {
            LocalizedText = localized, HasSharedFooterName = sharedFooter, CanResizeRawFile = canResize,
            Iw4Preview = sound == null && lights == null && model == null && material == null &&
                graphics == null && graph == null && entities == null ? null :
                new WaWAssetRange(slot, type, start, pos) {
                    Name = name ?? baseName, Sound = sound, PrimaryLights = lights, Model = model, Material = material,
                    GraphicsWorld = graphics, Navigation = graph, MapEntities = entities,
                    UnresolvedNamePointer = name == null ? (uint)Ptr(start) : null,
                    MaterialDetails = materialDetails.Count == 0 ? null : materialDetails.ToArray()
                }
        };
    }
}
