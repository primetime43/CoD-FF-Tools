namespace Call_of_Duty_FastFile_Editor.UI;

internal static class AssetExportFile
{
    // Publish only complete exports, preserving any existing file on encoder or I/O failure.
    public static T Save<T>(string path, string extension, Func<Stream, T> write)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Choose a file with the {extension} extension.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            T result;
            using (output) result = write(output);
            File.Move(temp, path, overwrite: true);
            return result;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
