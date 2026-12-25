using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public sealed class WaWDependencyFilesTests
{
    [Theory]
    [InlineData("patch_mp (1).ff", "ui_mp/scriptmenus/ingame_options.menu", "common_mp.ff")]
    [InlineData("patch_ui_mp.ff", "ui_mp/patch_mp_menus.txt", "ui_mp.ff")]
    [InlineData("patch_ui.ff", "ui/patch_menus.txt", "ui.ff")]
    [InlineData("patch.ff", @"UI\ScriptMenus\options.menu", "common.ff")]
    [InlineData("patch_mp.ff", "ui_mp/code.txt", "code_post_gfx_mp.ff")]
    [InlineData("mp_makin_day.ff", null, "common_mp.ff")]
    public void MenuSuggestionsUseListAndGameMode(string active, string? list, string expected)
    {
        Assert.Equal(expected, WaWDependencyFiles.SuggestMenuFiles(active, list, [])[0]);
    }

    [Fact]
    public void MenuSuggestionsSkipLoadedCopiesAndTheActiveFile()
    {
        const string list = "ui_mp/scriptmenus/ingame_options.menu";
        Assert.Equal(new[] { "common_mp.ff" },
            WaWDependencyFiles.SuggestMenuFiles("patch_mp (1).ff", list, ["UI_MP (2).ff", "patch_ui_mp.ff"]));
        Assert.Empty(WaWDependencyFiles.SuggestMenuFiles("common_mp.zone", list, ["ui_mp.ff"]));
    }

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
