using System.Buffers.Binary;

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
        string reopenedZone = stagedZone + ".reopened";
        string? stagedFastFile = fastFilePath == null ? null : fastFilePath + suffix;
        string rollbackZone = stagedZone + ".previous";
        try
        {
            File.WriteAllBytes(stagedZone, data);
            if (stagedFastFile != null)
            {
                FastFileSaveService.Save(stagedZone, stagedFastFile, GameVersion.WaW, "PS3");
                if (!FastFileProcessor.TryDecompress(stagedFastFile, reopenedZone, out _, out var error))
                    throw new InvalidDataException($"Could not reopen the saved FastFile. {error}");
            }

            byte[] reopened = File.ReadAllBytes(stagedFastFile == null ? stagedZone : reopenedZone);
            if (!reopened.AsSpan().SequenceEqual(data))
                throw new InvalidDataException("The reopened zone bytes differ from the prepared edits.");

            int count = VerifyAssetRanges(reopened);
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
            CleanUp(reopenedZone);
            CleanUp(stagedFastFile);
        }
    }

    private static int VerifyAssetRanges(byte[] data)
    {
        int countOffset = FastFileConstants.GetAssetCountOffset(GameVersion.WaW, false, false);
        if (data.Length < FastFileConstants.GetZoneHeaderSize(GameVersion.WaW, false, false))
            throw new InvalidDataException("The reopened zone header is incomplete.");
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(countOffset));
        var verified = WaWStringReferences.Create(data, false, [], collectAssetRanges: true);
        if (verified.VerifiedAssetCount != declared)
            throw new InvalidDataException($"Verified {verified.VerifiedAssetCount:N0} of {declared:N0} asset ranges in the reopened zone.");
        uint blockSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(FastFileConstants.BlockSizeLargeOffset));
        if (verified.VerifiedEndBlockOffset != blockSize && !verified.HasLegacyRawAllocation)
            throw new InvalidDataException($"The reopened zone block 4 ends at 0x{verified.VerifiedEndBlockOffset:X}, and its header declares 0x{blockSize:X}.");
        return verified.VerifiedAssetCount;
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
