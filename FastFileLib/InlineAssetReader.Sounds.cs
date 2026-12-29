using FastFileLib.GameDefinitions;

namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    internal WaWSoundAliasList? PreviewSound { get; private set; }
    internal WaWSoundDriverGlobals? PreviewDriver { get; private set; }

    private string WaWSound()
    {
        int h = Temporary(12);
        string name = Name(h, allowShared: wii);
        uint pointer = Word(h + 4), count = Word(h + 8);
        int stride = wii ? 0x74 : 0xB8;
        Block?.ArrayPointer(h + 4, "sound aliases", count, stride);
        if (pointer != Inline)
        {
            Require(pointer == 0 && count == 0 || IsSharedPointer(pointer));
            if (collectPreviews) PreviewSound = new(count, pointer, []);
            return name;
        }
        int aliases = Take(count, stride, kind: "sound aliases");
        int end = _cursor;
        List<WaWSoundAlias>? rows = collectPreviews ? new((int)count) : null;
        for (int p = aliases; p < end; p += stride)
        {
            string? alias = TextField(p, out _);
            string? subtitle = TextField(p + 8, out var subtitleSource);
            string? secondary = TextField(p + 12, out var secondarySource);
            string? chain = TextField(p + 16, out var chainSource);
            Block?.NamedAsset(CoD5AssetTypePS3.sound, secondarySource, lookup: true);
            Block?.NamedAsset(CoD5AssetTypePS3.sound, chainSource, lookup: true);
            uint sound = Pointer(p + 20, "sound file");
            Require(sound is 0 or Inline || IsSharedPointer(sound));
            var file = sound == Inline ? SoundFile() : null;
            rows?.Add(WaWSoundAlias.Read(data.AsSpan(p, stride), pc ? Platform.PC : wii ? Platform.Wii : Platform.Xbox360,
                p, alias, subtitleSource, secondarySource, chainSource, file) with { Subtitle = subtitle, SecondaryAlias = secondary, ChainAlias = chain });
        }
        if (rows != null) PreviewSound = new(count, pointer, rows.AsReadOnly());
        return name;
    }

    private WaWSoundFile? SoundFile()
    {
        int file = Take(20, kind: "sound file");
        byte kind = data[file];
        bool exists = data[file + 1] != 0;
        uint value = Word(file + 4);
        if (kind == 1)
        {
            Block?.Pointer(file + 4, "loaded sound", asset: true);
            var loaded = value >= Insert ? LoadedSound() : null;
            if (!collectPreviews) return null;
            return new(kind, null, loaded?.Name, loaded?.EmbeddedBytes)
            {
                Exists = exists, LoadedSoundPointer = value, Loaded = loaded,
                NamePointer = loaded?.NamePointer ?? 0, EmbeddedOffset = loaded?.EmbeddedOffset
            };
        }

        Require(kind == 2 || (pc || wii) && kind == 3);
        string? directory = TextField(file + 8, out var dir);
        string? name = TextField(file + 12, out var path);
        uint pointer = Pointer(file + 16, "primed sound");
        WaWPrimedSound? prime = null;
        if (kind == 3) Require(pointer != 0);
        if (pointer >= Insert)
        {
            Require(kind == 3);
            WaWMenuText source = default;
            string? label = pc ? TextField(Take(4, kind: "primed sound"), out source) : null;
            int header = Take(8, kind: pc ? null : "primed sound");
            uint size = Word(header + 4);
            int offset = InlineArray(header, size, 1, alignment: 0);
            if (collectPreviews) prime = new(source.Pointer, label, Word(header), size, offset < 0 ? null : offset);
        }
        if (!collectPreviews) return null;
        return new(kind, directory, name, prime?.Offset != null ? prime.Size : null)
        {
            Exists = exists, StreamHash = value, PrimePointer = pointer, Prime = prime,
            DirectoryPointer = dir.Pointer, NamePointer = path.Pointer, EmbeddedOffset = prime?.Offset
        };
    }

    private WaWLoadedSound? LoadedSound()
    {
        int header = Temporary(pc ? 12 : wii ? 0xA8 : 0xA0);
        string? name = TextField(header, out var source);
        Block?.NamedAsset(CoD5AssetTypePS3.loaded_sound, source);
        if (pc) Require(name is { Length: > 0 } || IsSharedPointer(source.Pointer));
        int buffer = header + (wii ? 0xA4 : 4);
        uint size = Word(header + (wii ? 4 : 8));
        int offset = InlineArray(buffer, size, 1, shared: wii, alignment: wii ? 32 : 0);
        if (WaWXbox) InlineArray(header + 156, Word(header + 152), 4);
        if (!collectPreviews) return null;
        return new(name, source.Pointer, offset < 0 ? null : size, offset < 0 ? null : offset)
        {
            HeaderOffset = header, DataSize = size, BufferPointer = Word(buffer)
        };
    }
}
