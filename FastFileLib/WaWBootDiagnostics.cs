using System.Text;

namespace FastFileLib;

public enum WaWBootEvidence { Error, LikelyCause, RuntimeClue, Unverified, Warning }

public sealed record WaWBootFinding(WaWBootEvidence Evidence, string Code, string Detail, string Action);

public sealed record WaWBootReport(IReadOnlyList<WaWBootFinding> Findings, WaWBootComparison? Comparison,
    string? EmulatorLog)
{
    public string Checks { get; init; } = "";

    public string Summary => Findings.FirstOrDefault()?.Evidence switch
    {
        WaWBootEvidence.Error => "Validation failed. Fix the reported errors first.",
        WaWBootEvidence.LikelyCause => "A change may explain the startup failure.",
        WaWBootEvidence.RuntimeClue => "The emulator log contains possible startup clues.",
        WaWBootEvidence.Unverified => "No confirmed error. Some checks are incomplete.",
        _ => "No offline error found. In-game startup remains unverified."
    };

    public string Brief()
    {
        if (Findings.FirstOrDefault() is not { Evidence: WaWBootEvidence.Error or WaWBootEvidence.LikelyCause } first)
            return Summary;
        var detail = string.Join(" ", first.Detail.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(line => line.Trim()));
        return $"{Summary}\n{(detail.Length > 320 ? detail[..320] + "…" : detail)}\n{first.Action}";
    }

    public string Format(string filter = "")
    {
        var text = new StringBuilder();
        bool Match(string s) => s.Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (filter.Length == 0)
        {
            text.AppendLine(Summary).AppendLine(Checks);
            if (Comparison != null)
                text.AppendLine($"Compared with {Comparison.Original}").AppendLine(Comparison.Summary);
            text.AppendLine("Offline checks cannot run the retail compiler or confirm what loaded at runtime.");
        }
        var repeated = new Dictionary<string, int>();
        foreach (var item in Findings)
        {
            if (!Match($"{item.Evidence} {item.Code} {item.Detail} {item.Action}")) continue;
            if (filter.Length == 0 && item.Evidence == WaWBootEvidence.Unverified &&
                item.Code is "script-function-unverified" or "script-dependency")
            {
                int count = repeated[item.Code] = repeated.GetValueOrDefault(item.Code) + 1;
                if (count > 3) continue;
            }
            string label = item.Evidence switch
            {
                WaWBootEvidence.LikelyCause => "Likely cause",
                WaWBootEvidence.RuntimeClue => "Runtime clue",
                _ => item.Evidence.ToString()
            };
            text.AppendLine().AppendLine($"{label}  ·  {item.Code}").AppendLine(item.Detail.TrimEnd())
                .AppendLine($"Next step  ·  {item.Action}");
        }
        foreach (var (code, count) in repeated.Where(pair => pair.Value > 3))
            text.AppendLine().AppendLine($"{count - 3:N0} more {code} findings. Filter by script name or code for details.");
        if (Comparison is { } comparison)
        {
            if (filter.Length == 0 && comparison.Changes.Count > 0) text.AppendLine().AppendLine("Changes from original");
            foreach (string change in comparison.Changes.Where(Match)) text.AppendLine(change);
        }
        return text.ToString().Trim();
    }
}

