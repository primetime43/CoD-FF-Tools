namespace FastFileLib;

public static class WaWPs3VerifiedSave
{
    /// <summary>Stages a PS3 zone and verifies the reopened output before committing it.</summary>
    public static int Save(byte[] data, string zonePath, string? fastFilePath, WaWPs3SavePlan? plan = null)
    {
        return VerifiedZoneSave.Save(GameVersion.WaW, data, zonePath, fastFilePath, Platform.PS3, false, null, reopened =>
        {
            WaWStringReferences? references = null;
            var structure = plan?.NeedsAssetMetadata == true
                ? WaWPs3Validator.VerifyStructure(reopened, out references)
                : WaWPs3Validator.VerifyStructure(reopened);
            if (structure.UsesWholeZoneBlock4)
                throw new InvalidDataException("The saved block 4 allocation still includes the zone and rawfile headers.");
            if (structure.Issues.FirstOrDefault(issue => issue.Severity != WaWValidationSeverity.Warning) is { } failure)
                throw new InvalidDataException(failure.Message);
            plan?.Verify(reopened, structure, references);
            plan?.VerifyProviders(references, zonePath, fastFilePath);
            return structure.VerifiedAssets;
        });
    }
}
