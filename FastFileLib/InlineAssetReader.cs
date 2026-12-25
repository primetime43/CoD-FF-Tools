using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Counts serialized children at the current stream position. Shared pointers consume no file bytes.</summary>
internal sealed partial class InlineAssetReader(byte[] data, GameVersion game, bool pc, bool wii)
{
    private const uint Inline = uint.MaxValue;
    private const uint Insert = Inline - 1;
    private int _cursor;
    private bool Mw2 => game == GameVersion.MW2;
    private bool Cod4 => game == GameVersion.CoD4;
    private bool WaWXbox => game == GameVersion.WaW && !pc && !wii;

    internal bool TryRead(string type, int start, out string name, out int end)
    {
        name = "";
        end = _cursor = start;
        try
        {
            if (WaWXbox && type is not ("menufile" or "sound")) return false;
            name = type switch
            {
                "sound" when WaWXbox => XboxSound(),
                "menufile" => Mw2 ? PcMenuList() : MenuList(),
                "stringtable" => StringTable(),
                "sndcurve" when Mw2 => Name(Take(136)),
                "techset" => TechniqueSet(),
                "material" => Material(),
                "image" when pc || wii => Image(),
                "com_map" when game == GameVersion.WaW => CommonWorld(),
                "xmodel" when game == GameVersion.WaW && pc => Model(),
                _ => ""
            };
            if (_cursor == start) return false;
            if (name.Length == 0 && (type is not ("material" or "techset") || !IsSharedString(Word(start))))
                return false;
            end = _cursor;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Unsupported or malformed inline asset.");
    }

    private int Take(long count, int stride = 1)
    {
        int start = _cursor;
        Require(count >= 0 && count <= (data.Length - start) / stride);
        _cursor += (int)count * stride;
        return start;
    }

    private uint Word(int p) => FastFileConstants.ReadUInt32(data, p, pc);
    private ushort Half(int p) => pc ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p))
        : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p));

    private bool IsSharedString(uint pointer) =>
        (pointer >> 28) == (Mw2 ? 3u : 8u) && (pointer & 0x0FFFFFFF) != 0;

    private string Text(uint pointer)
    {
        if (pointer != Inline) return "";
        int end = Array.IndexOf(data, (byte)0, _cursor);
        Require(end >= _cursor);
        int start = _cursor;
        _cursor = end + 1;
        return Encoding.Latin1.GetString(data, start, end - start);
    }

    internal bool TryReadLocalize(int start, out string name, out int end)
    {
        name = "";
        end = start;
        if (start > data.Length - 8) return false;
        uint value = Word(start), key = Word(start + 4);
        if (!pc && !wii && (value != Inline || key != Inline)) return false;
        if ((value != Inline && !IsSharedString(value)) || (key != Inline && !IsSharedString(key)))
            return false;
        int text = start + 8;
        if (value == Inline)
        {
            int terminator = Array.IndexOf(data, (byte)0, text);
            if (terminator < 0) return false;
            text = terminator + 1;
        }
        end = text;
        if (key != Inline) return true;
        int keyEnd = Array.IndexOf(data, (byte)0, text);
        if (keyEnd <= text) return false;
        name = Encoding.Latin1.GetString(data, text, keyEnd - text);
        end = keyEnd + 1;
        return true;
    }

    private string Name(int header)
    {
        string name = Text(Word(header));
        Require(name.Length != 0);
        return name;
    }

    private string PcMenuList()
    {
        var context = new Iw4.ZoneReadContext(data, _cursor, pc: true);
        var list = Iw4.MenufileReader.Read(ref context);
        context.ResolveQueued();
        _cursor = context.Position;
        return list.GetDisplayName ?? "";
    }

    private string StringTable()
    {
        int h = Take(16);
        string name = Name(h);
        uint columns = Word(h + 4), rows = Word(h + 8);
        Require(columns <= int.MaxValue && rows <= int.MaxValue && Word(h + 12) == Inline);
        int stride = Mw2 ? 8 : 4;
        int cells = Take((long)columns * rows, stride);
        int end = _cursor;
        for (int p = cells; p < end; p += stride) Text(Word(p));
        return name;
    }

    private string CommonWorld()
    {
        int h = Take(0x40);
        string name = Name(h);
        int lights = CountedArray(h + 8, 0x48);
        int lightsEnd = _cursor;
        for (int light = lights; light < lightsEnd; light += 0x48)
            Text(Word(light + 0x44));
        CountedArray(h + 0x20, 8);
        int grid = CountedArray(h + 0x38, 12);
        int gridEnd = _cursor;
        for (int entry = grid; entry < gridEnd; entry += 12)
            if (Word(entry + 8) != 0) Take(32);
        return name;
    }

    private int CountedArray(int field, int stride)
    {
        uint count = Word(field);
        Require(Word(field + 4) == (count == 0 ? 0 : Inline));
        return Take(count, stride);
    }

    private string TechniqueSet()
    {
        int size = Cod4 ? 0x74 : Mw2 ? 0xCC : wii ? 0xD8 : 0xF8;
        int h = Take(size);
        Require(Word(h) == Inline || IsSharedString(Word(h)));
        string name = Text(Word(h));
        Require(name.Length > 0 || Word(h) != Inline);
        // The final Wii word is runtime state. It is outside the technique pointer array.
        int end = h + size - (wii ? 4 : 0);
        for (int field = h + 12; field < end; field += 4)
        {
            uint pointer = Word(field);
            if (pointer != Inline)
            {
                Require(pointer == 0 || IsSharedString(pointer));
                continue;
            }
            int technique = Take(8);
            int count = Half(technique + 6);
            Require(count != 0 && (Word(technique) == Inline || IsSharedString(Word(technique))));
            int stride = Cod4 ? 84 : wii ? 28 : 20;
            int passes = Take(count, stride);
            for (int j = 0; j < count; j++)
                Pass(passes + j * stride);
            Text(Word(technique));
        }
        return name;
    }

    private void Pass(int p)
    {
        if (wii)
        {
            if (Word(p + 8) >= Insert) Text(Word(Take(8)));
            return;
        }
        if (Word(p) == Inline)
        {
            int decl = Take(Cod4 ? 64 : Mw2 ? 100 : 104);
            if (Mw2) Text(Word(decl));
        }
        // Xbox 360 CoD4 stores a shader per vertex format followed by the pixel shader.
        int counts = p + (Cod4 ? 72 : 12);
        for (int field = p + 4; field < counts; field += 4)
        {
            if (Word(field) < Insert) continue;
            int shader = Take(16);
            Text(Word(shader));
            if (Cod4)
            {
                if (Word(shader + 4) == Inline) Take(Half(shader + 12));
                if (Word(shader + 8) == Inline) Take(Half(shader + 14));
            }
            else if (Word(shader + 8) == Inline)
                Take(Half(shader + 12), 4);
        }
        int n = data[counts] + data[counts + 1] + data[counts + 2];
        if (Word(counts + (Cod4 ? 8 : 4)) != Inline) return;
        int args = Take(n, 8);
        for (int j = 0; j < n; j++)
        {
            int arg = args + j * 8;
            if (Half(arg) is 1 or 7 && Word(arg + 4) == Inline) Take(16);
        }
    }

    private string Material()
    {
        int header = Take(Cod4 ? 0x48 : game == GameVersion.WaW && pc ? 0x70 : 0x60);
        int pointers = _cursor - 16;
        int counts = pointers - (Mw2 ? 8 : Cod4 ? 6 : 5);
        Require(Word(header) == Inline || IsSharedString(Word(header)));
        string name = Text(Word(header));
        if (WaWXbox)
        {
            Require(!data.AsSpan(header + 4, 0x5C).ContainsAnyExcept((byte)0));
            return name;
        }
        for (int i = 0; i < 3; i++)
            Require((data[counts + i] == 0) == (Word(pointers + 4 + 4 * i) == 0));
        if (Word(pointers) >= Insert) TechniqueSet();
        if (Word(pointers + 4) == Inline)
        {
            int stride = Mw2 || Cod4 ? 12 : 16;
            int list = Take(data[counts], stride);
            int end = _cursor;
            for (int p = list; p < end; p += stride)
            {
                Require(data[p + 7] != 11); // Water uses a separate simulation structure.
                if (Word(p + stride - 4) >= Insert) Image();
            }
        }
        if (Word(pointers + 8) == Inline) Take(data[counts + 1], 32);
        if (Word(pointers + 12) == Inline) Take(data[counts + 2], 8);
        return name;
    }

    private string Image()
    {
        if (Cod4)
        {
            // Xbox 360 streamed 2D image and its load definition.
            int image = Take(0x28);
            Require(Word(image) == 3 && Word(image + 4) == Insert && Word(image + 24) == Inline);
            string imageName = Text(Word(image + 36));
            int loadDefinition = Take(0x44);
            Require(Word(loadDefinition + 12) == Inline);
            return imageName;
        }
        int h = Take(wii ? 0x54 : Mw2 ? 0x20 : 0x24);
        string name = Text(Word(_cursor - 4));
        if (wii)
        {
            if (Word(h + 0x44) == Inline) Take(Word(h + 0x38));
            if (Word(h + 0x10) == Inline) Take(28);
        }
        else if (Word(h + (Mw2 ? 0 : 4)) >= Insert)
        {
            int load = Take(16);
            Take(Word(load + 12));
        }
        return name;
    }

    private string XboxSound()
    {
        int h = Take(12);
        string name = Name(h);
        if (Word(h + 4) != Inline)
        {
            Require(Word(h + 8) == 0 || IsSharedString(Word(h + 4)));
            return name;
        }
        int aliases = Take(Word(h + 8), 0xB8);
        int end = _cursor;
        for (int p = aliases; p < end; p += 0xB8)
        {
            Text(Word(p));
            for (int field = p + 8; field <= p + 16; field += 4) Text(Word(field));
            if (Word(p + 20) != Inline) continue;
            int file = Take(20);
            Require(data[file] == 1);
            if (Word(file + 4) < Insert) continue;
            int loaded = Take(0xA0);
            Text(Word(loaded));
            if (Word(loaded + 4) == Inline) Take(Word(loaded + 8));
            if (Word(loaded + 156) == Inline) Take(Word(loaded + 152), 4);
        }
        return name;
    }

    private string Model()
    {
        int h = Take(0xE4);
        string name = Name(h);
        int bones = data[h + 4], children = bones - data[h + 5], surfaces = data[h + 6];
        Require(children >= 0);
        if (Word(h + 8) == Inline) Take(bones, 2);
        if (Word(h + 12) == Inline) Take(children);
        if (Word(h + 16) == Inline) Take(children, 8);
        if (Word(h + 20) == Inline) Take(children, 16);
        if (Word(h + 24) == Inline) Take(bones);
        if (Word(h + 28) == Inline) Take(bones, 32);
        if (Word(h + 32) == Inline)
        {
            int list = Take(surfaces, 64);
            for (int j = 0; j < surfaces; j++)
            {
                int s = list + j * 64;
                if (Word(s + 24) == Inline)
                    Take(Half(s + 16) + 3 * Half(s + 18) + 5 * Half(s + 20) + 7 * Half(s + 22), 2);
                if (Word(s + 28) == Inline) Take(Half(s + 2), 32);
                if (Word(s + 40) == Inline)
                {
                    int rigid = Take(Word(s + 36), 12);
                    int end = _cursor;
                    for (int p = rigid; p < end; p += 12)
                    {
                        if (Word(p + 8) != Inline) continue;
                        int tree = Take(40);
                        if (Word(tree + 28) != 0) Take(Word(tree + 24), 16);
                        if (Word(tree + 36) != 0) Take(Word(tree + 32), 2);
                    }
                }
                if (Word(s + 12) == Inline) Take(Half(s + 4), 6);
            }
        }
        if (Word(h + 36) == Inline)
        {
            int list = Take(surfaces, 4);
            for (int j = 0; j < surfaces; j++)
                if (Word(list + j * 4) >= Insert) Material();
        }
        if (Word(h + 0x98) == Inline)
        {
            int list = Take(Word(h + 0x9C), 44);
            int end = _cursor;
            for (int p = list; p < end; p += 44)
                if (Word(p) == Inline) Take(Word(p + 4), 48);
        }
        if (Word(h + 0xA4) != 0) Take(bones, 40);
        if (Word(h + 0xD4) >= Insert)
        {
            int preset = Take(0x30);
            Text(Word(preset));
            Text(Word(preset + 0x1C));
        }
        for (int p = h + 0xD8; p <= h + 0xDC; p += 4)
            if (Word(p) == Inline) PhysicsGeometry();
        Require(Word(h + 0xE0) < Insert);
        return name;
    }

    private void PhysicsGeometry()
    {
        int h = Take(20);
        int entries = CountedArray(h, 68);
        int end = _cursor;
        for (int p = entries; p < end; p += 68)
        {
            if (Word(p) != Inline) continue;
            int brush = Take(96);
            uint sides = Word(brush + 28);
            if (Word(brush + 32) == Inline)
            {
                int list = Take(sides, 12);
                int listEnd = _cursor;
                for (int side = list; side < listEnd; side += 12)
                    if (Word(side) == Inline) Take(20);
            }
            if (Word(brush + 48) == Inline) Take(Word(brush + 80));
            if (Word(brush + 76) == Inline) Take(Word(brush + 72), 12);
            if (Word(brush + 84) == Inline) Take(sides, 20);
        }
    }
}
