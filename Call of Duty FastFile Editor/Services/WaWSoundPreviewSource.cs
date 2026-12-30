using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Services;

internal sealed class WaWSoundPreviewSource(byte[] zone, string? fastFilePath, Platform target)
{
    public Platform Target => target;
    public bool SupportsPacks => target == Platform.PS3;
    public string Extension => target switch
    {
        Platform.PS3 => "mp3",
        Platform.Xbox360 => "xma",
        _ => "wav"
    };

    public byte[] Zone { get; } = zone;
    public bool IsIw4 { get; init; }
    public string? SoundPackPath { get; set; }

    public OpenFileDialog CreatePackDialog() => IsIw4
        ? new OpenFileDialog { Title = "Choose the matching MW2 PS3 sound archive", Filter = "Sound archive|*.*" }
        : new OpenFileDialog { Title = "Choose a WaW Sound Pack", Filter = "Sound Packs (*.pak)|*.pak" };

    public (ReadOnlyMemory<byte> Data, string Source, bool IsPartial) ReadAudio(WaWSoundFile file, string? audioPath,
        IReadOnlyList<string>? soundPacks = null)
    {
        if (file.Iw4Stream is { } range)
        {
            if (SoundPackPath == null)
                return (default, $"Choose the MW2 PS3 archive for stream {range.Archive}.", false);
            using var archive = File.OpenRead(SoundPackPath);
            return (RequireMp3(range.Read(archive)), $"Inferred range in {Path.GetFileName(SoundPackPath)}", false);
        }
        if (SupportsPacks && audioPath != null && file.Type is 2 or 3)
        {
            foreach (string path in soundPacks ?? GetSoundPacks())
            {
                try
                {
                    using var pack = File.OpenRead(path);
                    if (WaWSoundPack.ReadMp3(pack, audioPath) is { } data)
                        return (RequireMp3(data), Path.GetFileName(path), false);
                }
                catch (IOException) when (path != SoundPackPath) { }
                catch (UnauthorizedAccessException) when (path != SoundPackPath) { }
            }
        }
        if (file.EmbeddedOffset is int offset && file.EmbeddedBytes is > 0 and var bytes &&
            offset >= 0 && offset <= Zone.Length && bytes <= Zone.Length - offset)
        {
            bool partial = file.Type == 3;
            if (!SupportsPacks)
                return (WaWSoundAudio.Export(Zone, file, target), partial
                    ? "Embedded preview only. The full stream is external."
                    : $"Embedded {Extension.ToUpperInvariant()} audio", partial);
            return (RequireMp3(Zone.AsMemory(offset, (int)bytes)),
                partial ? "Embedded preview (primed portion)" : "Embedded audio", partial);
        }

        string message = SupportsPacks && file.Type is 2 or 3
            ? "Audio wasn't found in a sound pack. Choose the matching .pak file."
            : "This sound has no audio payload in the loaded zone.";
        return (default, message, false);
    }

    public string[] GetSoundPacks() => SupportsPacks && !IsIw4 ? FindSoundPacks().Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];

    public static string? GetAudioPath(WaWSoundFile? file)
    {
        string? name = file?.Name;
        if (file?.Type == 1 && name?.StartsWith(',') == true)
            name = name[1..];
        if (!string.IsNullOrEmpty(file?.Directory))
            name = name == null ? file.Directory : $"{file.Directory.TrimEnd('/', '\\')}/{name.TrimStart('/', '\\')}";
        return name?.Replace('\\', '/');
    }

    private static ReadOnlyMemory<byte> RequireMp3(ReadOnlyMemory<byte> audio)
    {
        var data = audio.Span;
        if (data.Length >= 4 && (data.StartsWith("ID3"u8) || data[0] == 0xFF && (data[1] & 0xE6) == 0xE2 &&
            (data[1] & 0x18) != 0x08 && (data[2] & 0x0C) != 0x0C))
            return audio;
        throw new InvalidDataException("This audio payload is not a recognized MP3 stream.");
    }

    private IEnumerable<string> FindSoundPacks()
    {
        if (SoundPackPath != null)
            yield return SoundPackPath;
        if (string.IsNullOrEmpty(fastFilePath))
            yield break;

        var directory = new FileInfo(fastFilePath).Directory;
        for (int level = 0; level < 3 && directory != null; level++, directory = directory.Parent)
        {
            if (!directory.Exists)
                continue;
            string[] packs;
            try { packs = Directory.GetFiles(directory.FullName, "*.pak"); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (string pack in packs)
                yield return pack;
        }
    }
}
