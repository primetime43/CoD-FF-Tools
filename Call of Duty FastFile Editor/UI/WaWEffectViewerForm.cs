using FastFileLib;
using Call_of_Duty_FastFile_Editor.Services;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWEffectViewerForm : Form
{
    private readonly Dictionary<string, WaWAssetRange> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WaWAssetRange> _sounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<(WaWAssetRange Asset, int Element)> _history = new();
    private readonly Label _summary = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly Label _referenceSummary = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly Button _back = new() { Text = "Back", AutoSize = true, Enabled = false };
    private readonly Button _open = new() { Text = "Open Effect", AutoSize = true, Enabled = false };
    private readonly DataGridView _emitters = CreateGrid("Emitters", ("#", 45), ("Group", 85), ("Type", 125),
        ("Delay (ms)", 100), ("Lifetime (ms)", 115), ("Interval (ms)", 90), ("Spawn count", 100),
        ("Visuals", 65), ("Flags", 90), ("Zone offset", 90));
    private readonly DataGridView _references = CreateGrid("Emitter references", ("Slot", 170), ("Asset type", 100),
        ("Name", 0), ("Pointer", 110), ("Zone offset", 90));
    private WaWAssetRange _current;
    private readonly WaWSoundPreviewSource _preview;
    private readonly WaWEffectPreview _particles = new();
    private readonly WaWEffectDetails _details;
    private readonly WaWEffectMaterials _materials = new();
    private readonly Label _sourceInfo = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox _solo = new() { Text = "Selected emitter only", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _edit = new() { Text = "Edit emitter…", AutoSize = true };
    private readonly Button _curves = new() { Text = "Edit curves…", AutoSize = true };
    private readonly Button _locate = new() { Text = "Find definition…", AutoSize = true };
    private readonly Func<WaWAssetRange, WaWEffectElement, WaWAssetRange>? _apply;
    private readonly Action<WaWMaterialDetails, IWin32Window>? _openMaterial;
    private bool _loading;

    public WaWEffectViewerForm(WaWAssetRange asset, IEnumerable<WaWAssetRange> assets, WaWSoundPreviewSource preview,
        Func<WaWAssetRange, WaWEffectElement, WaWAssetRange>? apply = null, Action<WaWValueEdit>? record = null,
        Action<WaWFixedCurveEdit>? applyFixed = null, Action<WaWMaterialDetails, IWin32Window>? openMaterial = null)
    {
        _preview = preview;
        _apply = apply;
        _openMaterial = openMaterial;
        var sounds = new List<WaWAssetRange>();
        foreach (var entry in assets)
        {
            if (entry.Effect != null && entry.Name is { Length: > 0 } effectName && effectName[0] != ',')
                _definitions.TryAdd(effectName, entry);
            else if (entry.Sound is { Aliases.Count: > 0 } && entry.Name?.StartsWith(',') != true)
            {
                sounds.Add(entry);
                if (!string.IsNullOrEmpty(entry.Name))
                    _sounds.TryAdd(entry.Name, entry);
            }
        }
        foreach (var entry in sounds)
            foreach (var alias in entry.Sound!.Aliases)
                if (!string.IsNullOrEmpty(alias.Name))
                    _sounds.TryAdd(alias.Name, entry);

        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1080, 790);
        MinimumSize = new Size(740, 540);
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = 700, SplitterDistance = 370,
            Panel1MinSize = 140, Panel2MinSize = 160
        };
        split.Panel1.Controls.Add(_particles);
        var details = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Height = 330, SplitterDistance = 160, Panel1MinSize = 60, Panel2MinSize = 80 };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange([_edit, _curves, _solo, _locate, _sourceInfo]);
        _curves.Visible = record != null || applyFixed != null;
        details.Panel1.Controls.Add(_emitters);
        details.Panel1.Controls.Add(bar);
        _details = new WaWEffectDetails(WithHeader(_referenceSummary, _open, _references));
        details.Panel2.Controls.Add(_details);
        split.Panel2.Controls.Add(details);
        Controls.Add(WithHeader(_summary, _back, split));
        Shown += (_, _) =>
        {
            split.SplitterDistance = split.Height * 55 / 100;
            details.SplitterDistance = details.Height / 2;
        };

        _emitters.CurrentCellChanged += (_, _) =>
        {
            if (_loading) return;
            DisplayReferences();
            if (_solo.Checked) ShowPreview();
        };
        _solo.CheckedChanged += (_, _) => ShowPreview();
        _locate.Click += async (_, _) => await LoadCompanion();
        _curves.Click += (_, _) =>
        {
            if (record == null && applyFixed == null || _emitters.CurrentRow?.Tag is not WaWEffectElement element) return;
            try
            {
                using var editor = new WaWEffectCurveForm(_preview.Zone, _current, element.Index, _materials, applyFixed);
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                if (editor.Result is not { } edit)
                {
                    DisplayEffect(_current, element.Index);
                    return;
                }
                record!(edit);
                var updated = edit.References.AssetRanges.Single(a => a.PoolOffset == _current.PoolOffset);
                _definitions[updated.Name!] = updated;
                DisplayEffect(updated, element.Index);
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Cannot edit curves", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _edit.Click += (_, _) =>
        {
            if (_apply == null || _emitters.CurrentRow?.Tag is not WaWEffectElement element) return;
            using var editor = new WaWEffectEditForm(_preview.Zone, _current, element, _materials, _apply);
            if (editor.ShowDialog(this) != DialogResult.OK) return;
            _definitions[editor.Result.Name!] = editor.Result;
            DisplayEffect(editor.Result, element.Index);
        };
        _references.CurrentCellChanged += (_, _) => UpdateOpenButton();
        _references.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                OpenTarget();
        };
        _open.Click += (_, _) => OpenTarget();
        _back.Click += (_, _) =>
        {
            if (_history.TryPop(out var previous))
                DisplayEffect(previous.Asset, previous.Element);
        };
        DisplayEffect(asset);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ThemeManager.ApplyTheme(this);
    }

    private void DisplayEffect(WaWAssetRange asset, int selectedElement = 0)
    {
        _back.Enabled = _history.Count > 0;
        string name = asset.Name ?? $"Effect at 0x{asset.StartOffset:X}";
        string referenceStatus = "";
        if (name.StartsWith(','))
        {
            name = name[1..];
            if (_definitions.TryGetValue(name, out var definition))
            {
                asset = definition;
                referenceStatus = "Named reference • showing local definition";
            }
            else
            {
                referenceStatus = "Named reference • no definition in this zone";
            }
        }
        else if (_definitions.TryGetValue(name, out var updated) && updated.PoolOffset == asset.PoolOffset)
            asset = updated;
        _current = asset;
        bool missing = asset.Name?.StartsWith(',') == true;
        _locate.Visible = missing || asset.Effect!.Elements.Any(e => e.References.Any(WaWEffectMaterials.NeedsImage));
        _locate.Text = missing ? "Find definition…" : "Load materials…";
        _sourceInfo.Text = "";
        _edit.Visible = _apply != null && WaWEffectEditor.CanEdit(asset);
        _solo.Visible = asset.Effect!.Elements.Count > 0;
        Text = $"Effect – {name}";
        var effect = asset.Effect!;
        string counts = $"{effect.LoopingCount:N0} looping • {effect.OneShotCount:N0} one-shot • {effect.EmissionCount:N0} emission";
        _summary.Text = referenceStatus.Length == 0 ? $"{counts} • Zone offset 0x{asset.StartOffset:X}" :
            $"{referenceStatus}\n{counts} • Zone offset 0x{asset.StartOffset:X}";

        _loading = true;
        _emitters.Rows.Clear();
        foreach (var element in effect.Elements)
        {
            int row = _emitters.Rows.Add(element.Index, element.Group == WaWEffectElementGroup.OneShot ? "One-shot" : element.Group.ToString(),
                VisualType(element.Type), FormatRange(element.Delay), FormatRange(element.Lifetime),
                element.LoopInterval?.ToString() ?? "—", element.Group == WaWEffectElementGroup.OneShot
                    ? FormatRange(new(element.SpawnCount, element.SpawnVariation)) : element.RepeatCount?.ToString() ?? "—",
                element.VisualCount, $"0x{element.Flags:X8}", $"0x{element.Offset:X}");
            _emitters.Rows[row].Tag = element;
        }
        if (selectedElement >= 0 && selectedElement < _emitters.Rows.Count)
            _emitters.CurrentCell = _emitters.Rows[selectedElement].Cells[0];
        _loading = false;
        DisplayReferences();
        ShowPreview();
    }

    private void ShowPreview()
    {
        if (_current.Effect == null) return;
        string? message = _current.Name?.StartsWith(',') == true
            ? "This file contains a name only. Use Find definition… to preview it from a companion FastFile." : null;
        _particles.ShowEmitters(_preview.Zone, _materials,
            _solo.Checked && _emitters.CurrentRow?.Tag is WaWEffectElement selected ? [selected] : _current.Effect.Elements,
            message);
    }

    private async Task LoadCompanion()
    {
        bool missing = _current.Name?.StartsWith(',') == true;
        var target = _current.Effect!.NativePlatform;
        string needed = missing ? "this effect" : "the missing materials";
        using var dialog = new OpenFileDialog { Title = $"Choose a WaW {target} file containing {needed}",
            Filter = target == Platform.PS3 ? "WaW PS3 FastFiles and zones|*.ff;*.zone" : $"WaW {target} FastFiles|*.ff" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName, name = _current.Name?.TrimStart(',') ?? "";
        Enabled = false;
        UseWaitCursor = true;
        try
        {
            var (zone, ranges) = await Task.Run(() => WaWEffectEditor.ReadCompanion(path, target));
            if (IsDisposed) return;
            if (!missing)
            {
                int count = _materials.Add(_current.Effect!, zone, ranges);
                _sourceInfo.Text = $"{count} matching materials in {Path.GetFileName(path)}";
                ShowPreview();
                return;
            }
            var match = ranges.FirstOrDefault(r => r.Effect != null &&
                string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match.Effect == null)
                throw new InvalidDataException($"{Path.GetFileName(path)} does not define '{name}'.");
            using var viewer = new WaWEffectViewerForm(match, ranges, new WaWSoundPreviewSource(zone, path, target));
            viewer.Text += $"  •  {Path.GetFileName(path)} (read-only)";
            viewer.ShowDialog(this);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed) MessageBox.Show(this, ex.Message, "Effect source", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { if (!IsDisposed) { Enabled = true; UseWaitCursor = false; } }
    }

    private void DisplayReferences()
    {
        _details.ShowElement(_preview.Zone, _current.Effect!, _emitters.CurrentRow?.Tag as WaWEffectElement);
        _references.Rows.Clear();
        _edit.Enabled = _emitters.CurrentRow?.Tag is WaWEffectElement;
        _curves.Enabled = WaWEffectEditor.CanEdit(_current) && _emitters.CurrentRow?.Tag is WaWEffectElement selected &&
            WaWEffectCurves.Available(selected);
        _open.Enabled = false;
        if (_emitters.CurrentRow?.Tag is not WaWEffectElement element)
        {
            _referenceSummary.Text = "No emitters";
            return;
        }

        _referenceSummary.Text = element.References.Count == 0
            ? $"Emitter {element.Index} has no asset references"
            : $"References for emitter {element.Index}";
        foreach (var reference in element.References)
        {
            string name = !string.IsNullOrEmpty(reference.Name) ? reference.Name.TrimStart(',') :
                reference.Pointer == 0 ? "Empty" : "Name unresolved";
            string kind = reference.Kind == WaWEffectReferenceKind.SoundAlias ? "Sound alias" : reference.Kind.ToString();
            int row = _references.Rows.Add(reference.Slot, kind, name, $"0x{reference.Pointer:X8}", $"0x{reference.Offset:X}");
            _references.Rows[row].Tag = reference;
            if (reference.Kind == WaWEffectReferenceKind.SoundAlias && reference.Name is { } alias && !_sounds.ContainsKey(alias))
                _references.Rows[row].Cells[2].ToolTipText = "No matching sound alias in this zone.";
        }
        UpdateOpenButton();
    }

    private void UpdateOpenButton()
    {
        var selected = _references.CurrentRow?.Tag as WaWEffectReference?;
        _open.Text = selected?.Kind switch
        {
            WaWEffectReferenceKind.Model => "Open XModel",
            WaWEffectReferenceKind.Material => "Open Material",
            WaWEffectReferenceKind.SoundAlias => "Open Sound",
            _ => "Open Effect"
        };
        _open.Enabled = SelectedTarget().HasValue || _openMaterial != null &&
            (selected?.Material?.Details != null || selected is { Model: not null, Name.Length: > 0 });
    }

    private WaWAssetRange? SelectedTarget()
    {
        if (_references.CurrentRow?.Tag is not WaWEffectReference { Name: { Length: > 0 } name } reference)
            return null;
        if (reference.Kind == WaWEffectReferenceKind.SoundAlias)
            return _sounds.TryGetValue(name, out var sound) ? sound : null;
        return reference.Kind == WaWEffectReferenceKind.Effect &&
            _definitions.TryGetValue(name.TrimStart(','), out var target) && target.PoolOffset != _current.PoolOffset ? target : null;
    }

    private void OpenTarget()
    {
        // Use only bindings from the active document. Donor texture offsets belong to another zone.
        if (_openMaterial != null && _references.CurrentRow?.Tag is WaWEffectReference binding)
        {
            if (binding.Material?.Details is { } material)
            {
                _openMaterial(material, this);
                return;
            }
            if (binding.Model is { } model && binding.Name is { Length: > 0 } name)
            {
                using var viewer = new WaWModelViewerForm(_current with { Name = name }, model, _preview.Zone, _openMaterial);
                viewer.ShowDialog(this);
                return;
            }
        }
        if (SelectedTarget() is not { } target)
            return;
        if (target.Sound != null && _references.CurrentRow?.Tag is WaWEffectReference sound)
        {
            using var viewer = new WaWSoundViewerForm(target, _preview, sound.Name);
            viewer.ShowDialog(this);
            return;
        }
        _history.Push((_current, _emitters.CurrentRow?.Index ?? 0));
        DisplayEffect(target);
    }

    private static string FormatRange(WaWEffectTimeRange range) => range.Amplitude == 0
        ? range.Base.ToString() : $"{range.Base}–{range.End}";

    private static string VisualType(byte type) => type switch
    {
        0 => "Billboard sprite",
        1 => "Oriented sprite",
        2 => "Tail",
        3 => "Line",
        4 => "Trail",
        5 => "Cloud",
        6 => "Model",
        7 => "Light",
        8 => "Spotlight",
        9 => "Sound",
        10 => "Decal",
        11 => "Runner",
        _ => $"Type {type}"
    };

    private static DataGridView CreateGrid(string name, params (string Header, int Width)[] columns)
    {
        var grid = new DataGridView
        {
            AccessibleName = name, Dock = DockStyle.Fill, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        foreach (var (header, width) in columns)
        {
            int index = grid.Columns.Add(header, header);
            var column = grid.Columns[index];
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (width == 0)
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            else
                column.Width = width;
        }
        return grid;
    }

    private static TableLayoutPanel WithHeader(Label label, Button button, Control content)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(8, 4, 4, 4);
        layout.Controls.Add(label, 0, 0);
        layout.Controls.Add(button, 1, 0);
        layout.Controls.Add(content, 0, 1);
        layout.SetColumnSpan(content, 2);
        return layout;
    }
}
