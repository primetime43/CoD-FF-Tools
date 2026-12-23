using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class FastFileComparisonTests
{
    [Fact]
    public void MatchesRawFilesByPathAndResolvesNamedReferencesByType()
    {
        FastFileComparisonAsset[] original =
        [
            new("rawfile", "maps/mp/base.gsc", "old\n"u8.ToArray()),
            new("rawfile", "maps/unchanged-by-patch.gsc", "base"u8.ToArray()),
            new("menu", "Options", new byte[] { 1 })
        ];
        FastFileComparisonAsset[] patch =
        [
            new("rawfile", @"Maps\MP\BASE.gsc", "new\n\0\0"u8.ToArray()),
            new("rawfile", "maps/extra.gsc", "new"u8.ToArray()),
            new("menu", ",options", ReadOnlyMemory<byte>.Empty, IsReference: true),
            new("menu", ",missing", ReadOnlyMemory<byte>.Empty, IsReference: true)
        ];

        var rows = FastFileComparison.Match(original, patch);
        Assert.Equal(5, rows.Count);
        var changed = Assert.Single(rows, row => row.Status == FastFileComparisonStatus.Changed);
        Assert.Equal("old\n", changed.Original!.ReadText());
        Assert.Equal("new\n", changed.Patch!.ReadText());
        Assert.Equal("maps/extra.gsc", Assert.Single(rows, row => row.Status == FastFileComparisonStatus.Added).Name);
        Assert.Equal("maps/unchanged-by-patch.gsc", Assert.Single(rows, row => row.Status == FastFileComparisonStatus.BaseOnly).Name);
        Assert.Equal("options", Assert.Single(rows, row => row.Status == FastFileComparisonStatus.BaseReference).Name);
        Assert.Equal("missing", Assert.Single(rows, row => row.Status == FastFileComparisonStatus.UnresolvedReference).Name);
    }

    [Fact]
    public void ReportsDuplicateNamesAndKeepsBinaryPayloadsOutOfTheTextViewer()
    {
        var binary = new FastFileComparisonAsset("rawfile", "opaque.bin", new byte[] { 0x41, 0, 0x42, 0xFF });
        var result = Assert.Single(FastFileComparison.Match([binary, binary], [binary]));
        Assert.Equal(FastFileComparisonStatus.DuplicateName, result.Status);
        Assert.Null(result.Original);
        Assert.Null(binary.ReadText());
    }

    [Fact]
    public void AlignsInsertionsDeletionsAndReplacementsWithoutMovingLineNumbers()
    {
        var diff = FastFileTextDiff.Compare("start\r\nremove\r\ntwo\r\nthree\r\nold\r\nend",
            "start\ntwo\ninsert\nthree\nnew\nend");

        Assert.False(diff.UsedFallback);
        Assert.Collection(diff.Lines,
            line => Assert.Equal(new FastFileDiffLine(1, "start", 1, "start", FastFileLineChange.Equal), line),
            line => Assert.Equal(new FastFileDiffLine(2, "remove", null, null, FastFileLineChange.Removed), line),
            line => Assert.Equal(new FastFileDiffLine(3, "two", 2, "two", FastFileLineChange.Equal), line),
            line => Assert.Equal(new FastFileDiffLine(null, null, 3, "insert", FastFileLineChange.Added), line),
            line => Assert.Equal(new FastFileDiffLine(4, "three", 4, "three", FastFileLineChange.Equal), line),
            line => Assert.Equal(new FastFileDiffLine(5, "old", 5, "new", FastFileLineChange.Changed), line),
            line => Assert.Equal(new FastFileDiffLine(6, "end", 6, "end", FastFileLineChange.Equal), line));
    }

    [Fact]
    public void LargeUnrelatedReplacementsStillShowBothSides()
    {
        var diff = FastFileTextDiff.Compare(string.Join('\n', Enumerable.Repeat("before", 600)),
            string.Join('\n', Enumerable.Repeat("after", 600)));

        Assert.True(diff.UsedFallback);
        Assert.Equal(600, diff.Lines.Count);
        Assert.All(diff.Lines, line => Assert.Equal(FastFileLineChange.Changed, line.Change));
    }

    [Fact]
    public void UniqueLinesKeepLargeDiffsAlignedAfterInsertions()
    {
        string[] original = Enumerable.Range(0, 600).Select(i => $"call_{i}();").ToArray();
        string[] patch = original.SelectMany(line => new[] { "log();", line }).ToArray();

        var diff = FastFileTextDiff.Compare(string.Join('\n', original), string.Join('\n', patch));

        Assert.False(diff.UsedFallback);
        Assert.Equal(600, diff.Lines.Count(line => line.Change == FastFileLineChange.Added));
        Assert.Equal(600, diff.Lines.Count(line => line.Change == FastFileLineChange.Equal));
    }

    [Fact]
    public void AlignsMenuNamesWhenTheirDefinitionsChange()
    {
        var diff = FastFileTextDiff.Compare("options · 68 items\nthumbstick · definition",
            "options · 69 items\nnew_menu · definition\nthumbstick · reference",
            line => line.Split(' ')[0]);

        Assert.Collection(diff.Lines,
            line => Assert.Equal(FastFileLineChange.Changed, line.Change),
            line => Assert.Equal(FastFileLineChange.Added, line.Change),
            line => Assert.Equal(FastFileLineChange.Changed, line.Change));
        Assert.Equal("thumbstick · definition", diff.Lines[2].OriginalText);
        Assert.Equal("thumbstick · reference", diff.Lines[2].PatchText);
    }
}
