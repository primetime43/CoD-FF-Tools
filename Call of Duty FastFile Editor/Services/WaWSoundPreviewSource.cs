using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Services;

internal sealed class WaWSoundPreviewSource(byte[] zone, string? fastFilePath)
{
    public byte[] Zone { get; } = zone;
    public string? SoundPackPath { get; set; }

    public ReadOnlyMemory<byte> ReadAudio(WaWSoundFile file, string? audioPath, out string source)
    {
        if (audioPath != null && file.Type is 2 or 3)
        {
            foreach (string path in FindSoundPacks().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var pack = File.OpenRead(path);
                    if (WaWSoundPack.ReadMp3(pack, audioPath) is { } data)
                    {
                        source = Path.GetFileName(path);
                        return data;
                    }
                }
                catch (IOException) when (path != SoundPackPath) { }
                catch (UnauthorizedAccessException) when (path != SoundPackPath) { }
            }
        }
        if (file.EmbeddedOffset is int offset && file.EmbeddedBytes is > 0 and var bytes &&
            offset >= 0 && offset <= Zone.Length && bytes <= Zone.Length - offset)
        {
            source = file.Type == 3 ? "Embedded preview (primed portion)" : "Embedded audio";
            return Zone.AsMemory(offset, (int)bytes);
        }

        source = file.Type is 2 or 3
            ? "Audio wasn't found in a sound pack. Choose the matching .pak file."
            : "This sound has no audio payload in the loaded zone.";
        return default;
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
