namespace FastFileLib;

public static class WaWPs3VerifiedSave
{
    /// <summary>Stages a PS3 zone and verifies the reopened output before committing it.</summary>
    public static int Save(byte[] data, string zonePath, string? fastFilePath, WaWPs3SavePlan? plan = null)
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
                FastFileSaveService.WriteStaged(stagedZone, stagedFastFile, GameVersion.WaW, "PS3");

            byte[] reopened = stagedFastFile == null ? File.ReadAllBytes(stagedZone) :
                WaWPs3FastFileReader.ReadZone(stagedFastFile, out _);
            if (!reopened.AsSpan().SequenceEqual(data))
                throw new InvalidDataException("The reopened zone bytes differ from the prepared edits.");

            WaWStringReferences? references = null;
            var structure = plan?.NeedsWeaponMetadata == true
                ? WaWPs3Validator.VerifyStructure(reopened, out references)
                : WaWPs3Validator.VerifyStructure(reopened);
            if (structure.UsesWholeZoneBlock4)
                throw new InvalidDataException("The saved block 4 allocation still includes the zone and rawfile headers.");
            if (structure.Issues.FirstOrDefault(issue => issue.Severity != WaWValidationSeverity.Warning) is { } failure)
                throw new InvalidDataException(failure.Message);
            plan?.Verify(reopened, structure, references);
            plan?.VerifyProviders(references, zonePath, fastFilePath);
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
            FastFileSaveService.CleanUp(rollbackZone);
            FastFileSaveService.LogSave("Verified", fastFilePath!, GameVersion.WaW, "PS3", signed: false);
            return count;
        }
        finally
        {
            FastFileSaveService.CleanUp(stagedZone);
            FastFileSaveService.CleanUp(stagedFastFile);
        }
    }
}
