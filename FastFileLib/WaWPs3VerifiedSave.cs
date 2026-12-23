namespace FastFileLib;

public static class WaWPs3VerifiedSave
{
    /// <summary>Stages a PS3 zone and verifies the reopened output before committing it.</summary>
    public static int Save(byte[] data, string zonePath, string? fastFilePath)
    {
        if (fastFilePath != null && string.Equals(Path.GetFullPath(zonePath), Path.GetFullPath(fastFilePath),
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The zone and FastFile need separate paths.", nameof(fastFilePath));

        string suffix = $".{Guid.NewGuid():N}.tmp";
        string stagedZone = zonePath + suffix;
        string? stagedFastFile = fastFilePath == null ? null : fastFilePath + suffix;
        string rollbackZone = stagedZone + ".previous";
        try
        {
            File.WriteAllBytes(stagedZone, data);
            if (stagedFastFile != null)
                FastFileSaveService.Save(stagedZone, stagedFastFile, GameVersion.WaW, "PS3");

            byte[] reopened = stagedFastFile == null ? File.ReadAllBytes(stagedZone) :
                WaWPs3FastFileReader.ReadZone(stagedFastFile, out _);
            if (!reopened.AsSpan().SequenceEqual(data))
                throw new InvalidDataException("The reopened zone bytes differ from the prepared edits.");

            var structure = WaWPs3Validator.VerifyStructure(reopened);
            if (structure.Issues.FirstOrDefault(issue => issue.Severity != WaWValidationSeverity.Warning) is { } failure)
                throw new InvalidDataException(failure.Message);
            int count = structure.VerifiedAssets;
            if (stagedFastFile == null)
            {
                File.Move(stagedZone, zonePath, overwrite: true);
                return count;
            }

            bool hadZone = File.Exists(zonePath);
            if (hadZone)
                File.Replace(stagedZone, zonePath, rollbackZone);
            else
                File.Move(stagedZone, zonePath);
            try
            {
                File.Move(stagedFastFile, fastFilePath!, overwrite: true);
            }
            catch
            {
                if (hadZone)
                    File.Move(rollbackZone, zonePath, overwrite: true);
                else
                    File.Delete(zonePath);
                throw;
            }
            CleanUp(rollbackZone);
            return count;
        }
        finally
        {
            CleanUp(stagedZone);
            CleanUp(stagedFastFile);
        }
    }

    private static void CleanUp(string? path)
    {
        if (path == null)
            return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
