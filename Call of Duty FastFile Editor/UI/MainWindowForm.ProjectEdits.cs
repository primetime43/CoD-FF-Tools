using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    // Keep UI objects, absolute paths, undo stacks and original bytes out of the portable file.
    private static WaWModFile ExportEdits(ProjectMember member)
    {
        var edits = member.Current;
        return new(member.Name, member.Fingerprint)
        {
            Raw = edits.Raw.Keys.Union(edits.Sizes.Keys).Select(node => new WaWModRaw(node.StartOfFileHeader,
                node.FileName, edits.Raw.GetValueOrDefault(node), edits.Sizes.TryGetValue(node, out int size) ? size : null)).ToArray(),
            Localized = edits.Localized.ToDictionary(e => e.Key.StartOfFileHeader, e => e.Value),
            Cells = edits.Cells.Values.ToArray(),
            Menus = edits.Menus.ToDictionary(e => e.Key, e => e.Value.Text),
            Values = edits.Values.Select(e =>
            {
                var v = e.Value;
                string? provider = v.Weapon is { } key ? edits.Providers.GetValueOrDefault(key) : null;
                return new WaWModValue(e.Key, v.Current, v.Type, v.Name, v.Format, v.OldLink, v.NewLink,
                    v.Weapon?.Pool, v.Weapon?.Field, Path.GetFileName(provider), v.Emitter?.Pool);
            }).ToArray(),
            Lights = edits.Lights,
            Clips = edits.Clips.ToDictionary(e => e.Key, e => e.Value.State),
            Entities = edits.Entities.Select(e => new WaWModEntity(e.Key.Offset, e.Key.Key, e.Value.Position)).ToArray(),
            DoorCosts = edits.DoorCosts.Select(e => new WaWModDoorCost(e.Key.Offset, e.Key.Target, e.Value.Cost)).ToArray(),
            Links = edits.Links.Select(e => new WaWModLink(e.Key.Offset, e.Key.Node, e.Key.Link, e.Value.Removed)).ToArray(),
            Props = edits.Poses.Keys.Union(edits.Removed).Select(key => new WaWModProp(key.Pool, key.Index,
                edits.Poses.TryGetValue(key, out var pose) ? pose : null, edits.Removed.Contains(key))).ToArray()
        };
    }

    // Only called on freshly decompressed members, before replacing the live workspace.
    private static EditState ImportEdits(ProjectMember member, WaWModFile saved, IReadOnlyDictionary<string, string> paths)
    {
        var edits = new EditState();
        var zone = member.File.OpenedFastFileZone.Data;
        if (saved.Values.Length > 0) ImportValues(member, saved.Values, edits, paths);
        var records = member.Records;
        foreach (var raw in saved.Raw)
        {
            var node = records.RawFileNodes.SingleOrDefault(n => n.StartOfFileHeader == raw.Offset && n.FileName == raw.Name)
                ?? throw new InvalidDataException($"Missing raw file {raw.Name} at 0x{raw.Offset:X}.");
            if (raw.Text != null)
            {
                if (node.IsImage) throw new InvalidDataException($"Cannot load a text edit for {raw.Name}.");
                edits.Raw.Add(node, raw.Text);
                node.RawFileContent = raw.Text;
                node.HasUnsavedChanges = true;
            }
            if (raw.Allocation is int size)
            {
                ValidateWaWRawSize(node, size);
                edits.Sizes.Add(node, size);
            }
        }
        foreach (var edit in saved.Cells)
        {
            var table = records.StringTables.SingleOrDefault(t => t.WaWPool == edit.Pool)?.WaWTable
                ?? throw new InvalidDataException($"Missing string table at pool offset 0x{edit.Pool:X}.");
            WaWStringTableEditor.Validate(table, edit);
            if (!edits.Cells.TryAdd((edit.Pool, edit.Index), edit))
                throw new InvalidDataException($"Duplicate cell edit in {table.Name}.");
        }
        foreach (var (offset, text) in saved.Localized)
        {
            var entry = records.LocalizedEntries.Single(l => l.StartOfFileHeader == offset);
            if (WaWLocalizeEditError(entry, text) is { } error) throw new InvalidDataException(error);
            edits.Localized.Add(entry, text);
            entry.LocalizedText = text;
        }
        foreach (var (offset, text) in saved.Menus)
        {
            var menu = records.MenuLists.SelectMany(l => l.Menus).First(m => m.StartOffset == offset);
            edits.Menus.Add(offset, (menu.StringContent, text ?? throw new InvalidDataException("Missing menu text.")));
            menu.HasUnsavedChanges = true;
            menu.StringContent = text;
        }

        var ranges = records.WaWAssetRanges;
        foreach (var (offset, patch) in saved.Lights)
        {
            var light = ranges.SelectMany(a => a.PrimaryLights ?? []).Single(l => l.RecordOffset == offset);
            var validated = WaWPrimaryLightEditor.CreatePatch(zone, light, WaWPrimaryLightEditor.ReadPatch(patch, light));
            if (!validated.AsSpan().SequenceEqual(patch)) throw new InvalidDataException($"Invalid light at 0x{offset:X}.");
            edits.Lights.Add(offset, patch);
        }
        if (saved.Clips.Count > 0)
        {
            var brushes = ranges.Where(r => r.CollisionMap.HasValue)
                .SelectMany(r => WaWPlayerClip.Read(zone, r.CollisionMap!.Value)).ToDictionary(b => b.Offset);
            foreach (var (offset, state) in saved.Clips)
            {
                var brush = brushes[offset];
                brush.Validate(state);
                edits.Clips.Add(offset, (brush, state));
            }
        }
        foreach (int offset in saved.Entities.Select(e => e.Offset).Union(saved.DoorCosts.Select(e => e.Offset)))
        {
            var body = ranges.Select(r => r.CollisionMap?.MapEntities ?? r.MapEntities)
                .First(b => b?.TextOffset == offset)!.Value;
            var source = ClipMapParser.ParseVerifiedMapEnts(zone, body)
                ?? throw new InvalidDataException($"Missing map entities at 0x{offset:X}.");
            foreach (var e in saved.Entities.Where(e => e.Offset == offset))
            {
                if (!source.Entities.Any(entity => entity.SourceOffset - offset == e.Key) ||
                    !WaWMapEntities.TryReadVector(e.Position, out _))
                    throw new InvalidDataException($"Invalid entity position at 0x{offset + e.Key:X}.");
                edits.Entities.Add((offset, e.Key), (source, e.Position));
            }
            if (!saved.DoorCosts.Any(c => c.Offset == offset)) continue;
            var doors = WaWZombieDoor.Read(source.Entities.Select(e => e.Properties).ToArray()).ToDictionary(d => d.Target);
            foreach (var cost in saved.DoorCosts.Where(c => c.Offset == offset))
            {
                if (!doors.TryGetValue(cost.Target, out var door) || door.ReadOnlyReason != null ||
                    !edits.DoorCosts.TryAdd((offset, cost.Target), new(source, door, cost.Cost)))
                    throw new InvalidDataException($"Invalid door price for {cost.Target}.");
            }
            PatchEntities(zone, source, saved.Entities.Where(e => e.Offset == offset).ToDictionary(e => e.Key, e => e.Position),
                edits.DoorCosts.Values);
        }
        foreach (var group in saved.Links.GroupBy(e => e.Offset))
        {
            var graph = ranges.First(r => r.Navigation?.HeaderOffset == group.Key).Navigation!;
            _ = WaWNavigationLinkEditor.CreatePatch(zone, graph, group.ToDictionary(l => (l.Node, l.Link), l => l.Removed));
            foreach (var e in group) edits.Links.Add((group.Key, e.Node, e.Link), (graph, e.Removed));
        }
        foreach (var prop in saved.Props)
        {
            var world = ranges.First(r => r.PoolOffset == prop.Pool).GraphicsWorld;
            if (world == null || (uint)prop.Index >= world.Models.Count || prop.Pose == null && !prop.Removed)
                throw new InvalidDataException($"Invalid placement #{prop.Index}.");
            if (prop.Pose is { } pose) edits.Poses.Add((prop.Pool, prop.Index), pose);
            if (prop.Removed && !edits.Removed.Add((prop.Pool, prop.Index)))
                throw new InvalidDataException($"Duplicate removal #{prop.Index}.");
        }
        return edits;
    }

    private static void ImportValues(ProjectMember member, WaWModValue[] patches, EditState edits,
        IReadOnlyDictionary<string, string> paths)
    {
        var zone = member.File.OpenedFastFileZone.Data;
        var ranges = member.Records.WaWAssetRanges;
        foreach (var p in patches)
        {
            if (p.Offset < member.File.OpenedFastFileZone.AssetPoolEndOffset || p.Offset > zone.Length - p.Bytes.Length)
                throw new InvalidDataException($"Invalid value range at 0x{p.Offset:X}.");
            var original = zone.AsSpan(p.Offset, p.Bytes.Length).ToArray();
            (int Pool, int Field)? weapon = p.WeaponPool is int pool ? (pool, p.WeaponField!.Value) : null;
            if (weapon is { } key && p.Provider != null) edits.Providers.Add(key, paths[p.Provider]);
            edits.Values.Add(p.Offset, new(original, p.Bytes, p.Type, p.Name, p.Format, p.OldLink, p.NewLink, weapon));
            p.Bytes.CopyTo(zone, p.Offset);
        }
        var parsed = ParseAssetRecords(member.File);
        // Recompute the shared effect lifetime through the same editor used by undo/redo.
        var emitters = patches.Where(p => p.EmitterPool.HasValue).ToArray();
        foreach (var p in emitters) edits.Values[p.Offset].Original.CopyTo(zone, p.Offset);
        foreach (var p in emitters)
        {
            var asset = ranges.Single(r => r.PoolOffset == p.EmitterPool);
            var before = asset.Effect!.Elements.Single(e => e.Offset == p.Offset);
            var after = parsed.WaWAssetRanges.Single(r => r.PoolOffset == p.EmitterPool).Effect!.Elements[before.Index];
            WaWEffectEditor.Apply(zone, asset, after);
            if (p.Bytes.Length != WaWEffectEditor.EditableSize || !zone.AsSpan(p.Offset, p.Bytes.Length).SequenceEqual(p.Bytes))
                throw new InvalidDataException($"Invalid emitter at 0x{p.Offset:X}.");
            edits.Values[p.Offset] = edits.Values[p.Offset] with { Emitter = new(asset.PoolOffset, before, after) };
        }
        if (emitters.Length > 0) parsed = ParseAssetRecords(member.File);
        if (!parsed.WaWAssetRanges.Select(ZoneRangeBounds).SequenceEqual(ranges.Select(ZoneRangeBounds)) ||
            parsed.WaWStructure?.Issues.Any(i => i.Severity == WaWValidationSeverity.Error) != false)
            throw new InvalidDataException("Project edits would invalidate the original zone structure.");
        member.Records = parsed;
    }
}
