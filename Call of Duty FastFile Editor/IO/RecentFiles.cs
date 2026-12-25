namespace Call_of_Duty_FastFile_Editor.IO;

internal sealed class RecentFiles
{
    private const int Limit = 10;
    private readonly string _storagePath;
    private readonly List<string> _paths = [];

    public RecentFiles(string storagePath)
    {
        _storagePath = storagePath;
        if (!File.Exists(storagePath))
            return;

        try
        {
            foreach (string path in File.ReadLines(storagePath))
            {
                if (Path.IsPathFullyQualified(path) && !_paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    _paths.Add(path);
                if (_paths.Count == Limit)
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The editor can still open files if history is unavailable.
        }
    }

    public IReadOnlyList<string> Paths => _paths;

    public void Record(string path)
    {
        path = Path.GetFullPath(path);
        _paths.RemoveAll(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
        _paths.Insert(0, path);
        if (_paths.Count > Limit)
            _paths.RemoveAt(Limit);
        Save();
    }

    public void Remove(string path)
    {
        if (_paths.Remove(path))
            Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storagePath)!);
            File.WriteAllLines(_storagePath, _paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the current session's history if settings cannot be written.
        }
    }
}
