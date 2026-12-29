using System.Security.Cryptography;

namespace FastFileLib;

public sealed record WaWBootComparison(string Original, string Summary, IReadOnlyList<string> Changes)
{
    internal sealed class Builder(string original)
    {
        private Dictionary<string, string>? _current;
        internal HashSet<string> RemovedScripts { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal void CaptureInput(byte[] zone, WaWZoneValidation structure) => _current = Index(zone, structure);

        // Compare raw payloads independently of relocated addresses. For other assets
        // a byte difference may represent only a pointer fixup, so label it accordingly.
        private static Dictionary<string, string>? Index(byte[] zone, WaWZoneValidation structure)
        {
            if (structure.VerifiedAssets != structure.DeclaredAssets || structure.Catalog.Entries.Any(e => !e.Verified))
                return null;
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in structure.Catalog.Entries)
            {
                var body = entry.Body!;
                string name = body.Name?.Replace('\\', '/') ?? $"#{entry.Index + 1}";
                string key = $"{entry.TypeName} · {name}";
                int instance = counts[key] = counts.GetValueOrDefault(key) + 1;
                if (instance > 1) key += $" (record {instance})";
                var bytes = zone.AsSpan(body.StartOffset, body.EndOffset - body.StartOffset);
                if (entry.TypeName == "rawfile" && !entry.IsReference && bytes.Length >= 13)
                {
                    uint size = FastFileConstants.ReadUInt32(zone, body.StartOffset + 4, false);
                    if (size <= bytes.Length - 13) bytes = bytes.Slice(bytes.Length - (int)size - 1, (int)size);
                }
                result[key] = Convert.ToHexString(SHA256.HashData(bytes));
            }
            return result;
        }

        internal WaWBootComparison Compare(WaWPs3ValidationReport current, List<WaWBootFinding> findings)
        {
            var changes = new List<string>();
            WaWBootComparison Unavailable(string reason)
            {
                findings.Add(new(WaWBootEvidence.Unverified, "original", reason,
                    "Choose a working copy of the same patch for the same console."));
                return new(original, reason, changes);
            }
            if (string.Equals(Path.GetFullPath(current.Input), Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase))
                return Unavailable("The original and input are the same file.");
            if (current.Platform is not (Platform.PS3 or Platform.Xbox360) || WaWBootDiagnostics.Detect(original) != current.Platform)
                return Unavailable("The original is unavailable or uses a different platform.");
            Dictionary<string, string>? before = null;
            var prior = WaWPs3Validator.ValidateConsole(original, null, null, false, null,
                current.Platform == Platform.Xbox360, (zone, structure) => before = Index(zone, structure));
            if (prior.Structure?.Header is not { } old || before == null ||
                prior.Issues.Any(i => i.Severity == WaWValidationSeverity.Error && i.ScriptName == null))
                return Unavailable("The original did not pass structural checks.");
            if (current.Structure?.Header is { } header)
            {
                Difference("Zone size", old.ZoneSize, header.ZoneSize);
                Difference("Asset count", old.AssetCount, header.AssetCount);
                Difference("Script string count", old.ScriptStringCount, header.ScriptStringCount);
                for (int i = 0; i < old.BlockSizes.Count; i++)
                    Difference($"Block {i}", old.BlockSizes[i], header.BlockSizes[i]);
            }

            foreach (var error in current.Issues.Where(i => i.Severity == WaWValidationSeverity.Error &&
                i.Code is not ("zone-mismatch" or "expected-zone") && (i.SourceFile == null || i.SourceFile == current.Input)))
            {
                // A missing provider can be promoted to an error by a load-set declaration
                // that did not apply to the baseline. Only compare intrinsic failures.
                if (error.Code is "script-dependency" or "script-ambiguous" || error.Code == "script-function" && current.Providers.Count > 0)
                    continue;
                if (!prior.Issues.Any(i => i.Code == error.Code && i.ScriptName == error.ScriptName &&
                    i.ScriptReason == error.ScriptReason))
                    changes.Add($"Error absent from original  ·  {error.Code}  ·  {error.ScriptName ?? error.Message}");
            }
            if (_current == null)
                return new(original, "Input walk incomplete. Asset additions and removals cannot be established.", changes);

            int added = 0, removed = 0, changed = 0;
            foreach (var (key, hash) in before)
            {
                if (!_current.TryGetValue(key, out string? now))
                {
                    removed++;
                    changes.Add($"Removed  ·  {key}");
                    const string prefix = "rawfile · ";
                    if (key.StartsWith(prefix) && WaWScriptDocument.IsScript(key[prefix.Length..]))
                        RemovedScripts.Add(WaWScriptDocument.Normalize(key[prefix.Length..]));
                }
                else if (hash != now)
                {
                    changed++;
                    changes.Add((key.StartsWith("rawfile · ") ? "Payload changed" : "Serialized bytes changed") + $"  ·  {key}");
                }
            }
            foreach (var key in _current.Keys.Where(k => !before.ContainsKey(k)))
            {
                added++;
                changes.Add($"Added  ·  {key}");
            }
            return new(original, $"{added:N0} added  ·  {removed:N0} removed  ·  {changed:N0} changed. Packed addresses can shift during rebuilding.", changes);

            void Difference(string field, uint a, uint b)
            {
                if (a != b) changes.Add($"{field}  ·  0x{a:X} → 0x{b:X}");
            }
        }
    }
}
