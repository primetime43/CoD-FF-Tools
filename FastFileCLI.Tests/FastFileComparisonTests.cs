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
    public void FullTextReviewKeepsContextAndCountsBothSidesOfReplacements()
    {
        var original = Enumerable.Range(1, 80).Select(n => $"line {n}").ToArray();
        var pending = original.Take(16).Concat(original.Skip(28)).ToList();
        pending[23] = "changed";
        pending.Insert(24, "added");
        var diff = FastFileTextDiff.Compare(string.Join('\n', original), string.Join('\n', pending));

        Assert.Equal(original, diff.Lines.Where(l => l.OriginalNumber.HasValue).Select(l => l.OriginalText));
        Assert.Equal(pending, diff.Lines.Where(l => l.PatchNumber.HasValue).Select(l => l.PatchText));
        var (starts, added, removed) = diff.Summarize();
        Assert.Equal(new[] { 16, 35 }, starts);
        Assert.Equal(2, added);
        Assert.Equal(13, removed);
        Assert.Equal(17, diff.Lines[28].PatchNumber);
        Assert.Empty(FastFileTextDiff.Compare("same\r\n", "same\n").Summarize().Starts);
    }

    [Fact]
    public void RevertingSelectedRowsKeepsOtherChangesLineEndingsAndPadding()
    {
        const string original = "a\r\nold\r\nb\r\ndeleted\r\nc\r\nd\r\n";
        const string pending = "a\r\nnew\r\nb\r\nc\nadded\nd\r\n\0\0";
        Assert.Equal("a\r\nnew\r\nb\r\ndeleted\r\nc\nd\r\n\0\0",
            FastFileTextDiff.RevertLines(original, pending, new HashSet<int> { 0, 3, 5 }));
        Assert.Equal(pending.Replace("new", "old"), FastFileTextDiff.RevertLines(original, pending, new HashSet<int> { 1 }));
        Assert.Equal(pending, FastFileTextDiff.RevertLines(original, pending, new HashSet<int> { 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => FastFileTextDiff.RevertLines(original, pending, new HashSet<int> { 50 }));
    }

    [Theory]
    [InlineData("first", "first\r\nsecond", 1)]
    [InlineData("first\r\nsecond", "first", 1)]
    [InlineData("first\r\n", "first", 1)]
    [InlineData("first", "first\n", 1)]
    [InlineData("", "added", 0)]
    [InlineData("deleted", "", 0)]
    public void RevertingAtEndOfFilePreservesFinalNewline(string original, string pending, int row) =>
        Assert.Equal(original, FastFileTextDiff.RevertLines(original, pending, new HashSet<int> { row }));

    [Fact]
    public void AlignsEditedAssignmentNextToInsertedOrRemovedStatement()
    {
        const string before = "level.range = 400;";
        const string after = "level.range = 600;";
        const string added = "level.repairs = 5;";
        var expanded = added + "\n" + after;
        var diff = FastFileTextDiff.Compare(before, expanded);
        Assert.Equal(new FastFileDiffLine(null, null, 1, added, FastFileLineChange.Added), diff.Lines[0]);
        Assert.Equal(new FastFileDiffLine(1, before, 2, after, FastFileLineChange.Changed), diff.Lines[1]);
        var reverse = FastFileTextDiff.Compare(expanded, before);
        Assert.Equal(new FastFileDiffLine(1, added, null, null, FastFileLineChange.Removed), reverse.Lines[0]);
        Assert.Equal(new FastFileDiffLine(2, after, 1, before, FastFileLineChange.Changed), reverse.Lines[1]);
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
