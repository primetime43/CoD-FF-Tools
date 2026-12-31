namespace FastFileLib;

/// <summary>Reserve distinct destinations for one extraction, including duplicate pool names.</summary>
public sealed class RawFileExportPaths(string directory)
{
    private readonly HashSet<string> _outputs = new(StringComparer.OrdinalIgnoreCase);

    public string Reserve(string name, int headerOffset)
    {
        name = name.Replace('\\', '/');
        if (name.Contains(':') || name.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException($"Invalid extraction path for raw file '{name}'.");
        string path = Path.GetFullPath(Path.Combine(directory, name));
        string relative = Path.GetRelativePath(directory, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new InvalidDataException($"Raw file '{name}' is outside the output directory.");
        if (_outputs.Add(path)) return path;

        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        string extension = Path.GetExtension(path);
        int index = 1;
        do { path = $"{stem}.{headerOffset:X}.{index++}{extension}"; }
        while (!_outputs.Add(path));
        return path;
    }
}
