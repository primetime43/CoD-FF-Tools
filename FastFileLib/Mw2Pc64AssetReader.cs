using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Read-only Steam IW4 loader. File bytes are contiguous even when the
/// destination structures are aligned. Packed pointers consume no inline data.</summary>
internal sealed partial class Mw2Pc64AssetReader(byte[] data, int end)
{
    private const ulong Inline = ulong.MaxValue;
    private int pos;

    internal static IEnumerable<ZoneAssetBody> Read(byte[] zone, int table, int count)
    {
        int stride = Mw2Pc64ZoneLayout.Layout.RecordSize;
        if (!Mw2Pc64ZoneLayout.TryGetPayloadEnd(zone, out int limit) || table < 0 ||
            count > (limit - table) / stride) yield break;
        var reader = new Mw2Pc64AssetReader(zone, limit) { pos = table + count * stride };
        for (int i = 0; i < count; i++)
        {
            int slot = table + i * stride;
            if (!Mw2Pc64ZoneLayout.TryReadPoolRecord(zone, slot, out uint type)) yield break;
            ZoneAssetBody body;
            try { body = reader.Asset(slot, type); }
            catch (InvalidDataException) { yield break; } // Never resynchronize inside a payload.
            if (i == count - 1 && reader.pos != limit) yield break;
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
    private int H(int a) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(a));
    private ulong Ptr(int a) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(a));
    private bool HasData(int a)
    {
        ulong value = Ptr(a);
        if (value >= Inline - 1) return true;
        Require(value < 0x80000000); // packed offset into one of eight zone blocks
        return false;
    }

    private int ArrayAt(int field, int count, int stride)
    {
        Require(count >= 0 && (count == 0 || Ptr(field) != 0));
        return HasData(field) ? Take(count, stride) : -1;
    }

    private string? Text(int field)
    {
        if (!HasData(field)) return null;
        int start = pos;
        int nul = Array.IndexOf(data, (byte)0, start, end - start);
        Require(nul >= 0);
        pos = nul + 1;
        return Encoding.UTF8.GetString(data, start, nul - start);
    }

    private ZoneAssetBody Asset(int slot, uint type)
    {
        int start = pos;
        WaWLocalizedText? localized = null;
        string? name;
        bool full = false;
        bool sharedFooter = false;
        Require(end - start >= 8 && Ptr(start) != 0);
        switch (type)
        {
            case 4: name = Model(); break;
            case 5: name = Material(); break;
            case 9: name = TechSet(); break;
            case 11: name = Sound(); break;
            case 14: name = ClipMap(); break;
            case 16: name = CommonWorld(); break;
            case 17: name = GameWorld(); break;
            case 20:
                int fx = Take(176);
                Require(data.AsSpan(fx + 8, 32).IndexOfAnyExcept((byte)0) < 0 &&
                    data.AsSpan(fx + 42, 134).IndexOfAnyExcept((byte)0) < 0);
                name = Text(fx);
                break;
            case 21: name = GraphicsWorld(); break;
            case 27:
                int loc = Take(16);
                Require(Ptr(loc + 8) != 0);
                int value = pos;
                Text(loc);
                int key = pos;
                name = Text(loc + 8);
                if (key > value && !string.IsNullOrEmpty(name))
                {
                    localized = new(value, key - value - 1, key, null, false);
                    full = true;
                }
                break;
            case 36:
                int raw = Take(24);
                int compressed = U(raw + 8), size = U(raw + 12);
                Require(compressed >= 0 && size >= 0 && size < int.MaxValue && HasData(raw + 16));
                name = Text(raw);
                Take(compressed > 0 ? compressed : size + 1);
                Require(compressed > 0 || data[pos - 1] == 0);
                sharedFooter = name == null && size == 0 && compressed == 0 && pos == end &&
                    Ptr(raw) >> 28 == 3 && ((int)Ptr(raw) & 0x0FFFFFFF) - 1 is >= 0 and var offset &&
                    offset < U(0x14);
                full = name is { Length: > 0 } && RawFileScanner.ReadMw2Pc64(data, raw, pos, name) != null;
                break;
            default: throw new InvalidDataException();
        }
        string detail = full ? "64-bit decoded" : "64-bit range verified";
        if (name == null) detail += $" (unresolved name 0x{Ptr(start + (type == 27 ? 8 : 0)):X})";
        else if (type == 27 && !full) detail += $" (unresolved text 0x{Ptr(start):X})";
        return new(slot, type, start, pos, name, Verified: true, Full: full, Detail: detail)
            { LocalizedText = localized, HasSharedFooterName = sharedFooter };
    }

    private string? Sound()
    {
        int list = Take(24);
        string? name = Text(list);
        int count = U(list + 16);
        int aliases = ArrayAt(list + 8, count, 136);
        for (int i = 0; aliases >= 0 && i < count; i++)
        {
            int alias = aliases + i * 136;
            for (int k = 0; k < 5; k++) Text(alias + k * 8);
            if (HasData(alias + 40))
            {
                int file = Take(24);
                if (data[file] == 1)
                {
                    if (HasData(file + 8))
                    {
                        int sound = Take(64);
                        Text(sound);
                        ArrayAt(sound + 56, U(sound + 32), 1);
                    }
                }
                else
                {
                    Require(data[file] == 2);
                    Text(file + 8);
                    Text(file + 16);
                }
            }
            if (HasData(alias + 104)) Text(Take(144)); // falloff curve
            if (HasData(alias + 128))
            {
                int map = Take(80);
                Text(map + 8);
                for (int k = map + 16; k < map + 80; k += 16)
                    ArrayAt(k + 8, U(k), 8);
            }
        }
        return name;
    }
}
