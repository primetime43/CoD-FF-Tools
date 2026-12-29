using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.Services;

internal static class WaWSoundExporter
{
    public sealed record Result(int Saved, int Previews, IReadOnlyList<string> Issues);

    public static Result ExportBatch(WaWSoundPreviewSource source, string folder,
        IReadOnlyList<(string Name, WaWSoundAliasList? Sound)> sounds)
    {
        var packs = source.GetSoundPacks();
        var issues = new List<string>();
        var nextSuffix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int saved = 0, previews = 0;
        foreach (var (name, sound) in sounds)
        {
            if (sound is not { Aliases.Count: > 0 })
            {
                issues.Add($"{name} — No resolved sound variants.");
                continue;
            }

            if (sound.Aliases.Count < sound.DeclaredCount)
                issues.Add($"{name} — {sound.DeclaredCount - sound.Aliases.Count:N0} variants could not be resolved.");
            for (int i = 0; i < sound.Aliases.Count; i++)
            {
                string? path = WaWSoundPreviewSource.GetAudioPath(sound.Aliases[i].File);
                string label = $"{name} (variant {i + 1}){(path == null ? "" : $" • {path}")}";
                try
                {
                    if (sound.Aliases[i].File is not { } file)
                    {
                        issues.Add($"{label} — No resolved audio file.");
                        continue;
                    }
                    var (audio, reason, partial) = source.ReadAudio(file, path, packs);
                    if (audio.IsEmpty)
                    {
                        issues.Add($"{label} — {reason}");
                        continue;
                    }
                    string target = GetBatchPath(folder, path ?? sound.Aliases[i].Name ?? name, partial, source.Extension, nextSuffix);
                    WriteAudio(target, audio.Span, overwrite: false);
                    saved++;
                    if (partial)
                    {
                        previews++;
                        issues.Add($"{label} — Exported the embedded preview. " + (source.SupportsPacks
                            ? "Choose the matching .pak file to export the full clip." : "The full stream is external."));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    issues.Add($"{label} — {ex.Message}");
                }
            }
        }
        return new Result(saved, previews, issues.AsReadOnly());
    }

    private static string GetBatchPath(string folder, string path, bool partial, string extension, Dictionary<string, int> nextSuffix)
    {
        var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            folder = Path.Combine(folder, SafeName(parts[i]));
            if ((Directory.CreateDirectory(folder).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The output path includes a linked directory.");
        }

        string requested = Path.Combine(folder, ExportFileName(path, partial, extension));
        string candidate = requested;
        int suffix = nextSuffix.GetValueOrDefault(requested, 2);
        if (nextSuffix.ContainsKey(requested) || File.Exists(candidate) || Directory.Exists(candidate))
        {
            string stem = Path.GetFileNameWithoutExtension(requested);
            if (partial)
                stem = stem[..^"-preview".Length];
            do
            {
                candidate = Path.Combine(folder, $"{stem}-{suffix++}{(partial ? "-preview" : "")}.{extension}");
            } while (File.Exists(candidate) || Directory.Exists(candidate));
        }
        nextSuffix[requested] = suffix;
        return candidate;
    }

    public static string ExportFileName(string? audioPath, bool partial, string extension)
    {
        string name = audioPath == null ? "" : audioPath[(audioPath.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return SafeName(name, "sound") + (partial ? "-preview." : ".") + extension;
    }

    private static string SafeName(string name, string fallback = "_")
    {
        foreach (char character in Path.GetInvalidFileNameChars())
            name = name.Replace(character, '_');
        name = name.Trim(',', ' ', '.');
        if (name.Length == 0)
            return fallback;
        string device = name.Split('.')[0].ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" ||
            device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && "123456789¹²³".Contains(device[3]))
            name = "_" + name;
        return name;
    }

    public static void WriteAudio(string path, ReadOnlySpan<byte> audio, bool overwrite)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        bool ownsTemp = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                output.Write(audio);
            }
            File.Move(temp, path, overwrite);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
