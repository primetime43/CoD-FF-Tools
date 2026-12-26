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

    private readonly Dictionary<int, byte[]> _pendingWaWValues = [];
    private readonly Dictionary<(int Pool, int Field), string> _pendingWaWProviders = [];

    private WaWAssetRange ApplyWaWEffectEdit(WaWAssetRange asset, WaWEffectElement edit)
    {
        var zone = _openedFastFile.OpenedFastFileZone.Data;
        var references = WaWEffectEditor.Apply(zone, asset, edit);
        _processResult!.WaWAssetRanges = references.AssetRanges;
        var updated = references.AssetRanges.First(r => r.PoolOffset == asset.PoolOffset);
        _pendingWaWValues[updated.StartOffset] = zone[updated.StartOffset..updated.EndOffset];
        _hasUnsavedChanges = true;
        UpdateWaWSaveState();
        return updated;
    }

    private void TrackWaWWeaponEdit(WeaponAsset weapon)
    {
        if (!IsWaWPs3Open) return;
        _pendingWaWValues[weapon.StartOffset] =
            _openedFastFile.OpenedFastFileZone.Data[weapon.StartOffset..weapon.EndOffset];
        UpdateWaWSaveState();
    }

    private bool HasPendingWaWSave => _pendingWaWValues.Count != 0 || HasPendingMapEdits || _pendingWaWLocalize.Count != 0 || _pendingWaWRawSizes.Count != 0 ||
        _directZoneValueEdits != 0 || _rawFileNodes?.Any(file => file.HasUnsavedChanges) == true ||
        _menuLists?.Any(list => list.Menus.Any(menu => menu.HasUnsavedChanges)) == true;

    private void UpdateWaWSaveState()
    {
        if (!IsWaWPs3Open)
            return;
        bool pending = HasPendingWaWSave;
        if (pending && !Text.EndsWith('*'))
            Text += "*";
        else if (!pending && Text.EndsWith('*'))
            Text = Text[..^1];
        _saveState.Text = "Unsaved changes";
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

    private static byte[] WaWRawContent(RawFileNode node) => node.HasUnsavedChanges
        ? Encoding.UTF8.GetBytes(node.RawFileContent ?? string.Empty)
        : node.RawFileBytes;

    private void StageWaWRawSize(RawFileNode node, int size)
    {
        ValidateWaWRawSize(node, size, WaWRawContent(node));
        if (size == node.MaxSize)
            _pendingWaWRawSizes.Remove(node);
        else
            _pendingWaWRawSizes[node] = size;
        if (ReferenceEquals(filesTreeView.SelectedNode?.Tag, node))
            UIManager.UpdateStatusStrip(selectedFileMaxSizeStatusLabel, selectedFileCurrentSizeStatusLabel,
                size, Encoding.UTF8.GetByteCount(textEditorControlEx1.Text));
        UpdateWaWSaveState();
    }

    private static void ValidateWaWRawSize(RawFileNode node, int size, byte[] content)
    {
        if (size < 0 || (size < content.Length && content.AsSpan(size).IndexOfAnyExcept((byte)0) >= 0))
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
        byte[] data = (byte[])file.OpenedFastFileZone.Data.Clone();
        var rawFiles = new Dictionary<int, byte[]>();
        foreach (var node in (_rawFileNodes ?? []).Where(node => node.HasUnsavedChanges || _pendingWaWRawSizes.ContainsKey(node)))
        {
            byte[] content = WaWRawContent(node);
            int size = _pendingWaWRawSizes.GetValueOrDefault(node, Math.Max(content.Length, node.MaxSize));
            ValidateWaWRawSize(node, size, content);
            Array.Resize(ref content, size);
            rawFiles.Add(node.StartOfFileHeader, content);
        }

        var plan = new WaWPs3SavePlan(file.ZoneFilePath, _assetCatalog, rawFiles);
        foreach (var (offset, bytes) in _pendingWaWValues)
            plan.ExpectBytes(offset, bytes);
        foreach (var range in _processResult!.WaWAssetRanges)
            if (_pendingWaWValues.ContainsKey(range.StartOffset) && WaWWeaponDefinition.CanEdit(range))
                plan.ExpectWeaponLinks(range);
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

        var verifiedEdits = new List<string>();
        if (repairBlock4)
            verifiedEdits.Add("Block 4 size corrected");
        Add(rawFiles.Count, "raw files");
        Add(_pendingWaWLocalize.Count, "localized strings");
        Add(_pendingEntityMoves.Values.Sum(move => move.Positions.Count), "entity positions");
        Add(_pendingLightEdits.Count, "lights");
        Add(_pendingNavigationEdits.Values.Sum(edit => edit.Links.Count), "navigation links");
        Add(menus + _pendingWaWValues.Count, "menu, weapon, effect or material edits");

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
        RefreshZoneData();
        EnableUI_Elements();
        this.SetProgramTitle(target ?? $"{zonePath} (Zone File)");
        UIManager.UpdateLoadedFileNameStatusStrip(loadedFileNameStatusLabel, _openedFastFile);
        if (selectedTab != null && mainTabControl.TabPages.Contains(selectedTab))
            mainTabControl.SelectedTab = selectedTab;
        if (selectedRawFile != null && _rawFileNodes?.FirstOrDefault(node => node.FileName == selectedRawFile) is { } raw)
            filesTreeView.SelectedNode = FindTreeNodeByTag(filesTreeView.Nodes, raw);
        if (changeFile)
        {
            RememberOpenedFile(target!);
            DeleteWorkingZone(file);
        }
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
