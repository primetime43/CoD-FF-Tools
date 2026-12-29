using System.Buffers.Binary;
using System.Text;

namespace FastFileLib;

/// <summary>Both consoles store XAnimParts in the same big-endian layout. Script IDs are zone-local.</summary>
internal sealed record WaWAnimationImport(string Name, int Index, WaWXAnim Clip, byte[] Zone, WaWAssetRange Range, int Bones)
{
    private const int Header = 0x5C;

    internal static bool Read(byte[] zone, WaWStringReferences walk, ZoneAssetEntry entry,
        List<WaWAnimationImport> imports, out string reason)
    {
        reason = "requires a verified inline console animation";
        if (entry.Index >= walk.AssetRanges.Count) return false;
        var range = walk.AssetRanges[entry.Index];
        if (range.PoolOffset != entry.PoolOffset || range.Animation is not { } clip ||
            range.Name is not { Length: > 0 } name || name.StartsWith(',') ||
            clip.Bones.Count != clip.BoneCount || clip.Notifies.Count != clip.NotifyCount ||
            clip.Streams is not { } streams || streams.Header != range.StartOffset) return false;

        int bones = Header + name.Length + 1;
        int delta = bones + 2 * clip.BoneCount + 8 * clip.NotifyCount;
        var bytes = zone.AsSpan(range.StartOffset, range.EndOffset - range.StartOffset);
        if (bytes.Length < delta || Word(bytes, 0) != uint.MaxValue || bytes[bones - 1] != 0 ||
            !bytes.Slice(Header, name.Length).SequenceEqual(Encoding.Latin1.GetBytes(name))) return false;
        for (int field = 0x34; field <= 0x58; field += 4)
            if (!InlineOrNull(bytes, field)) return false;
        if (Word(bytes, 0x58) != 0 && (!InlineOrNull(bytes, delta) || !InlineOrNull(bytes, delta + 4) ||
            streams.Translation.Count > 1 && !InlineOrNull(zone, streams.Translation.Header + 24) ||
            streams.Rotation.Count > 1 && !InlineOrNull(zone, streams.Rotation.Header))) return false;

        reason = "unresolved tracks or invalid timing";
        if (!WaWXAnim.ValidTiming(clip.FrameCount, clip.FrameRate, clip.Frequency) ||
            clip.Notifies.Any(n => n.Frame(clip.FrameCount) == null || string.IsNullOrEmpty(n.Name)) ||
            clip.Bones.Any(b => string.IsNullOrEmpty(b.Name))) return false;
        imports.Add(new(name, entry.Index, clip, zone, range, bones));
        return true;

        static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        static bool InlineOrNull(ReadOnlySpan<byte> data, int offset) =>
            offset >= 0 && offset <= data.Length - 4 && Word(data, offset) is 0 or uint.MaxValue;
    }

    internal sealed record Transfer(WaWImportItem Item, int? Index, byte[] Body, WaWXAnim Source)
    {
        internal void Verify(List<WaWAnimationImport> saved)
        {
            var match = saved.SingleOrDefault(a => a.Name == Item.Name);
            if (match == null || !match.Zone.AsSpan(match.Range.StartOffset,
                    match.Range.EndOffset - match.Range.StartOffset).SequenceEqual(Body) ||
                !Source.Bones.Select(b => b.Name).SequenceEqual(match.Clip.Bones.Select(b => b.Name)) ||
                !Source.Notifies.Select(n => n.Name).SequenceEqual(match.Clip.Notifies.Select(n => n.Name)) ||
                !match.Clip.IsEventOnly && match.Clip.DecodePose(match.Zone, out _) == null)
                throw new InvalidDataException($"Could not verify animation {Item.Name} in the converted zone.");
        }
    }

    internal static List<Transfer> Compare(List<WaWAnimationImport> source, byte[] zone, Platform platform,
        ZoneAssetCatalog catalog, WaWStringReferences walk, WaWBlock4Relocation trace, List<string> skipped, ref int identical)
    {
        var transfers = new List<Transfer>();
        if (source.Count == 0) return transfers;
        if (platform is not (Platform.PS3 or Platform.Xbox360) ||
            FastFileConstants.ReadUInt32(zone, 8, false) < Header ||
            !WaWZoneAssetList.TryReadScriptStrings(zone, platform == Platform.Xbox360, out _, out _, out var slots))
        {
            skipped.AddRange(source.Select(a => $"xanim · requires a compatible PS3 or Xbox 360 base · {a.Name}"));
            return transfers;
        }
        var ids = new Dictionary<string, ushort>(StringComparer.Ordinal);
        for (int i = 1; i < slots.Length; i++)
            if (slots[i].Offset is int offset)
            {
                string text = Encoding.Latin1.GetString(zone, offset, slots[i].Length);
                if (!ids.TryAdd(text, (ushort)i)) ids[text] = 0;
            }

        var targets = catalog.Entries.Where(e => e.TypeName == "xanim")
            .ToLookup(e => e.Body!.Name?.TrimStart(','), StringComparer.OrdinalIgnoreCase);
        foreach (var group in source.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            var animation = group.First();
            string name = animation.Name;
            var matches = targets[name].ToArray();
            void Skip(string reason) => skipped.Add($"xanim · {reason} · {name}");
            if (group.Count() != 1 || matches.Length > 1 || matches.FirstOrDefault()?.IsReference == true)
            {
                Skip("ambiguous name or external target");
                continue;
            }
            int? index = matches.FirstOrDefault()?.Index;
            var body = animation.Zone[animation.Range.StartOffset..animation.Range.EndOffset];
            int cursor = animation.Bones;
            string? missing = null;
            void Remap(string key, int stride)
            {
                if (!ids.TryGetValue(key, out ushort id) || id == 0) missing ??= key;
                else BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(cursor), id);
                cursor += stride;
            }
            foreach (var bone in animation.Clip.Bones) Remap(bone.Name!, 2);
            foreach (var notify in animation.Clip.Notifies) Remap(notify.Name!, 8);
            if (missing != null)
            {
                Skip($"missing or ambiguous target script string '{missing}'");
                continue;
            }
            if (index is int i)
            {
                var range = walk.AssetRanges[i];
                if (range.Name == null || range.Name.Length != name.Length || trace.HasOtherStreams(i) ||
                    trace.HasExternalUsers(range, range.BlockStartOffset, range.BlockEndOffset))
                {
                    Skip("shared or incompatible target");
                    continue;
                }
                Encoding.Latin1.GetBytes(range.Name, body.AsSpan(Header, name.Length));
                name = range.Name;
                if (zone.AsSpan(range.StartOffset, range.EndOffset - range.StartOffset).SequenceEqual(body))
                {
                    identical++;
                    continue;
                }
            }
            if (!animation.Clip.IsEventOnly && animation.Clip.DecodePose(animation.Zone, out _) == null)
            {
                Skip("motion data could not be decoded");
                continue;
            }
            transfers.Add(new(new WaWImportItem("xanim", name, index == null) { Selected = false }, index, body, animation.Clip));
        }
        return transfers;
    }
}
