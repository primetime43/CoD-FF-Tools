using System.Text;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private readonly ToolStripStatusLabel _saveState = new() { Visible = false };
    private readonly HashSet<LocalizedEntry> _pendingWaWLocalize = [];
    private readonly Dictionary<RawFileNode, int> _pendingWaWRawSizes = [];

    private sealed record EmitterChange(int Pool, WaWEffectElement Before, WaWEffectElement After);
    private sealed record ValueChange(byte[] Original, byte[] Current, string Type, string Name, string Format,
        string? OldLink = null, string? NewLink = null, (int Pool, int Field)? Weapon = null, EmitterChange? Emitter = null);
    private readonly Dictionary<int, ValueChange> _pendingWaWValues = [];
    private readonly Dictionary<MenuDef, string> _originalMenuText = [];
    private readonly Dictionary<(int Pool, int Field), string> _pendingWaWProviders = [];
    private int _textureRevision;

    private void ApplyWaWImageEdit(WaWImageReplacement edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var before = zone.AsSpan(edit.Offset, edit.Size).ToArray();
        edit.Apply(zone);
        TrackWaWBytes(edit.Offset, before, "Image", $"{edit.Name} · face {edit.Face}", "Image");
        _textureRevision++;
        _menuDependencies?.ClearTextures();
        _menuPreview?.Invalidate();
    }

    private void TrackWaWBytes(int offset, byte[] before, string type, string name, string format,
        string? oldLink = null, string? newLink = null, (int Pool, int Field)? weapon = null, EmitterChange? emitter = null)
    {
        // Keep the first value across repeated edits, including a change back to the loaded value.
        var current = _openedFastFile.OpenedFastFileZone.Data.AsSpan(offset, before.Length);
        if (_pendingWaWValues.TryGetValue(offset, out var prior))
        {
            if (current.SequenceEqual(prior.Current)) return;
            before = prior.Original;
            oldLink = prior.OldLink;
            if (emitter != null && prior.Emitter != null) emitter = emitter with { Before = prior.Emitter.Before };
        }
        if (current.SequenceEqual(before))
        {
            _pendingWaWValues.Remove(offset);
            if (weapon.HasValue) _pendingWaWProviders.Remove(weapon.Value);
        }
        else _pendingWaWValues[offset] = new(before, current.ToArray(), type, name, format, oldLink, newLink, weapon, emitter);
        if (!weapon.HasValue) UpdateWaWSaveState();
    }

    private void TrackWaWValueEdit(WaWStringReferences references, int offset, byte[] before, string type, WaWZoneValidation? structure = null)
    {
        var ranges = references.AssetRanges;
        var asset = ranges.FirstOrDefault(r => offset >= r.StartOffset && offset < r.EndOffset);
        TrackWaWBytes(offset, before, type, asset.Name ?? $"Asset at 0x{asset.StartOffset:X}", type);
        RefreshValueReferences(ranges, structure);
    }

    private void RefreshValueReferences(IReadOnlyList<WaWAssetRange> ranges, WaWZoneValidation? structure = null)
    {
        _processResult!.WaWAssetRanges = ranges;
        if (structure != null) _processResult.WaWStructure = structure;
        RefreshWaWMaterialDetails(ranges);
        var byPool = ranges.ToDictionary(r => r.PoolOffset);
        foreach (var (_, row) in _allAssetPoolItems)
            if (row.Tag is WaWAssetRange prior && byPool.TryGetValue(prior.PoolOffset, out var current))
                row.Tag = current;
    }

    private void RecordWaWEdit(WaWValueEdit edit) =>
        TrackWaWValueEdit(edit.References, edit.Offset, edit.OriginalBytes, edit.Kind switch
        {
            WaWValueKind.PhysicsConstraint => "Physics constraint", WaWValueKind.PhysicsPreset => "Physics preset",
            _ => edit.Kind.ToString()
        }, edit.Structure);

    private WaWAssetRange ApplyWaWSoundEdit(WaWAssetRange asset, int index, WaWSoundAlias alias)
    {
        var edit = WaWValueEditor.SetSound(_openedFastFile.OpenedFastFileZone.Data, asset, index, alias);
        RecordWaWEdit(edit);
        return edit.References.AssetRanges.First(a => a.PoolOffset == asset.PoolOffset);
    }

    private WaWPhysicsPreset ApplyWaWPresetEdit(WaWPhysicsPreset preset, WaWPhysicsPreset updated)
    {
        var edit = WaWValueEditor.SetPreset(_openedFastFile.OpenedFastFileZone.Data, preset, updated);
        RecordWaWEdit(edit);
        return edit.References.AssetRanges.SelectMany(a => a.PhysicsAssets ?? [])
            .OfType<WaWPhysicsPreset>().First(p => p.Offset == preset.Offset);
    }

    private WaWAssetRange ApplyWaWEffectEdit(WaWAssetRange asset, WaWEffectElement edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var before = zone.AsSpan(edit.Offset, WaWEffectEditor.EditableSize).ToArray();
        var references = WaWEffectEditor.Apply(zone, asset, edit);
        var updated = references.AssetRanges.First(r => r.PoolOffset == asset.PoolOffset);
        TrackWaWBytes(edit.Offset, before, "Effect", $"{asset.Name} · emitter {edit.Index}", "Effect",
            emitter: new(asset.PoolOffset, asset.Effect!.Elements[edit.Index], updated.Effect!.Elements[edit.Index]));
        RefreshValueReferences(references.AssetRanges);
        return updated;
    }

    private void TrackWaWWeaponEdit(WaWAssetRange original, WaWAssetRange current, IEnumerable<int> fields, byte[] before)
    {
        foreach (int index in fields)
        {
            var field = WaWWeaponDefinition.Field(index);
            var oldLink = original.WeaponPreview!.FieldNames.GetValueOrDefault(index);
            var newLink = current.WeaponPreview!.FieldNames.GetValueOrDefault(index);
            int? inline = original.WeaponPreview.InlineTextOffset(index);
            int offset = inline ?? original.StartOffset + index;
            int size = inline.HasValue ? oldLink!.Length : field.Size;
            TrackWaWBytes(offset, before.AsSpan(offset - original.StartOffset, size).ToArray(), "Weapon",
                $"{original.Name} · {field.Name}", "Weapon", oldLink, newLink, (original.PoolOffset, index));
        }
        UpdateWaWSaveState();
    }

    private bool HasPendingWaWSave => _pendingWaWValues.Count != 0 || HasPendingMapEdits || _pendingWaWLocalize.Count != 0 || _pendingWaWRawSizes.Count != 0 ||
        _directZoneValueEdits != 0 || _rawFileNodes?.Any(file => file.HasUnsavedChanges) == true ||
        _menuLists?.Any(list => list.Menus.Any(menu => menu.HasUnsavedChanges)) == true;

    private void UpdateWaWSaveState() => UpdateWaWSaveState(null);

    private void UpdateWaWSaveState(object? typing)
    {
        if (!IsWaWPs3Open)
            return;
        RecordPendingEdit(typing);
        bool pending = HasPendingWaWSave;
        _hasUnsavedChanges = pending;
        if (pending && !Text.EndsWith('*'))
            Text += "*";
        else if (!pending && Text.EndsWith('*'))
            Text = Text[..^1];
        _saveState.LinkColor = ThemeManager.Accent;
        _saveState.IsLink = pending;
        _saveState.Text = "Review changes…";
        _saveState.Visible = pending;
    }

    private bool ConfirmWaWSave()
    {
        if (_menuPropsGrid?.EndEdit() == false)
            return false;
        if (!HasPendingWaWSave)
            return true;
        var choice = MessageBox.Show(this, "Save your changes before closing this file?", "Unsaved Changes",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return choice == DialogResult.No || (choice == DialogResult.Yes && TrySaveWaWEdits());
    }

    private static string? WaWLocalizeEditError(LocalizedEntry entry, string text)
    {
        int capacity = entry.KeyStartOffset - entry.StartOfFileHeader - 9;
        if (capacity < 0 || entry.StartOfFileHeader <= 0 || text.Length > capacity)
            return $"'{entry.Key}' must fit within its original {Math.Max(0, capacity):N0}-byte text allocation.";
        if (text.Any(character => character == '\0' || character > '\xFF'))
            return $"'{entry.Key}' requires Latin-1 text.";
        return null;
    }

    private int WaWRawAllocation(RawFileNode node) => _pendingWaWRawSizes.GetValueOrDefault(node, node.MaxSize);
    private int WaWRawSaveSize(RawFileNode node) => _pendingWaWRawSizes.TryGetValue(node, out int size)
        ? size : Math.Max(node.ContentByteCount, node.MaxSize);

    private void StageWaWRawSize(RawFileNode node, int size)
    {
        ValidateWaWRawSize(node, size);
        if (size == node.MaxSize)
            _pendingWaWRawSizes.Remove(node);
        else
            _pendingWaWRawSizes[node] = size;
        if (ReferenceEquals(filesTreeView.SelectedNode?.Tag, node))
            RefreshSelectionStatus();
        UpdateWaWSaveState();
    }

    private static void ValidateWaWRawSize(RawFileNode node, int size)
    {
        if (!node.FitsAllocation(size))
            throw new InvalidDataException($"The requested allocation for '{node.FileName}' would truncate its content. Remove that content or increase the allocation.");
    }

    private bool TrySaveWaWEdits(string? saveAs = null)
    {
        if (_menuPropsGrid?.EndEdit() == false)
            return false;
        if (saveAs == null && !HasPendingWaWSave)
            return true;

        UseWaitCursor = true;
        try
        {
            SaveWaWEdits(saveAs);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    private void SaveWaWEdits(string? saveAs)
    {
        var file = _openedFastFile;
        string? target = saveAs ?? (file.IsFromZoneFile ? null : file.FfFilePath);
        bool changeFile = saveAs != null && (file.IsFromZoneFile || !SamePath(saveAs, file.FfFilePath));
        if (target != null && SamePath(target, file.ZoneFilePath))
            throw new InvalidOperationException("Choose a FastFile destination other than the open zone.");

        string zonePath = file.ZoneFilePath;
        if (changeFile)
        {
            zonePath = Path.ChangeExtension(target!, ".zone");
            if (File.Exists(zonePath) || SamePath(target!, zonePath))
                zonePath = target + $".{Guid.NewGuid():N}.zone";
        }

        var selectedTab = mainTabControl.SelectedTab;
        string? selectedRawFile = (filesTreeView.SelectedNode?.Tag as RawFileNode)?.FileName;
        int? scriptOffset = _activeScript != null ? ScriptArea.Caret.Offset : null;
        byte[] data = (byte[])file.OpenedFastFileZone.Data.Clone();
        var rawFiles = new Dictionary<int, byte[]>();
        foreach (var node in (_rawFileNodes ?? []).Where(node => node.HasUnsavedChanges || _pendingWaWRawSizes.ContainsKey(node)))
        {
            byte[] content = node.GetContentBytes();
            int size = WaWRawSaveSize(node);
            ValidateWaWRawSize(node, size);
            Array.Resize(ref content, size);
            rawFiles.Add(node.StartOfFileHeader, content);
        }

        var plan = new WaWPs3SavePlan(file.ZoneFilePath, _assetCatalog, rawFiles);
        foreach (var (offset, change) in _pendingWaWValues)
            plan.ExpectBytes(offset, change.Current);
        var weapons = _pendingWaWValues.Values.Where(v => v.Weapon.HasValue).Select(v => v.Weapon!.Value.Pool).ToHashSet();
        var effects = _pendingWaWValues.Values.Where(v => v.Emitter != null).Select(v => v.Emitter!.Pool).ToHashSet();
        foreach (var range in _processResult!.WaWAssetRanges)
        {
            if (weapons.Contains(range.PoolOffset) && WaWWeaponDefinition.CanEdit(range))
                plan.ExpectWeaponLinks(range);
            if (effects.Contains(range.PoolOffset) && range.Effect != null)
            {
                byte[] duration = new byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(duration, range.Effect.LoopingLife);
                plan.ExpectBytes(range.StartOffset + WaWEffectEditor.LoopingLifeOffset, duration);
            }
        }
        foreach (var ((pool, field), path) in _pendingWaWProviders)
            plan.ExpectWeaponProvider(pool, field, path);

        void ApplyPatch(int offset, byte[] bytes)
        {
            plan.ExpectBytes(offset, bytes);
            bytes.CopyTo(data, offset);
        }

        foreach (var entry in _pendingWaWLocalize)
        {
            int start = entry.StartOfFileHeader + 8;
            int size = entry.KeyStartOffset - start - 1;
            if (entry.StartOfFileHeader <= 0 || size < 0 || entry.TextBytes.Length > size ||
                entry.TextBytes.AsSpan().Contains((byte)0))
                throw new InvalidDataException($"Localize entry '{entry.Key}' must fit within its original text allocation.");
            byte[] text = new byte[size];
            Array.Fill(text, (byte)' ');
            entry.TextBytes.CopyTo(text, 0);
            ApplyPatch(start, text);
        }
        foreach (var (offset, pending) in _pendingEntityMoves)
        {
            var original = data.AsSpan(offset, pending.Source.DataSize);
            if (!string.Equals(Encoding.Latin1.GetString(original).TrimEnd('\0'), pending.Source.RawText,
                    StringComparison.Ordinal))
                throw new InvalidDataException("The entity text changed after the map was opened. Export the moved entities before reloading.");
            ApplyPatch(offset, WaWMapEntityOriginEditor.Replace(original, pending.Positions));
        }
        foreach (var (offset, patch) in _pendingLightEdits)
            ApplyPatch(offset, patch);
        foreach (var (brush, state) in _pendingClips.Values)
            foreach (var (offset, bytes) in brush.Patches(data, state))
                ApplyPatch(offset, bytes);
        int moved = 0, synchronized = 0;
        foreach (var (pool, placements) in _pendingPlacements)
        {
            if (placements.Count == 0) continue;
            var world = _processResult.WaWAssetRanges.FirstOrDefault(asset => asset.PoolOffset == pool);
            foreach (var (index, pose) in placements)
            {
                if (_removedPlacements.GetValueOrDefault(pool)?.Contains(index) == true) continue;
                if (plan.ApplyPlacement(data, world, index, pose, _processResult.WaWAssetRanges)) synchronized++;
                moved++;
            }
        }
        foreach (var (offset, pending) in _pendingNavigationEdits)
            ApplyPatch(offset, WaWNavigationLinkEditor.CreatePatch(data, pending.Graph, pending.Links));

        int menus = _menuLists?.Sum(list => list.Menus.Count(menu => menu.HasUnsavedChanges)) ?? 0;
        if (menus != 0)
            ApplyMenuFileChangesToZone(data, plan);
        bool repairBlock4 = _processResult?.WaWStructure?.UsesWholeZoneBlock4 == true;
        if (rawFiles.Count != 0)
            data = WaWPs3RawFileEditor.Replace(data, rawFiles);
        else if (repairBlock4)
            plan.RepairWholeZoneBlock4(data);
        foreach (var (pool, indices) in _removedPlacements)
            if (indices.Count != 0)
                data = plan.RemovePlacements(data, pool, indices);

        var verifiedEdits = new List<string>();
        if (repairBlock4)
            verifiedEdits.Add("Block 4 size corrected");
        Add(rawFiles.Count, "raw files");
        Add(_pendingWaWLocalize.Count, "localized strings");
        Add(_pendingEntityMoves.Values.Sum(move => move.Positions.Count), "entity positions");
        Add(_pendingLightEdits.Count, "lights");
        Add(_pendingClips.Count, "player collision brushes");
        Add(synchronized, "XModel placements with static collision");
        Add(moved - synchronized, "visual-only XModel placements");
        Add(_removedPlacements.Values.Sum(indices => indices.Count), "removed XModels with static collision");
        Add(_pendingNavigationEdits.Values.Sum(edit => edit.Links.Count), "navigation links");
        Add(menus + _pendingWaWValues.Count, "asset value edits");

        int verified = WaWPs3VerifiedSave.Save(data, zonePath, target, plan);

        if (changeFile)
            _openedFastFile = new FastFile(target!, zonePath);
        ClearPendingMapEdits();
        _pendingWaWValues.Clear();
        _pendingWaWProviders.Clear();
        _pendingWaWLocalize.Clear();
        _pendingWaWRawSizes.Clear();
        _hasUnsavedChanges = false;
        _directZoneValueEdits = 0;
        var sources = _scriptProviders.ToArray();
        RefreshZoneData();
        foreach (var (path, scripts) in sources) _scriptProviders[path] = scripts;
        if (sources.Length > 0) ScriptSourcesChanged();
        EnableUI_Elements();
        this.SetProgramTitle(target ?? $"{zonePath} (Zone File)");
        UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, _openedFastFile);
        if (selectedTab != null && mainTabControl.TabPages.Contains(selectedTab))
            mainTabControl.SelectedTab = selectedTab;
        if (selectedRawFile != null && _rawFileNodes?.FirstOrDefault(node => node.FileName == selectedRawFile) is { } raw)
        {
            filesTreeView.SelectedNode = FindTreeNodeByTag(filesTreeView.Nodes, raw);
            if (scriptOffset.HasValue && _activeScript == raw) Jump(textEditorControlEx1, scriptOffset.Value, 0);
        }
        if (changeFile)
        {
            RememberOpenedFile(target!);
            DeleteWorkingZone(file);
        }
        _saveState.IsLink = false;
        _saveState.Text = $"Saved and verified · {verified:N0} asset ranges" +
            (verifiedEdits.Count == 0 ? "" : $" · {string.Join(", ", verifiedEdits)}");
        _saveState.Visible = true;

        void Add(int count, string label)
        {
            if (count != 0)
                verifiedEdits.Add($"{count:N0} {label}");
        }
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private void DeleteWorkingZone(FastFile file)
    {
        if (file.IsFromZoneFile || keepZoneFileToolStripMenuItem.Checked)
            return;
        try { File.Delete(file.ZoneFilePath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
