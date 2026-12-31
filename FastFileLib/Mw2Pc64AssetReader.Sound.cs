using FastFileLib.Iw4;
using System.Numerics;

namespace FastFileLib;

internal sealed partial class Mw2Pc64AssetReader
{
    private readonly Dictionary<ulong, WaWSoundFile> files = [];
    private readonly Dictionary<ulong, WaWLoadedSound> loaded = [];
    private readonly Dictionary<ulong, SoundCurve> curves = [];
    private readonly Dictionary<ulong, SpeakerMap> maps = [];

    private ulong Address(int bytesBack) => virtualOffset is long offset && offset >= bytesBack
        ? (ulong)(Block3 + offset - bytesBack + 1) : 0;

    private ZonePointer<T> Link<T>(int field, T? result) where T : class
    {
        var pointer = new ZonePointer<T>(unchecked((int)Ptr(field)));
        if (result != null) pointer.SetResult(result);
        return pointer;
    }

    // Completeness describes the alias definition. A named external clip or
    // stream is a complete link even though the sample bytes live elsewhere.
    private static bool HasSoundMetadata(string? name, WaWSoundAliasList list)
    {
        if (string.IsNullOrEmpty(name) || list.Aliases.Count != list.DeclaredCount || list.Aliases.Count == 0)
            return false;
        foreach (var row in list.Aliases)
        {
            if (row.Name != name || row.Iw4Details is not { } details ||
                details.Strings.Any(s => s.Raw != 0 && !s.IsResolved) ||
                (details.Curve.Raw != 0 && details.Curve.Result?.Name.IsResolved != true) ||
                (details.Speakers.Raw != 0 && details.Speakers.Result?.Name.IsResolved != true))
                return false;
            if (row.FilePointer == 0) continue;
            if (row.File is not { Name.Length: > 0 } file) return false;
            if (file.Type == 2)
            {
                if (file.DirectoryPointer != 0 && file.Directory == null) return false;
            }
            else if (file.Loaded == null || (file.Loaded.DataSize == 0
                ? !file.Name.StartsWith(',') : file.EmbeddedBytes != file.Loaded.DataSize)) return false;
        }
        return true;
    }

    private string? Sound(out WaWSoundAliasList preview)
    {
        int list = Take(24);
        int nameStart = pos;
        int count = U(list + 16);
        string? name = Text(list, track: false);
        // The first alias points back to the list name. Its address also
        // provides an independent block cursor after untracked asset types.
        if (pos > nameStart && count > 0 && HasData(list + 8) && end - pos >= 136 && Ptr(pos) >> 28 == 3)
            Anchor((long)Ptr(pos) - Block3 - 1);
        if (pos > nameStart) RememberString(nameStart, pos - nameStart - 1);
        int aliases = ArrayAt(list + 8, count, 136);
        var rows = new WaWSoundAlias[aliases < 0 ? 0 : count];
        preview = new((uint)count, (uint)Ptr(list + 8), rows);
        ulong baseAddress = Address(rows.Length * 136);
        for (int i = 0; i < rows.Length; i++)
        {
            int row = aliases + i * 136;
            var fields = new ZonePointer<string>[5];
            for (int k = 0; k < fields.Length; k++)
            {
                int field = row + k * 8;
                fields[k] = Link(field, Text(field));
            }
            var file = SoundFile(row + 40);
            var curve = Curve(row + 104, baseAddress == 0 ? 0 : baseAddress + (ulong)(i * 136 + 104));
            var speakers = Speakers(row + 128);
            rows[i] = new(row, fields[0].Result, Float(row + 52), Float(row + 56),
                Float(row + 60), Float(row + 64), (uint)U(row + 80), (uint)Ptr(row + 40), file)
            {
                NamePointer = (uint)Ptr(row), Subtitle = fields[1].Result, SecondaryAlias = fields[2].Result,
                ChainAlias = fields[3].Result, Sequence = (uint)U(row + 48),
                DistanceMin = Float(row + 68), DistanceMax = Float(row + 72),
                SlavePercentage = Float(row + 84), Probability = Float(row + 88),
                LfePercentage = Float(row + 92), CenterPercentage = Float(row + 96),
                StartDelay = (uint)U(row + 100), VolumeFalloffCurve = (uint)Ptr(row + 104),
                EnvelopeMin = Float(row + 112), EnvelopeMax = Float(row + 116),
                EnvelopePercentage = Float(row + 120), SpeakerMap = (uint)Ptr(row + 128),
                Iw4Details = new(Float(row + 76), fields[4], Link(row + 104, curve), Link(row + 128, speakers))
                    { Strings = fields, File = Link(row + 40, file) }
            };
        }
        return name;
    }

