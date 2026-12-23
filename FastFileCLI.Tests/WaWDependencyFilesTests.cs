using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public sealed class WaWDependencyFilesTests
{
    [Fact]
    public void FindsPartialFolderAndOrdersPatchesBeforeBaseFiles()
    {
        var temp = Directory.CreateTempSubdirectory("waw-dependencies-");
        try
        {
            string active = Write(temp.FullName, "patch_mp (1).ff");
            string otherwiseRecent = Write(temp.FullName, "common_mp.ff");
            string game = Path.Combine(temp.FullName, "game");
            string content = Directory.CreateDirectory(Path.Combine(game, "map-pack")).FullName;
            string baseMap = Write(content, "mp_makin_day.ff");
            string mapPatch = Write(content, "mp_makin_day_patch.ff");

            var found = WaWDependencyFiles.Find(active, [otherwiseRecent, baseMap], [game], includeNearby: false);

            Assert.Equal(new[] { mapPatch, baseMap }, found);
            Assert.True(WaWDependencyFiles.IsPatch(active));
            Assert.False(WaWDependencyFiles.IsPatch(baseMap));
            Assert.True(WaWDependencyFiles.IsCompanionPatch(mapPatch, baseMap));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static string Write(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, []);
        return path;
    }
}
