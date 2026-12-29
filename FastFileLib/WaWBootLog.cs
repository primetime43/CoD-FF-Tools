using System.Text;
using System.Text.RegularExpressions;

namespace FastFileLib;

/// <summary>Correlate explicit file names in plain text RPCS3 and Xenia logs with the selected patch.</summary>
internal static class WaWBootLog
{
    private static readonly Regex Paths = new(@"[\w./-]+\.(?:gsc|csc|ff)\b", RegexOptions.IgnoreCase |
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly string[] Errors = ["error", "failed", "fatal", "missing", "not found", "unknown function",
        "could not", "couldn't", "unable to", "exception", "enoent", "invalid", "corrupt", "unresolved"];

    internal static void Read(string path, WaWPs3ValidationReport report, List<WaWBootFinding> findings)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int limit = 4 * 1024 * 1024;
            long length = file.Length;
            long start = Math.Max(0, length - limit);
            file.Position = start;
            var buffer = new byte[(int)(length - start)];
            int read = file.ReadAtLeast(buffer, buffer.Length, false);
            if (buffer.AsSpan(0, read).Contains((byte)0))
                throw new InvalidDataException("Choose a plain text log. Extract compressed logs first.");
            using var lines = new StringReader(Encoding.UTF8.GetString(buffer, 0, read));
            if (start != 0) lines.ReadLine();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Path.GetFileName(report.Input), WaWDependencyFiles.FastFileName(report.Input) + ".ff"
            };
            foreach (var entry in report.Structure?.Catalog.Entries ?? [])
                if (entry.TypeName == "rawfile" && entry.Body?.Name is string name && WaWScriptDocument.IsScript(name))
                    names.Add(WaWScriptDocument.Normalize(name));
            foreach (var issue in report.Issues)
                if (issue.RequiredScript != null) names.Add(issue.RequiredScript);

            bool MatchesName(string path)
            {
                if (names.Contains(path)) return true;
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                    if (names.Contains(path[(slash + 1)..])) return true;
                return false;
            }

            var clues = new Queue<string>();
            while (lines.ReadLine() is { } line)
            {
                if (line.Length > 8192 || !Errors.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
                string normalized = line.Replace('\\', '/');
                bool matches = Paths.Matches(normalized).Any(m => MatchesName(m.Value));
                if (!matches) continue;
                if (clues.Count == 12) clues.Dequeue();
                clues.Enqueue(line.Length <= 500 ? line : line[..500] + "…");
            }
            if (clues.Count > 0)
                findings.Add(new(WaWBootEvidence.RuntimeClue, "emulator-log", string.Join(Environment.NewLine, clues),
                    "Check the surrounding log lines and the named file. A name match alone cannot identify the failing build."));
            else
                findings.Add(new(WaWBootEvidence.Unverified, "emulator-log",
                    "No matching error in the last 4 MiB of the log.",
                    "Capture the failing launch and check for earlier errors or a different installed patch name."));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            findings.Add(new(WaWBootEvidence.Unverified, "emulator-log", ex.Message, "Choose a readable plain text emulator log."));
        }
    }
}
