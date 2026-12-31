namespace FastFileLib;

internal static class VerifiedZoneSave
{
    private static byte[] ReadZone(string path)
    {
        string temp = Path.GetTempFileName();
        try
        {
            FastFileProcessor.Decompress(path, temp);
            return File.ReadAllBytes(temp);
        }
        finally { FastFileSaveService.CleanUp(temp); }
    }

    // Commit the working zone and its container only after both byte comparison and platform checks.
    internal static int Save(GameVersion game, byte[] data, string zonePath, string? fastFilePath, Platform platform,
        bool signed, string? original, Func<byte[], int> verify)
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
                FastFileSaveService.WriteStaged(stagedZone, stagedFastFile, game, platform.ToString(), signed, original);

            byte[] reopened = stagedFastFile == null ? File.ReadAllBytes(stagedZone) :
                game == GameVersion.WaW && platform == Platform.PS3 ? WaWPs3FastFileReader.ReadZone(stagedFastFile, out _) : ReadZone(stagedFastFile);
            if (!reopened.AsSpan().SequenceEqual(data))
                throw new InvalidDataException("The reopened zone bytes differ from the prepared edits.");

            int count = verify(reopened);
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
            FastFileSaveService.CleanUp(rollbackZone);
            FastFileSaveService.LogSave("Verified", fastFilePath!, game, platform.ToString(), signed);
            return count;
        }
        finally
        {
            FastFileSaveService.CleanUp(stagedZone);
            FastFileSaveService.CleanUp(stagedFastFile);
        }
    }
}