/// <summary>Shared console checks for saved files. Log clues and comparison results never prove what executed.</summary>
public static class WaWBootDiagnostics
{
    public static WaWPs3ValidationReport Validate(string path, IEnumerable<string>? providers = null,
        string? expectedZone = null, bool completeLoadSet = false, string? gameFolder = null,
        string? original = null, string? emulatorLog = null, Platform? target = null)
    {
        if (string.IsNullOrWhiteSpace(original)) original = null;
        if (string.IsNullOrWhiteSpace(emulatorLog)) emulatorLog = null;
        Platform? detected = Detect(path);
        bool xbox = detected == Platform.Xbox360;
        var findings = new List<WaWBootFinding>();
        var comparison = original == null ? null : new WaWBootComparison.Builder(original);
        var report = WaWPs3Validator.ValidateConsole(path, providers, expectedZone, completeLoadSet, gameFolder,
            xbox, comparison == null ? null : comparison.CaptureInput);
        if (detected is Platform.PC or Platform.Wii || target.HasValue && detected.HasValue && detected != target)
        {
            var mismatch = new WaWValidationIssue("platform", WaWValidationSeverity.Error,
                detected is Platform.PC or Platform.Wii
                    ? $"Detected {detected}. Boot diagnostics support WaW PS3 and Xbox 360 files."
                    : $"Detected {detected}. Expected {target}.");
            report = report with { Status = WaWValidationStatus.Failed, Issues = detected is Platform.PC or Platform.Wii
                ? [mismatch] : [mismatch, .. report.Issues] };
        }

        report = report with { Platform = detected };
        var diff = comparison?.Compare(report, findings);
        foreach (var issue in report.Issues)
        {
            var evidence = issue.Severity switch
            {
                WaWValidationSeverity.Error => WaWBootEvidence.Error,
                WaWValidationSeverity.Incomplete => WaWBootEvidence.Unverified,
                _ => WaWBootEvidence.Warning
            };
            string context = "";
            if (issue.RequiredScript is { } script && comparison?.RemovedScripts.Contains(script) == true)
            {
                context = $"The original contained {script}. The current file no longer supplies it.\n";
                if (evidence == WaWBootEvidence.Unverified) evidence = WaWBootEvidence.LikelyCause;
            }
            if (issue.ScriptName == null && issue.SourceFile == null && issue.ZoneOffset is int offset &&
                report.Structure?.Catalog.Entries.FirstOrDefault(e => e.Body is { Verified: true } b &&
                    offset >= b.StartOffset && offset < b.EndOffset) is { } asset)
                context += $"Record {asset.Index + 1}  ·  {asset.TypeName}  ·  {asset.DisplayName}\n";
            findings.Add(new(evidence, issue.Code, context + issue.FormatDetail(), Advice(issue.Code)));
        }
        foreach (var item in report.Dependencies.Where(d => d.Status == WaWDependencyStatus.Missing))
        {
            var r = item.Reference;
            findings.Add(new(WaWBootEvidence.Error, "missing-asset",
                $"{r.SourceName} at 0x{r.SourceOffset:X} requires {r.Target.Type} {r.Target.Name}. No definition in the declared load set.",
                "Restore the definition or correct the reference. Check that the supplied load set is complete."));
        }
        foreach (var group in report.Dependencies.Where(d => d.Status == WaWDependencyStatus.Unverified)
            .GroupBy(d => d.Reference.Target.Type))
            findings.Add(new(WaWBootEvidence.Unverified, "asset-provider",
                $"{group.Count():N0} unverified {group.Key} references, including {group.First().Reference.Target.Name}.",
                "Supply the companion FastFiles. See Asset references for individual names and offsets."));

        if (emulatorLog != null) WaWBootLog.Read(emulatorLog, report, findings);
        var boot = new WaWBootReport(findings.OrderBy(f => f.Evidence).ToArray(), diff, emulatorLog)
        {
            Checks = report.Structure is { Header: not null } zone
                ? $"Assets read {zone.VerifiedAssets:N0}/{zone.DeclaredAssets:N0}  ·  Memory blocks checked {zone.Blocks.Count(b => b.Complete)}/7  ·  " +
                  $"Pointers verified {report.VerifiedPackedPointers:N0}{Environment.NewLine}" +
                  $"Scripts parsed {report.ParsedScripts:N0}/{report.ScriptAssets:N0}  ·  " +
                  $"External references resolved {report.Dependencies.Count(d => d.Status == WaWDependencyStatus.Resolved):N0}/{report.Dependencies.Count:N0}"
                : "Could not read the zone header. Asset checks did not run."
        };
        var status = report.Status == WaWValidationStatus.Passed &&
            findings.Any(f => f.Evidence is WaWBootEvidence.Unverified or WaWBootEvidence.RuntimeClue)
            ? WaWValidationStatus.Incomplete : report.Status;
        return report with { Boot = boot, Status = status };
    }

    internal static Platform? Detect(string path)
    {
        try
        {
            if (Path.GetExtension(path).Equals(".zone", StringComparison.OrdinalIgnoreCase))
            {
                using var file = File.OpenRead(path);
                var header = new byte[52];
                if (file.ReadAtLeast(header, header.Length, false) < header.Length) return null;
                if (FastFileInfo.IsZoneDataXbox360(header)) return Platform.Xbox360;
                if (FastFileInfo.IsZoneDataPC(header)) return Platform.PC;
                if (FastFileInfo.IsZoneDataWii(header)) return Platform.Wii;
                return Platform.PS3;
            }
            var info = FastFileInfo.FromFile(path);
            if (info.GameVersion != GameVersion.WaW) return null;
            return info.Platform switch
            {
                "Xbox 360" => Platform.Xbox360, "PS3" => Platform.PS3, "PC" => Platform.PC,
                "Wii" => Platform.Wii, _ => null
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null; // Let the strict container reader report the actual failing header or block.
        }
    }

    private static string Advice(string code) => code switch
    {
        "input" or "expected-zone" => "Check that the selected file exists and is readable.",
        "fastfile-container" => "Check the game and platform, then rebuild from a verified zone or restore the original FastFile.",
        "platform" => "Use a matching console base and rebuild for the intended platform.",
        "zone-mismatch" => "Select the exact zone used for this build or rebuild the FastFile from that zone.",
        "stream-image-unknown" => "Check the platform's image stream layout against an original file before changing the allocation.",
        "asset-table" or "header-short" => "Restore the original header and rebuild the script and asset tables in load order.",
        "asset-range-unverified" or "asset-no-loader" => "The reader stopped at an unsupported layout. Check it against the original before assuming corruption.",
        "script-dependency" => "Restore the referenced script, correct its path or add the FastFile that supplies it.",
        "script-ambiguous" => "Check which version of this script should load. Remove conflicting companion files from the check.",
        "script-function" or "script-function-unverified" => "Check the function declaration, includes and dependent script versions.",
        "script-compile-unverified" => "Test the saved copy in the game and check the runtime log for compiler errors.",
        "signed-container" => "Check the original container on the destination system.",
        _ when code.StartsWith("script-") => "Inspect the indicated script location and compare it with the original source.",
        _ when code.StartsWith("pointer-") || code.Contains("alias") => "Reapply the edit to a clean base using the structural editor so packed pointers are relocated.",
        _ when code.StartsWith("block") || code.Contains("allocation") => "Rebuild with the target memory layout. Check recently resized or injected assets and stream alignment.",
        _ when code.StartsWith("provider") || code.StartsWith("companion") || code.StartsWith("game-") => "Check the game folder and companion files for this console and mode.",
        _ => "Compare this location with a working copy. Undo the relevant edit and rebuild before testing again."
    };
}
