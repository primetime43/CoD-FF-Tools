using System.Text;
using Call_of_Duty_FastFile_Editor.Models;
using Call_of_Duty_FastFile_Editor.UI;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor;

public partial class MainWindowForm
{
    private void InitializeChangesInspector()
    {
        var review = new ToolStripMenuItem("Review changes…") { Enabled = false };
        fileToolStripMenuItem.DropDownItems.Insert(fileToolStripMenuItem.DropDownItems.IndexOf(saveFastFileToolStripMenuItem), review);
        fileToolStripMenuItem.DropDownOpening += (_, _) =>
            review.Enabled = mainTabControl.Visible && (HasPendingRawEdits || HasIw4MapChanges || UsesWaWPendingEdits && (HasPendingWaWSave || _menuPropsGrid?.IsCurrentCellDirty == true));
        review.Click += (_, _) => ReviewChanges();
        InitializeEditHistory();
    }

    private void ReviewChanges()
    {
        if (!HasPendingRawEdits && !HasIw4MapChanges && (!UsesWaWPendingEdits || _menuPropsGrid?.EndEdit() == false || !HasPendingWaWSave)) return;
        try
        {
            var changes = PendingChanges().OrderBy(c => c.Type).ThenBy(c => c.Name).ThenBy(c => c.Offset).ToArray();
            using var dialog = new ChangesInspectorForm(changes);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            UseWaitCursor = true;
            RevertChanges(dialog.SelectedChanges);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Review changes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { UseWaitCursor = false; }
    }

    private IEnumerable<PendingChange> PendingChanges()
    {
        if (IsMw2Ps3Open)
        {
            foreach (var change in PendingMapChanges()) yield return change;
            yield break;
        }
        foreach (var file in _rawFileNodes)
        {
            string Original() => file.TextEncoding.GetString(file.RawFileBytes);
            if (file.HasUnsavedChanges)
                yield return new(ChangeArea.RawFile, "Raw file", file.FileName, file.StartOfFileHeader,
                    () => ChangeComparison.RawFile(Original(), file, WaWRawSaveSize(file)), () =>
                    {
                        file.RawFileContent = Original();
                        file.HasUnsavedChanges = false;
                    }) { ReplaceText = text => RestoreRawLines(file, text) };
            if (_pendingWaWRawSizes.TryGetValue(file, out var size))
                yield return new(ChangeArea.Allocation, "Allocation", file.FileName, file.StartOfFileHeader,
                    () => [new("Reserved bytes", $"{file.MaxSize:N0}", $"{size:N0}")],
                    () => _pendingWaWRawSizes.Remove(file));
        }
        if (UsesRawFileOnlyEdits) yield break;
        foreach (var (key, edit) in _pendingCells)
        {
            var table = _stringTables.Single(t => t.WaWPool == edit.Pool).WaWTable!;
            string label = $"{table.Name} · Row {edit.Index / table.ColumnCount}, Col {edit.Index % table.ColumnCount}";
            yield return new(ChangeArea.StringTable, "String table", label, table.CellArrayOffset + edit.Index * 4,
                () => [new("Text", edit.Original ?? "(null)", edit.Text)], () => _pendingCells.Remove(key));
        }
        foreach (var entry in _pendingWaWLocalize)
        {
            string original = OriginalLocalizedText(entry);
            yield return new(ChangeArea.Localize, "Localized text", entry.Key, entry.StartOfFileHeader,
                () => ChangeComparison.Text(original, entry.LocalizedText), () =>
                {
                    entry.LocalizedText = original;
                    _pendingWaWLocalize.Remove(entry);
                });
        }
        foreach (var menu in _menuLists.SelectMany(m => m.Menus).Where(m => m.HasUnsavedChanges))
        {
            string original = _originalMenuText[menu];
            yield return new(ChangeArea.Menu, "Menu text", menu.Name, menu.StartOffset,
                () => new FileComparison(original, menu.StringContent), () =>
                {
                    menu.StringContent = original;
                    menu.HasUnsavedChanges = false;
                    _originalMenuText.Remove(menu);
                });
        }
        foreach (var (offset, value) in _pendingWaWValues)
            yield return new(ChangeArea.Value, value.Type, value.Name, offset,
                () => value.Sound is { } sound ? ChangeComparison.Sound(WaWSoundMix.Read(value.Original, WaWFeatures.Target!.Value), sound.Mix) :
                    value.Emitter is { } e ? ChangeComparison.Emitter(e.Before, e.After) :
                    ChangeComparison.Values(offset, value.Original, value.Current, value.Format,
                    value.Weapon?.Field, value.OldLink, value.NewLink, WaWFeatures.Target ?? Platform.PS3), () =>
                {
                    _pendingWaWValues.Remove(offset);
                    if (value.Weapon.HasValue) _pendingWaWProviders.Remove(value.Weapon.Value);
                });
        foreach (var change in PendingMapChanges()) yield return change;
    }

    private void RestoreRawLines(RawFileNode file, string text)
    {
        if (_pendingWaWRawSizes.TryGetValue(file, out int allocation) &&
            Encoding.UTF8.GetByteCount(text.AsSpan().TrimEnd('\0')) > allocation)
            throw new InvalidDataException($"Restored text would exceed the {allocation:N0}-byte allocation for {file.FileName}. Increase or revert its allocation first.");
        file.RawFileContent = text;
        file.HasUnsavedChanges = text != file.TextEncoding.GetString(file.RawFileBytes);
        if (ReferenceEquals(filesTreeView.SelectedNode?.Tag, file)) ShowRawFile(file);
        ScriptSourcesChanged();
        if (UsesRawFileOnlyEdits) { _hasUnsavedChanges = HasPendingRawEdits; QueueWorkspace(); }
        else UpdateWaWSaveState();
        RefreshSelectionStatus();
    }

    private string OriginalLocalizedText(LocalizedEntry entry) => Encoding.Latin1.GetString(
        _openedFastFile.OpenedFastFileZone.Data, entry.StartOfFileHeader + 8, entry.KeyStartOffset - entry.StartOfFileHeader - 9);

    private void TrackLocalizedText(LocalizedEntry entry, string text)
    {
        if (text == OriginalLocalizedText(entry)) _pendingWaWLocalize.Remove(entry);
        else _pendingWaWLocalize.Add(entry);
    }

    private void RevertChanges(IReadOnlyCollection<PendingChange> changes)
    {
        var values = changes.Where(c => c.Area == ChangeArea.Value).ToArray();
        // A smaller explicit allocation may depend on a shorter, edited script.
        foreach (var (file, size) in _pendingWaWRawSizes)
            if (changes.Any(c => c.Area == ChangeArea.RawFile && c.Offset == file.StartOfFileHeader) &&
                !changes.Any(c => c.Area == ChangeArea.Allocation && c.Offset == file.StartOfFileHeader) &&
                file.RawFileBytes.AsSpan(Math.Min(size, file.RawFileBytes.Length)).IndexOfAnyExcept((byte)0) >= 0)
                throw new InvalidDataException($"Also check the allocation for {file.FileName}. The original text would no longer fit.");

        var parsed = values.Length == 0 ? null : RestoreValues(values.ToDictionary(c => c.Offset, _ => (ValueChange?)null));
        foreach (var change in changes) change.Revert();
        if (UsesRawFileOnlyEdits)
        {
            ShowRawFile(filesTreeView.SelectedNode?.Tag as RawFileNode);
            _hasUnsavedChanges = HasPendingRawEdits;
            QueueWorkspace();
            return;
        }
        if (IsMw2Ps3Open)
        {
            RefreshMapEdits();
            _renderedMapPage.Controls.OfType<Iw4WorldViewer>().FirstOrDefault()?.ReloadEdits();
            MapEditChanged();
            return;
        }
        RefreshEditedAssets(parsed, changes.Select(c => c.Area).ToHashSet());
    }

    private void RefreshEditedAssets(AssetRecordCollection? parsed, HashSet<ChangeArea> areas)
    {
        var tab = mainTabControl.SelectedTab;
        var section = _mapSections.SelectedTab;
        var raw = filesTreeView.SelectedNode?.Tag as RawFileNode;
        if (parsed != null)
        {
            // Rebind the edited zone without losing other staged edits or companion scripts.
            parsed.RawFileNodes = _rawFileNodes;
            parsed.LocalizedEntries = _localizedEntries;
            var menus = parsed.MenuLists.SelectMany(m => m.Menus).ToLookup(m => m.StartOffset);
            foreach (var (old, original) in _originalMenuText.ToArray())
            {
                _originalMenuText.Remove(old);
                if (!old.HasUnsavedChanges || menus[old.StartOffset].FirstOrDefault() is not { } menu) continue;
                menu.StringContent = old.StringContent;
                menu.HasUnsavedChanges = true;
                _originalMenuText[menu] = original;
            }
            var scripts = _scriptProviders.ToArray();
            parsed.PcTextures = _processResult?.PcTextures;
            BindAssetRecords(parsed);
            _textureRevision++;
            _previousSelectedNode = null;
            LoadZoneDataToUI();
            foreach (var (path, source) in scripts) _scriptProviders[path] = source;
            if (scripts.Length != 0) ScriptSourcesChanged();
            if (raw != null) filesTreeView.SelectedNode = FindTreeNodeByTag(filesTreeView.Nodes, raw);
        }
        else
        {
            if (areas.Contains(ChangeArea.Map)) RefreshMapEdits();
            if (areas.Contains(ChangeArea.Localize)) PopulateLocalizeAssets();
            if (areas.Contains(ChangeArea.StringTable)) RefreshTableEdits();
            if (areas.Contains(ChangeArea.Menu)) PopulateMenuFiles();
            if (areas.Contains(ChangeArea.RawFile))
            {
                ShowRawFile(raw);
                ScriptSourcesChanged();
            }
        }
        if (tab != null && mainTabControl.TabPages.Contains(tab)) mainTabControl.SelectedTab = tab;
        if (section != null && _mapSections.TabPages.Contains(section)) _mapSections.SelectedTab = section;
        UpdateWaWSaveState();
        RefreshSelectionStatus();
    }

    private AssetRecordCollection RestoreValues(Dictionary<int, ValueChange?> targets)
    {
        var file = _openedFastFile;
        var zone = file.OpenedFastFileZone.Data;
        var rollback = new Dictionary<int, byte[]>();
        var changedEffects = new Dictionary<int, WaWAssetRange>();
        foreach (var (offset, target) in targets)
        {
            var current = _pendingWaWValues.GetValueOrDefault(offset);
            var expected = current?.Current ?? target!.Original;
            if (!zone.AsSpan(offset, expected.Length).SequenceEqual(expected))
                throw new InvalidDataException($"The bytes at 0x{offset:X} changed since the edit. No changes were applied.");
            rollback.Add(offset, expected);
        }
        try
        {
            foreach (var (offset, target) in targets)
            {
                var value = target ?? _pendingWaWValues[offset];
                if (value.Emitter is not { } emitter)
                {
                    (target?.Current ?? value.Original).CopyTo(zone, offset);
                    continue;
                }
                // Recompute the shared lifetime from the emitters that will remain.
                var asset = _processResult.WaWAssetRanges.First(r => r.PoolOffset == emitter.Pool);
                int header = asset.StartOffset + WaWEffectEditor.LoopingLifeOffset;
                rollback.TryAdd(header, zone.AsSpan(header, 4).ToArray());
                var requested = target == null ? emitter.Before : emitter.After;
                if (IsWaWPs3Open)
                    WaWEffectEditor.Apply(zone, asset, requested);
                else
                {
                    asset = changedEffects.GetValueOrDefault(emitter.Pool, asset);
                    var current = asset.Effect!.Elements[requested.Index];
                    changedEffects[emitter.Pool] = new WaWFixedEmitterEdit(emitter.Pool, current, requested).Apply(zone, asset);
                }
            }
            var parsed = ParseAssetRecords(file);
            if (!parsed.WaWAssetRanges.Select(ZoneRangeBounds).SequenceEqual(_processResult.WaWAssetRanges.Select(ZoneRangeBounds)) ||
                parsed.WaWStructure?.Issues.Any(i => i.Severity == WaWValidationSeverity.Error) == true)
                throw new InvalidDataException("Restoring these values would invalidate the zone. No changes were reverted.");
            foreach (var (offset, target) in targets)
                if ((target ?? _pendingWaWValues[offset]).Destructible is { Stage: not null } edit)
                    WaWDestructibleEditor.ValidateThresholds(
                        parsed.WaWAssetRanges.FirstOrDefault(a => a.PoolOffset == edit.Pool), edit.Piece);
            return parsed;
        }
        catch
        {
            foreach (var (offset, bytes) in rollback) bytes.CopyTo(zone, offset);
            throw;
        }
    }
}