    private WaWSoundFile? SoundFile(int field)
    {
        if (!HasData(field)) return files.GetValueOrDefault(Ptr(field));
        int file = Take(24);
        Allocate(24, 4);
        ulong address = Address(24);
        WaWSoundFile result;
        if (data[file] == 1)
        {
            var audio = loaded.GetValueOrDefault(Ptr(file + 8));
            if (HasData(file + 8))
            {
                int sound = Take(64);
                if (Ptr(file + 8) == Inline - 1) Allocate(8, 8);
                string? name = Text(sound);
                if (Ptr(sound + 56) == Inline - 1) Allocate(8, 8);
                int size = U(sound + 32);
                int offset = ArrayAt(sound + 56, size, 1, alignment: 0);
                var format = new Mw2PcPcmFormat(H(sound + 8), H(sound + 10), U(sound + 12),
                    U(sound + 16), H(sound + 20), H(sound + 22));
                bool valid = offset >= 0 && format.Accepts(size);
                audio = new(name, (uint)Ptr(sound), valid ? (uint)size : null, valid ? offset : null)
                {
                    HeaderOffset = sound, DataSize = (uint)size, BufferPointer = (uint)Ptr(sound + 56),
                    Pcm = valid ? format : null
                };
                if (address != 0) loaded.TryAdd(address + 8, audio);
            }
            result = new(1, null, audio?.Name, audio?.EmbeddedBytes)
            {
                Exists = data[file + 1] != 0, Loaded = audio, EmbeddedOffset = audio?.EmbeddedOffset,
                LoadedSoundPointer = (uint)Ptr(file + 8)
            };
        }
        else
        {
            Require(data[file] == 2);
            result = new(2, Text(file + 8), Text(file + 16), null)
            {
                Exists = data[file + 1] != 0, DirectoryPointer = (uint)Ptr(file + 8),
                NamePointer = (uint)Ptr(file + 16)
            };
        }
        if (address != 0) files.TryAdd(address, result);
        return result;
    }

    private SoundCurve? Curve(int field, ulong slot)
    {
        if (!HasData(field)) return curves.GetValueOrDefault(Ptr(field));
        int curve = Take(144);
        var name = Link(curve, Text(curve));
        int count = H(curve + 8);
        Require(count <= 16);
        var knots = new Vector2[count];
        for (int i = 0; i < count; i++)
            knots[i] = new(Float(curve + 12 + 8 * i), Float(curve + 16 + 8 * i));
        var result = new SoundCurve(name, knots);
        if (slot != 0) curves.TryAdd(slot, result);
        return result;
    }

    private SpeakerMap? Speakers(int field)
    {
        if (!HasData(field)) return maps.GetValueOrDefault(Ptr(field));
        int map = Take(80);
        Allocate(80, 4);
        ulong address = Address(80);
        var name = Link(map + 8, Text(map + 8));
        var routes = new Mw2PcSpeakerRoute[4][];
        for (int i = 0; i < routes.Length; i++)
        {
            int k = map + 16 + i * 16;
            int count = U(k);
            int start = ArrayAt(k + 8, count, 8);
            Require(count == 0 || start >= 0);
            routes[i] = new Mw2PcSpeakerRoute[count];
            for (int j = 0; j < routes[i].Length; j++)
                routes[i][j] = new((uint)U(start + 8 * j), Float(start + 8 * j + 4));
        }
        var result = new SpeakerMap(data[map] != 0, name, []) { PcRoutes = routes };
        if (address != 0) maps.TryAdd(address, result);
        return result;
    }
}
