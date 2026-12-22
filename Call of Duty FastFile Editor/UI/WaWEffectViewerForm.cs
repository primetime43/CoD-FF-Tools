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
        ("Delay (ms)", 100), ("Lifetime (ms)", 115), ("Interval (ms)", 90), ("Repeat count", 100),
        ("Visuals", 65), ("Flags", 90), ("Zone offset", 90));
    private readonly DataGridView _references = CreateGrid("Emitter references", ("Slot", 170), ("Asset type", 100),
        ("Name", 0), ("Pointer", 110), ("Zone offset", 90));
    private WaWAssetRange _current;
    private readonly WaWSoundPreviewSource _preview;

    public WaWEffectViewerForm(WaWAssetRange asset, IEnumerable<WaWAssetRange> assets, WaWSoundPreviewSource preview)
    {
        _preview = preview;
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
        Size = new Size(1050, 680);
        MinimumSize = new Size(700, 450);
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = 580, SplitterDistance = 340
        };
        split.Panel1.Controls.Add(_emitters);
        split.Panel2.Controls.Add(WithHeader(_referenceSummary, _open, _references));
        Controls.Add(WithHeader(_summary, _back, split));

        _emitters.CurrentCellChanged += (_, _) => DisplayReferences();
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
        _current = asset;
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
        Text = $"Effect – {name}";
        var effect = asset.Effect!;
        string counts = $"{effect.LoopingCount:N0} looping • {effect.OneShotCount:N0} one-shot • {effect.EmissionCount:N0} emission";
        _summary.Text = referenceStatus.Length == 0 ? $"{counts} • Zone offset 0x{asset.StartOffset:X}" :
            $"{referenceStatus}\n{counts} • Zone offset 0x{asset.StartOffset:X}";

        _emitters.Rows.Clear();
        foreach (var element in effect.Elements)
        {
            int row = _emitters.Rows.Add(element.Index, element.Group == WaWEffectElementGroup.OneShot ? "One-shot" : element.Group.ToString(),
                VisualType(element.Type), FormatRange(element.Delay), FormatRange(element.Lifetime),
                element.LoopInterval, element.RepeatCount, element.VisualCount, $"0x{element.Flags:X8}", $"0x{element.Offset:X}");
            _emitters.Rows[row].Tag = element;
        }
        if (selectedElement >= 0 && selectedElement < _emitters.Rows.Count)
            _emitters.CurrentCell = _emitters.Rows[selectedElement].Cells[0];
        DisplayReferences();
    }

    private void DisplayReferences()
    {
        _references.Rows.Clear();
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
            string name = reference.Name?.TrimStart(',') ?? (reference.Pointer == 0 ? "Empty" : "Name unresolved");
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
        var target = SelectedTarget();
        bool sound = _references.CurrentRow?.Tag is WaWEffectReference { Kind: WaWEffectReferenceKind.SoundAlias };
        _open.Text = sound ? "Open Sound" : "Open Effect";
        _open.Enabled = target.HasValue;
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
        3 => "Trail",
        4 => "Cloud",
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
