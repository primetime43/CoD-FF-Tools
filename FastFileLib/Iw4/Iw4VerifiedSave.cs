namespace FastFileLib.Iw4;

/// <summary>Stage fixed-layout edits to a loader-verified PS3 IW4 zone and its container together.</summary>
public static class Iw4VerifiedSave
{
    public static int Save(byte[] zone, string zonePath, string? fastFilePath) =>
        VerifiedZoneSave.Save(GameVersion.MW2, zone, zonePath, fastFilePath, Platform.PS3, false, null, reopened =>
        {
            var walk = new Iw4ZoneReader(reopened).Read();
            if (!walk.ReachedPayloadEnd)
                throw new InvalidDataException(walk.Error ?? "The saved IW4 zone did not reach its declared payload end.");
            return walk.AssetList.Assets.Length;
        });
}
