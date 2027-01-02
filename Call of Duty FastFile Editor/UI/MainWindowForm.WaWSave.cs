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

    private sealed record ValueChange(byte[] Original, byte[] Current, string Type, string Name, string Format,
        string? OldLink = null, string? NewLink = null, (int Pool, int Field)? Weapon = null, WaWFixedEmitterEdit? Emitter = null,
        WaWFixedSoundEdit? Sound = null, WaWFixedAnimationEdit? Animation = null, WaWFixedMaterialEdit? Material = null,
        WaWFixedImageEdit? Image = null, WaWFixedRenderingEdit? Rendering = null, WaWFixedCurveEdit? Curves = null,
        WaWFixedPhysicsEdit? Physics = null, WaWFixedDestructibleEdit? Destructible = null, WaWFixedMenuEdit? Menu = null,
        WaWFixedMaterialAssignment? Assignment = null, int? WeaponBindingIndex = null);
    private readonly Dictionary<int, ValueChange> _pendingWaWValues = [];
    private readonly Dictionary<MenuDef, string> _originalMenuText = [];
    private readonly Dictionary<(int Pool, int Field), string> _pendingWaWProviders = [];
    private int _textureRevision;

    private bool CanEditWaWImages => IsWaWPs3Open ||
        WaWFeatures.Target is Platform.PC or Platform.Wii && UsesWaWPendingEdits;

    private void ApplyWaWImageEdit(WaWImageReplacement edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        if (!CanEditWaWImages || _pendingWaWValues.TryGetValue(edit.Offset, out var prior) &&
            !zone.AsSpan(edit.Offset, edit.Size).SequenceEqual(prior.Current))
            throw new InvalidDataException("This texture is read-only or has changed. Reopen the image.");
        var before = zone.AsSpan(edit.Offset, edit.Size).ToArray();
        edit.Apply(zone);
        TrackWaWBytes(edit.Offset, before, "Image", $"{edit.Name} · face {edit.Face}", "Image",
            image: WaWFeatures.FixedLayout ? edit : null);
        _textureRevision++;
        _menuDependencies?.ClearTextures();
        _menuPreview?.Invalidate();
    }

    private void TrackWaWBytes(int offset, byte[] before, string type, string name, string format,
        string? oldLink = null, string? newLink = null, (int Pool, int Field)? weapon = null, WaWFixedEmitterEdit? emitter = null,
        WaWFixedSoundEdit? sound = null, WaWFixedAnimationEdit? animation = null, WaWFixedMaterialEdit? material = null,
        WaWImageReplacement? image = null, WaWFixedRenderingEdit? rendering = null, WaWFixedCurveEdit? curves = null,
        WaWFixedPhysicsEdit? physics = null, WaWFixedDestructibleEdit? destructible = null, WaWFixedMenuEdit? menu = null,
        WaWFixedMaterialAssignment? assignment = null, int? weaponBindingIndex = null)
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
        else
        {
            var snapshot = current.ToArray();
            _pendingWaWValues[offset] = new(before, snapshot, type, name, format, oldLink, newLink, weapon,
                emitter, sound, animation, material, image?.StagedEdit(snapshot), rendering, curves, physics, destructible, menu, assignment, weaponBindingIndex);
        }
        if (!weapon.HasValue) UpdateWaWSaveState();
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

    private void RecordWaWEdit(WaWValueEdit edit)
    {
        var range = edit.References.AssetRanges.FirstOrDefault(r => edit.Offset >= r.StartOffset && edit.Offset < r.EndOffset);
        string name = range.Name ?? $"Asset at 0x{range.StartOffset:X}";
        string format = edit.Kind switch
        {
            WaWValueKind.PhysicsConstraint => "Physics constraint", WaWValueKind.PhysicsPreset => "Physics preset",
            _ => edit.Kind.ToString()
        };
        string type = format;
        if (edit.Kind == WaWValueKind.EffectCurves)
        {
            var element = range.Effect!.Elements.Single(e => (e.VelocityCount > 0 ? e.VelocityOffset : e.AppearanceOffset) == edit.Offset);
            type = "Effect";
            name += $" · emitter {element.Index} · curves";
            format = $"Curves/{element.VelocityCount}";
        }
        else if (edit.Kind is WaWValueKind.BaseHealth or WaWValueKind.BreakHealth)
        {
            var pieces = range.Destructible!.Pieces;
            int piece = Enumerable.Range(0, pieces.Count).Last(i => pieces[i].Offset <= edit.Offset);
            type = "Destructible";
            name += $" · piece {piece + 1}";
            if (edit.Kind == WaWValueKind.BreakHealth)
                name += $" · stage {pieces[piece].Stages.Count(s => s.Offset <= edit.Offset)}";
        }
        TrackWaWBytes(edit.Offset, edit.OriginalBytes, type, name, format);
        RefreshValueReferences(edit.References.AssetRanges, edit.Structure);
    }

    private bool CanEditWaWTiming(WaWAssetRange asset) => IsWaWPs3Open ? WaWValueEditor.CanEditTiming(asset) :
        WaWFeatures.FixedLayout && UsesWaWPendingEdits && asset.Animation != null && _assetCatalog.Entries.Any(e =>
            e.PoolOffset == asset.PoolOffset && e.TypeName == "xanim" && e.Editable);

    private WaWAssetRange ApplyWaWTiming(WaWAssetRange asset, float rate)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        if (IsWaWPs3Open)
        {
            var edit = WaWValueEditor.SetFrameRate(zone, asset, rate);
            RecordWaWEdit(edit);
            return edit.References.AssetRanges.First(r => r.PoolOffset == asset.PoolOffset);
        }

        var platform = WaWFeatures.Target!.Value;
        var entry = _assetCatalog.Entries.FirstOrDefault(e => e.PoolOffset == asset.PoolOffset);
        var ranges = _processResult!.WaWAssetRanges.ToArray();
        int slot = Array.FindIndex(ranges, r => r.PoolOffset == asset.PoolOffset);
        if (entry == null || slot < 0 || asset.Animation is not { } clip || ranges[slot].Animation != clip)
            throw new InvalidDataException("The animation has changed. Reopen the clip.");
        var change = new WaWFixedAnimationEdit(asset.PoolOffset, asset.StartOffset, rate);
        int offset = change.FieldOffset(platform);
        byte[] original = zone.AsSpan(offset, 8).ToArray();
        if (_pendingWaWValues.TryGetValue(offset, out var prior) && !original.AsSpan().SequenceEqual(prior.Current))
            throw new InvalidDataException("The timing bytes have changed. Reopen the clip.");
        float frequency = change.Apply(zone, platform, entry, clip);
        ranges[slot] = asset with { Animation = clip with { FrameRate = rate, Frequency = frequency } };
        RefreshValueReferences(ranges);
        TrackWaWBytes(offset, original, "Animation", entry.DisplayName,
            platform == Platform.PC ? "PC animation" : "Animation", animation: change);
        return ranges[slot];
    }

    private bool CanEditWaWSound(WaWAssetRange asset) => IsWaWPs3Open ? WaWValueEditor.CanEdit(asset) :
        UsesWaWPendingEdits && asset.Sound != null && _assetCatalog.Entries.Any(e =>
            e.PoolOffset == asset.PoolOffset && e.TypeName == "sound" && e.Editable);

    private WaWAssetRange ApplyWaWSoundEdit(WaWAssetRange asset, int index, WaWSoundAlias alias)
    {
        if (WaWFeatures.FixedLayout)
            return ApplyFixedSound(asset, index, alias);
        var edit = WaWValueEditor.SetSound(_openedFastFile.OpenedFastFileZone.Data, asset, index, alias);
        RecordWaWEdit(edit);
        return edit.References.AssetRanges.First(a => a.PoolOffset == asset.PoolOffset);
    }

    private WaWAssetRange ApplyFixedSound(WaWAssetRange asset, int index, WaWSoundAlias alias)
    {
        var platform = WaWFeatures.Target!.Value;
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var entry = _assetCatalog.Entries.FirstOrDefault(e => e.PoolOffset == asset.PoolOffset);
        var ranges = _processResult!.WaWAssetRanges.ToArray();
        int slot = Array.FindIndex(ranges, r => r.PoolOffset == asset.PoolOffset);
        if (entry == null || slot < 0 || ranges[slot].Sound != asset.Sound || asset.Sound == null ||
            (uint)index >= asset.Sound.Aliases.Count || asset.Sound.Aliases[index].WithMix(alias.Mix) != alias)
            throw new InvalidDataException("The sound variant has changed. Reopen the sound list.");

        var change = new WaWFixedSoundEdit(asset.PoolOffset, asset.StartOffset, index, alias.Offset, alias.Mix);
        int offset = change.FieldOffset(platform);
        byte[] original = zone.AsSpan(offset, WaWSoundMix.Size(platform)).ToArray();
        if (WaWSoundMix.Read(original, platform) != asset.Sound.Aliases[index].Mix ||
            _pendingWaWValues.TryGetValue(offset, out var prior) && !original.AsSpan().SequenceEqual(prior.Current))
            throw new InvalidDataException("The mix bytes have changed. Reopen the sound list.");

        var stored = change.Apply(zone, platform, entry);
        if (original.AsSpan().SequenceEqual(zone.AsSpan(offset, original.Length)))
            throw new InvalidDataException("The entered settings produce the same stored values. Change a setting before applying.");
        var aliases = asset.Sound.Aliases.ToArray();
        aliases[index] = alias.WithMix(stored);
        var updated = asset with { Sound = asset.Sound with { Aliases = Array.AsReadOnly(aliases) } };
        ranges[slot] = updated;
        RefreshValueReferences(ranges);
        TrackWaWBytes(offset, original, "Sound", $"{asset.Name} · variant {index + 1}", "Sound",
            sound: change with { Mix = stored });
        return updated;
    }

    private WaWPhysicsViewerForm CreatePhysicsViewer(WaWPhysicsAsset asset, byte[] zone)
    {
        bool editable = asset.NativePlatform == WaWFeatures.Target && (IsWaWPs3Open ||
            asset.NativePlatform is Platform.PC or Platform.Wii && UsesWaWPendingEdits);
        return new(asset, zone, editable ? ApplyWaWPresetEdit : null, editable ? ApplyConstraintEdit : null);
    }

    private WaWAssetRange ApplyFixedDestructible(WaWFixedDestructibleEdit edit)
    {
        var ranges = _processResult!.WaWAssetRanges.ToArray();
        int index = Array.FindIndex(ranges, r => r.PoolOffset == edit.Pool);
        if (index < 0 || WaWFeatures.Target != Platform.Wii || !UsesWaWPendingEdits)
            throw new InvalidDataException("Reopen this destructible before editing.");
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var before = zone.AsSpan(edit.Offset, 4).ToArray();
        var updated = ranges[index] = edit.Apply(zone, ranges[index]);
        string name = $"{updated.Name} · piece {edit.Piece + 1}";
        if (edit.Stage is int stage) name += $" · stage {stage + 1}";
        TrackWaWBytes(edit.Offset, before, "Destructible", name,
            edit.Stage.HasValue ? "BreakHealth" : "BaseHealth", destructible: edit);
        RefreshValueReferences(ranges);
        return updated;
    }

    private WaWPhysicsAsset ApplyFixedPhysics(WaWPhysicsAsset original, Func<int, WaWFixedPhysicsEdit> create)
    {
        var ranges = _processResult!.WaWAssetRanges.ToArray();
        int index = Array.FindIndex(ranges, r => r.PhysicsAssets?.Contains(original) == true);
        if (index < 0 || original.NativePlatform != WaWFeatures.Target || !UsesWaWPendingEdits)
            throw new InvalidDataException("Reopen this physics definition before editing.");
        var edit = create(ranges[index].PoolOffset);
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var before = zone.AsSpan(edit.Offset, edit.Size).ToArray();
        ranges[index] = edit.Apply(zone, original.NativePlatform, ranges[index]);
        string type = original is WaWPhysicsPreset ? "Physics preset" : "Physics constraint";
        TrackWaWBytes(edit.Offset, before, type, original.Name.Value!, type, physics: edit);
        RefreshValueReferences(ranges);
        return ranges[index].PhysicsAssets!.Single(p => p.Offset == original.Offset);
    }

    private WaWPhysicsConstraints ApplyConstraintEdit(WaWPhysicsConstraints definition, int index, float[] v)
    {
        if (!IsWaWPs3Open)
            return (WaWPhysicsConstraints)ApplyFixedPhysics(definition, pool =>
                new(pool, definition, index, v[0], v[1], v[2], v[3], v[4], v[5]));
        var result = WaWValueEditor.SetConstraint(_openedFastFile.OpenedFastFileZone.Data, definition, index,
            v[0], v[1], v[2], v[3], v[4], v[5]);
        RecordWaWEdit(result);
        return result.References.AssetRanges.SelectMany(a => a.PhysicsAssets ?? [])
            .OfType<WaWPhysicsConstraints>().First(c => c.Offset == definition.Offset);
    }

    private WaWPhysicsPreset ApplyWaWPresetEdit(WaWPhysicsPreset preset, WaWPhysicsPreset updated)
    {
        if (!IsWaWPs3Open)
            return (WaWPhysicsPreset)ApplyFixedPhysics(preset, pool => new(pool, preset, updated));
        var edit = WaWValueEditor.SetPreset(_openedFastFile.OpenedFastFileZone.Data, preset, updated);
        RecordWaWEdit(edit);
        return edit.References.AssetRanges.SelectMany(a => a.PhysicsAssets ?? [])
            .OfType<WaWPhysicsPreset>().First(p => p.Offset == preset.Offset);
    }

    private bool CanEditWaWEffects => IsWaWPs3Open || WaWFeatures.FixedLayout && UsesWaWPendingEdits;

    private void ApplyFixedCurves(WaWFixedCurveEdit edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var asset = _processResult!.WaWAssetRanges.FirstOrDefault(r => r.PoolOffset == edit.Pool);
        if (!CanEditWaWEffects || asset.Effect == null || asset.Effect.NativePlatform != WaWFeatures.Target ||
            (uint)edit.Index >= asset.Effect.Elements.Count || edit.Offset > zone.Length - edit.Size)
            throw new InvalidDataException("Reopen the effect before editing curves.");
        var before = zone.AsSpan(edit.Offset, edit.Size).ToArray();
        edit.Apply(zone, asset);
        TrackWaWBytes(edit.Offset, before, "Effect", $"{asset.Name} · emitter {edit.Index} · curves",
            $"Curves/{asset.Effect.Elements[edit.Index].VelocityCount}", curves: edit);
    }

    private WaWAssetRange ApplyWaWEffectEdit(WaWAssetRange asset, WaWEffectElement edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        if (edit.Offset < 0 || edit.Offset > zone.Length - WaWEffectEditor.EditableSize ||
            !CanEditWaWEffects || !WaWEffectEditor.CanEdit(asset) || asset.Effect!.NativePlatform != WaWFeatures.Target)
            throw new InvalidDataException("The current effect is read-only.");
        var before = zone.AsSpan(edit.Offset, WaWEffectEditor.EditableSize).ToArray();
        IReadOnlyList<WaWAssetRange> ranges;
        WaWAssetRange updated;
        if (IsWaWPs3Open)
        {
            ranges = WaWEffectEditor.Apply(zone, asset, edit).AssetRanges;
            updated = ranges.First(r => r.PoolOffset == asset.PoolOffset);
        }
        else
        {
            var current = _processResult!.WaWAssetRanges.ToArray();
            int index = Array.FindIndex(current, r => r.PoolOffset == asset.PoolOffset);
            if (index < 0 || current[index].Effect != asset.Effect || (uint)edit.Index >= asset.Effect.Elements.Count)
                throw new InvalidDataException("Reopen the effect before editing.");
            var change = new WaWFixedEmitterEdit(asset.PoolOffset, asset.Effect.Elements[edit.Index], edit);
            updated = current[index] = change.Apply(zone, asset);
            ranges = current;
        }
        TrackWaWBytes(edit.Offset, before, "Effect", $"{asset.Name} · emitter {edit.Index}", "Effect",
            emitter: new(asset.PoolOffset, asset.Effect!.Elements[edit.Index], updated.Effect!.Elements[edit.Index]));
        RefreshValueReferences(ranges);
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
                $"{original.Name} · {field.Name}", original.WeaponPlatform == Platform.PC ? "PC weapon" : "Weapon",
                oldLink, newLink, (original.PoolOffset, index));
        }
        UpdateWaWSaveState();
    }

    private bool HasPendingWaWSave => _pendingCells.Count != 0 || _pendingWaWValues.Count != 0 || HasPendingMapEdits || _pendingWaWLocalize.Count != 0 || _pendingWaWRawSizes.Count != 0 ||
        _directZoneValueEdits != 0 || _rawFileNodes?.Any(file => file.HasUnsavedChanges) == true ||
        _menuLists?.Any(list => list.Menus.Any(menu => menu.HasUnsavedChanges)) == true;

    private void UpdateWaWSaveState() => UpdateWaWSaveState(null);

    private void UpdateWaWSaveState(object? typing)
    {
        if (!UsesWaWPendingEdits)
            return;
        RecordPendingEdit(typing);
        QueueWorkspace();
        bool pending = HasPendingWaWSave;
        _hasUnsavedChanges = pending;
        if (_member != null)
        {
            if (!_restoring) UpdateProjectBar();
            return;
        }
        if (pending && !Text.EndsWith('*'))
            Text += "*";
        else if (!pending && Text.EndsWith('*'))
            Text = Text[..^1];
        _saveState.Visible = false;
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

    private bool CanResizeWaWLocalizedText => WaWFeatures.FixedLayout && _assetCatalog.HasNativeLayout;

    private static string? WaWLocalizeEditError(LocalizedEntry entry, string text, Platform? platform = null, bool canResize = false)
    {
        if (entry.IsReadOnlyText || entry.StartOfFileHeader <= 0)
            return $"'{entry.Key}' is read-only.";
        int capacity = entry.KeyStartOffset - entry.StartOfFileHeader - 9;
        return WaWFixedLayoutSave.LocalizedTextError(entry.Key, text, capacity, platform, canResize);
    }

    private int WaWRawAllocation(RawFileNode node) => _pendingWaWRawSizes.GetValueOrDefault(node, node.MaxSize);
    private int WaWRawSaveSize(RawFileNode node) => WaWRawSaveSize(node, _pendingWaWRawSizes);
    private static int WaWRawSaveSize(RawFileNode node, Dictionary<RawFileNode, int> sizes) => sizes.TryGetValue(node, out int size)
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
        if (size > RawFileScanner.MaxRawFileSize)
            throw new InvalidDataException($"A raw file can hold up to {RawFileScanner.MaxRawFileSize:N0} bytes.");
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

    private void SaveWaWEdits(string? saveAs, IReadOnlyDictionary<int, byte[]>? injected = null,
        IReadOnlyDictionary<int, int>? transfer = null)
    {
        var file = _openedFastFile;
        if (_member != null)
        {
            RememberActiveMember();
            if (saveAs == null || !saveAs.EndsWith(".ff", StringComparison.OrdinalIgnoreCase) ||
                _members.Any(m => SamePath(saveAs, m.File.FfFilePath) ||
                    m.Current.Providers.Values.Any(path => SamePath(saveAs, path))))
                throw new InvalidOperationException("Choose a separate .ff output. Project originals and providers are protected.");
            int count = BuildMember(_member, saveAs);
            _saveState.Text = $"Built {Path.GetFileName(saveAs)} · {count:N0} verified asset ranges";
            _saveState.Visible = true;
            StartBootCheck(saveAs, file.FfFilePath);
            return;
        }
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
        int verified;
        List<string> verifiedEdits;
        if (IsCoD4Ps3Open)
        {
            var nodes = _rawFileNodes.Where(n => n.HasUnsavedChanges || _pendingWaWRawSizes.ContainsKey(n) ||
                transfer?.ContainsKey(n.StartOfFileHeader) == true);
            var rawFiles = PrepareRawFiles(nodes, _pendingWaWRawSizes, transfer);
            if (injected != null)
            {
                foreach (var (header, bytes) in injected)
                {
                    var node = _rawFileNodes.Single(n => n.StartOfFileHeader == header);
                    byte[] padded = new byte[Math.Max(node.MaxSize, bytes.Length)];
                    bytes.CopyTo(padded, 0);
                    rawFiles.Add(header, padded);
                }
            }
            var textEdits = _pendingWaWLocalize.ToDictionary(e => e.StartOfFileHeader, e => e.LocalizedText);
            verified = CoD4Ps3RawFileEditor.Save(file.OpenedFastFileZone.Data, zonePath, target, rawFiles, textEdits);
            verifiedEdits = [$"{rawFiles.Count + textEdits.Count} edits"];
        }
        else if (WaWFeatures.FixedLayout)
        {
            if (!UsesWaWPendingEdits)
                throw new InvalidOperationException($"This file is read-only. Only {_assetCatalog.Total.Verified:N0} of " +
                    $"{_assetCatalog.Total.Total:N0} asset ranges were verified. See Asset Pool for the first unsupported record.");
            if (_directZoneValueEdits != 0 || _pendingWaWValues.Values.Any(v => !v.Weapon.HasValue && !v.Sound.HasValue && !v.Animation.HasValue && !v.Material.HasValue && v.Image == null && v.Rendering == null && v.Assignment == null && v.Emitter == null && v.Curves == null && v.Physics == null && v.Destructible == null && v.Menu == null) ||
                _pendingWaWRawSizes.Keys.Any(node => !CanResizeWaWRawFile(node)) || HasOtherMapEdits || _menuLists.Any(l => l.Menus.Any(m => m.HasUnsavedChanges)))
                throw new InvalidOperationException("This layout supports verified raw files, localized text, eligible table cells, menu properties, selected weapon fields, animation timing, local sound mixes, local emitters and curves, physics settings, eligible material assignments, constants, samplers, sort keys and atlases, embedded images, primary lights, navigation links, placements, player clips and inline entity positions.");
            var menuEdits = new List<WaWFixedMenuEdit>();
            var assignmentEdits = new List<WaWFixedMaterialAssignment>();
            var weaponEdits = new List<WaWFixedWeaponEdit>();
            var weaponTableEdits = new List<WaWFixedWeaponTableEdit>();
            var weaponLinks = new List<WaWFixedWeaponLinkEdit>();
            var animationEdits = new List<WaWFixedAnimationEdit>();
            var soundEdits = new List<WaWFixedSoundEdit>();
            var materialEdits = new List<WaWFixedMaterialEdit>();
            var imageEdits = new List<WaWFixedImageEdit>();
            var renderingEdits = new List<WaWFixedRenderingEdit>();
            var emitterEdits = new List<WaWFixedEmitterEdit>();
            var curveEdits = new List<WaWFixedCurveEdit>();
            var physicsEdits = new List<WaWFixedPhysicsEdit>();
            var destructibleEdits = new List<WaWFixedDestructibleEdit>();
            var lightEdits = _processResult.WaWAssetRanges.SelectMany(r => (r.PrimaryLights ?? [])
                .Where(l => _pendingLightEdits.ContainsKey(l.RecordOffset))
                .Select(l => new WaWFixedLightEdit(r.PoolOffset, l,
                    WaWPrimaryLightEditor.ReadPatch(_pendingLightEdits[l.RecordOffset], l)))).ToArray();
            if (lightEdits.Length != _pendingLightEdits.Count)
                throw new InvalidDataException("A pending primary light is missing from the loaded map.");
            var pathEdits = new List<WaWFixedNavigationEdit>();
            foreach (var (offset, pending) in _pendingNavigationEdits)
            {
                var game = _processResult.WaWAssetRanges.FirstOrDefault(r => r.Navigation?.HeaderOffset == offset);
                if (!CanEditNavigation(game))
                    throw new InvalidDataException($"The navigation graph at 0x{offset:X} is no longer editable.");
                pathEdits.Add(new(game.PoolOffset, pending.Graph, pending.Links));
            }
            var placementEdits = new List<WaWFixedPlacementEdit>();
            foreach (var (pool, moves) in _pendingPlacements)
            {
                if (moves.Count == 0) continue;
                var ranges = _processResult.WaWAssetRanges;
                var asset = ranges.FirstOrDefault(r => r.PoolOffset == pool);
                var world = asset.GraphicsWorld ?? throw new InvalidDataException("The edited map is missing.");
                var pairs = new WaWPropCollision(file.OpenedFastFileZone.Data, ranges, world);
                foreach (var (index, pose) in moves)
                    placementEdits.Add(new(file.OpenedFastFileZone.Data, asset, index, pose, pairs));
            }
            var clipEdits = _pendingClips.Values.Select(e => FixedClipEdit(e.Brush, e.State)).ToArray();
            var entityEdits = _pendingEntityMoves.Values.Select(e => FixedEntityEdit(e.Source, e.Positions)).ToArray();
            foreach (var (offset, value) in _pendingWaWValues)
            {
                if (!file.OpenedFastFileZone.Data.AsSpan(offset, value.Current.Length).SequenceEqual(value.Current))
                    throw new InvalidDataException($"The staged {value.Type} at 0x{offset:X} changed. Review the pending edits.");
                if (value.Assignment is { } assignment)
                {
                    assignmentEdits.Add(assignment);
                    continue;
                }
                if (value.Menu is { } menu)
                {
                    menuEdits.Add(menu);
                    continue;
                }
                if (value.Destructible is { } destructible)
                {
                    destructibleEdits.Add(destructible);
                    continue;
                }
                if (value.Physics is { } physics)
                {
                    physicsEdits.Add(physics);
                    continue;
                }
                if (value.Curves is { } curves)
                {
                    curveEdits.Add(curves);
                    continue;
                }
                if (value.Emitter is { } emitter)
                {
                    // The editor has already staged the emitter in the working zone.
                    emitterEdits.Add(emitter with { Before = emitter.After });
                    continue;
                }
                if (value.Rendering is { } rendering)
                {
                    renderingEdits.Add(rendering);
                    continue;
                }
                if (value.Image is { } image)
                {
                    imageEdits.Add(image);
                    continue;
                }
                if (value.Material is { } material)
                {
                    materialEdits.Add(material);
                    continue;
                }
                if (value.Animation is { } animation)
                {
                    animationEdits.Add(animation);
                    continue;
                }
                if (value.Sound is { } sound)
                {
                    soundEdits.Add(sound);
                    continue;
                }
                var (pool, field) = value.Weapon!.Value;
                if (value.WeaponBindingIndex is int index && value.OldLink != null && value.NewLink != null)
                {
                    weaponLinks.Add(new(pool, field, value.OldLink, value.NewLink, index));
                    continue;
                }
                if (value.Current.Length != 4)
                    throw new InvalidDataException($"Invalid weapon field at 0x{offset:X}.");
                int bits = (int)FastFileConstants.ReadUInt32(value.Current, 0, file.IsPC);
                if (value.Format == "Weapon number")
                    weaponTableEdits.Add(new(pool, field, offset, FastFileConstants.ReadUInt32(value.Original, 0, file.IsPC), (uint)bits));
                else if (value.OldLink != null && value.NewLink != null)
                    weaponLinks.Add(new(pool, field, value.OldLink.TrimStart(','), value.NewLink.TrimStart(',')));
                else weaponEdits.Add(new(pool, offset - field, field, bits));
            }
            var rawEdits = injected ?? _rawFileNodes.Where(n => n.HasUnsavedChanges)
                .ToDictionary(n => n.StartOfFileHeader, n => n.IsMedia
                    ? n.GetContentBytes() : Encoding.UTF8.GetBytes(n.RawFileContent.TrimEnd('\0')));
            var allocations = new Dictionary<int, int>();
            if (transfer == null && CanResizeWaWRawFiles)
            {
                foreach (var node in _rawFileNodes)
                {
                    int header = node.StartOfFileHeader;
                    if (!CanResizeWaWRawFile(node)) continue;
                    int size = _pendingWaWRawSizes.TryGetValue(node, out int requested) ? requested :
                        Math.Max(node.MaxSize, rawEdits.GetValueOrDefault(header)?.Length ?? 0);
                    if (size != node.MaxSize)
                    {
                        ValidateWaWRawSize(node, size);
                        allocations.Add(header, size);
                    }
                }
            }
            var textEdits = _pendingWaWLocalize.ToDictionary(e => e.StartOfFileHeader, e => e.LocalizedText);
            verified = WaWFixedLayoutSave.Save(file.OpenedFastFileZone.Data, WaWFeatures.Target!.Value,
                zonePath, target, rawEdits, textEdits, _pendingCells.Values, file.IsSigned,
                file.IsFromZoneFile ? null : file.FfFilePath, weaponEdits, soundEdits, animationEdits, materialEdits, entityEdits, clipEdits, placementEdits, lightEdits, pathEdits, imageEdits, renderingEdits, emitterEdits, curveEdits, physicsEdits, destructibleEdits, transfer ?? allocations, menuEdits, assignmentEdits, weaponTableEdits, weaponLinks,
                shrinkLocalizedText: true);
            int rawCount = rawEdits.Keys.Union((transfer ?? allocations).Keys).Count();
            verifiedEdits = [$"{rawCount + textEdits.Count + _pendingCells.Count + menuEdits.Count + assignmentEdits.Count + weaponEdits.Count + weaponTableEdits.Count + weaponLinks.Count + soundEdits.Count + animationEdits.Count + materialEdits.Count + renderingEdits.Count + emitterEdits.Count + curveEdits.Count + physicsEdits.Count + destructibleEdits.Count + imageEdits.Count + _pendingNavigationEdits.Values.Sum(p => p.Links.Count) + lightEdits.Length + placementEdits.Count + clipEdits.Length + entityEdits.Sum(e => e.Positions.Count):N0} verified edits"];
        }
        else
        {
            var prepared = PrepareWaWSave(file, _processResult, CaptureEdits(null));
            verifiedEdits = prepared.Edits;
            verified = WaWPs3VerifiedSave.Save(prepared.Data, zonePath, target, prepared.Plan);
        }

        if (changeFile)
            _openedFastFile = new FastFile(target!, zonePath);
        ClearPendingMapEdits();
        _pendingCells.Clear();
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
        _saveState.Text = $"Saved and verified · {verified:N0} asset ranges" +
            (verifiedEdits.Count == 0 ? "" : $" · {string.Join(", ", verifiedEdits)}");
        _saveState.Visible = true;
        StartBootCheck(target ?? zonePath, changeFile ? file.IsFromZoneFile ? file.ZoneFilePath : file.FfFilePath : null);
    }

    private static int BuildMember(ProjectMember member, string target)
    {
        var (data, plan, _) = PrepareWaWSave(member.File, member.Records, member.Current);
        string temp = Path.Combine(Path.GetTempPath(), $"ffbuild-{Guid.NewGuid():N}.zone");
        try { return WaWPs3VerifiedSave.Save(data, temp, target, plan); }
        finally { File.Delete(temp); }
    }

    private static Dictionary<int, byte[]> PrepareRawFiles(IEnumerable<RawFileNode> nodes,
        Dictionary<RawFileNode, int> sizes, IReadOnlyDictionary<int, int>? transfer = null)
    {
        var rawFiles = new Dictionary<int, byte[]>();
        foreach (var node in nodes)
        {
            byte[] content = node.GetContentBytes();
            int size = transfer != null && transfer.TryGetValue(node.StartOfFileHeader, out int allocation)
                ? allocation : WaWRawSaveSize(node, sizes);
            ValidateWaWRawSize(node, size);
            Array.Resize(ref content, size);
            rawFiles.Add(node.StartOfFileHeader, content);
        }
        return rawFiles;
    }

    private static (byte[] Data, WaWPs3SavePlan Plan, List<string> Edits) PrepareWaWSave(
        FastFile file, AssetRecordCollection records, EditState edits)
    {
        byte[] data = (byte[])file.OpenedFastFileZone.Data.Clone();
        var rawFiles = PrepareRawFiles(edits.Raw.Keys.Union(edits.Sizes.Keys), edits.Sizes);

        var plan = new WaWPs3SavePlan(file.ZoneFilePath, records.Catalog, rawFiles);
        foreach (var (offset, change) in edits.Values)
            plan.ExpectBytes(offset, change.Current);
        var weapons = edits.Values.Values.Where(v => v.Weapon.HasValue).Select(v => v.Weapon!.Value.Pool).ToHashSet();
        var effects = edits.Values.Values.Where(v => v.Emitter != null).Select(v => v.Emitter!.Pool).ToHashSet();
        foreach (var range in records.WaWAssetRanges)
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
        foreach (var ((pool, field), path) in edits.Providers)
            plan.ExpectWeaponProvider(pool, field, path);

        void ApplyPatch(int offset, byte[] bytes)
        {
            plan.ExpectBytes(offset, bytes);
            bytes.CopyTo(data, offset);
        }

        foreach (var entry in edits.Localized.Keys)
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
        foreach (var source in edits.Entities.Values.Select(e => e.Source).Concat(edits.DoorCosts.Values.Select(e => e.Source))
                     .DistinctBy(s => s.DataStartOffset))
        {
            int offset = source.DataStartOffset;
            var positions = edits.Entities.Where(e => e.Key.Offset == offset).ToDictionary(e => e.Key.Key, e => e.Value.Position);
            ApplyPatch(offset, PatchEntities(data, source, positions, edits.DoorCosts.Values));
        }
        foreach (var (offset, patch) in edits.Lights)
            ApplyPatch(offset, patch);
        foreach (var (brush, state) in edits.Clips.Values)
            foreach (var (offset, bytes) in brush.Patches(data, state))
                ApplyPatch(offset, bytes);
        int moved = 0, synchronized = 0;
        foreach (var placements in edits.Poses.GroupBy(e => e.Key.Pool))
        {
            int pool = placements.Key;
            var world = records.WaWAssetRanges.FirstOrDefault(asset => asset.PoolOffset == pool);
            foreach (var ((_, index), pose) in placements)
            {
                if (edits.Removed.Contains((pool, index))) continue;
                if (plan.ApplyPlacement(data, world, index, pose, records.WaWAssetRanges)) synchronized++;
                moved++;
            }
        }
        foreach (var group in edits.Links.GroupBy(e => e.Key.Offset))
            ApplyPatch(group.Key, WaWNavigationLinkEditor.CreatePatch(data, group.First().Value.Graph,
                group.ToDictionary(e => (e.Key.Node, e.Key.Link), e => e.Value.Removed)));

        int menus = edits.Menus.Count;
        if (menus != 0)
            ApplyMenuFileChangesToZone(file, records.MenuLists, data, plan);
        bool repairBlock4 = records.WaWStructure?.UsesWholeZoneBlock4 == true;
        if (rawFiles.Count != 0)
            data = WaWPs3RawFileEditor.Replace(data, rawFiles);
        else if (repairBlock4)
            plan.RepairWholeZoneBlock4(data);
        foreach (var group in edits.Removed.GroupBy(r => r.Pool))
            data = plan.RemovePlacements(data, group.Key, group.Select(r => r.Index).ToArray());
        if (edits.Cells.Count != 0)
            data = plan.EditStringTables(data, edits.Cells.Values);

        var verifiedEdits = new List<string>();
        if (repairBlock4)
            verifiedEdits.Add("Block 4 size corrected");
        Add(rawFiles.Count, "raw files");
        Add(edits.Localized.Count, "localized strings");
        Add(edits.Cells.Count, "string table cells");
        Add(edits.Entities.Count, "entity positions");
        Add(edits.DoorCosts.Count, "door and barrier prices");
        Add(edits.Lights.Count, "lights");
        Add(edits.Clips.Count, "player collision brushes");
        Add(synchronized, "XModel placements with static collision");
        Add(moved - synchronized, "visual-only XModel placements");
        Add(edits.Removed.Count, "removed XModels with static collision");
        Add(edits.Links.Count, "navigation links");
        Add(menus + edits.Values.Count, "asset value edits");

        return (data, plan, verifiedEdits);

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
        if (file.IsFromZoneFile || (!file.IsMW3File && Properties.Settings.Default.KeepZoneFile))
            return;
        try { File.Delete(file.ZoneFilePath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
