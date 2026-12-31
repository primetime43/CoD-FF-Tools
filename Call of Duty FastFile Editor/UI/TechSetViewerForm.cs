using Call_of_Duty_FastFile_Editor.Models;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class TechSetViewerForm : Form
{
    public TechSetViewerForm(TechSetAsset asset, TechSetAsset? localDefinition, byte[] zone,
        FastFileLib.WaWMaterialDetails? material = null, Action<FastFileLib.WaWValueEdit>? applied = null, string? source = null)
    {
        Text = $"TechSet – {asset.Name}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(960, 680);
        MinimumSize = new Size(660, 450);

        var definition = localDefinition ?? asset;
        var summary = new Label
        {
            AutoSize = true,
            Padding = new Padding(6),
            Text = source ?? (asset.ReferencedName is { } target
                ? localDefinition == null
                    ? $"Reference to {target}. This zone has no parsed definition for that name."
                    : $"Reference to {target}. Showing the definition in this zone."
                : $"{definition.ActiveTechniqueCount} of {definition.Techniques.Length} slots populated")
        };

        if (material != null)
            summary.Text += $"  ·  Material {material.Name}";
        var slots = CreateGrid("Slot", "Technique", "Storage", "Packed pointer", "Passes", "Flags", "File offset", "State");
        slots.Columns[0].Width = 55;
        slots.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        slots.Columns[2].Width = 170;
        slots.Columns[3].Width = 125;
        slots.Columns[4].Width = 65;
        slots.Columns[5].Width = 75;
        slots.Columns[6].Width = 100;
        slots.Columns[7].Width = 60;
        slots.Columns[7].Visible = material != null;
        slots.AccessibleName = "Technique slots";

        for (int slot = 0; slot < definition.Techniques.Length; slot++)
        {
            var technique = definition.Techniques[slot];
            bool hasBody = technique.StartOffset >= 0 && technique.IsPresent;
            string storage = technique.IsPresent
                ? technique.PackedPointer == null
                    ? "Inline"
                    : hasBody
                        ? "Shared"
                        : "Shared (unresolved)"
                : "Empty";
            int row = slots.Rows.Add(slot, hasBody ? technique.Name : "", storage,
                technique.PackedPointer is uint pointer ? $"0x{pointer:X8}" : "",
                hasBody ? technique.PassCount.ToString() : "",
                hasBody ? $"0x{technique.Flags:X4}" : "",
                hasBody ? $"0x{technique.StartOffset:X}" : "",
                material?.Settings.StateIndex(slot)?.ToString() ?? "—");
            slots.Rows[row].Tag = technique;
        }

        var passTitle = new Label { AutoSize = true, Padding = new Padding(6) };
        bool wii = definition.NativePlatform == FastFileLib.Platform.Wii;
        bool pc = definition.NativePlatform == FastFileLib.Platform.PC;
        var passes = wii
            ? CreateGrid("Pass", "Resource at +0x08", "File offset")
            : CreateGrid("Pass", "Vertex declaration", "Vertex shader", "Pixel shader", "Arguments", "File offset");
        passes.AccessibleName = "Rendering passes";
        passes.Columns[0].Width = 55;
        if (wii)
        {
            passes.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            passes.Columns[2].Width = 110;
        }
        else
        {
            passes.Columns[1].Width = 135;
            passes.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            passes.Columns[3].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            passes.Columns[4].Width = 80;
            passes.Columns[5].Width = 100;
            if (pc)
            {
                var counts = new DataGridViewTextBoxColumn { HeaderText = "Primitive / Object / Stable", Width = 165 };
                passes.Columns.Add(counts);
            }
        }
        var passTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var inspect = new Button { Text = "Inspect Pass…", AutoSize = true, Enabled = false };
        inspect.Visible = !wii && !pc;
        passTools.Controls.AddRange([inspect, passTitle]);
        void UpdateInspectButton() => inspect.Enabled =
            passes.CurrentRow?.Tag is TechniquePassInfo { WaWPass: not null } or TechniquePassInfo { Iw4Pass: not null };
        passes.CurrentCellChanged += (_, _) => UpdateInspectButton();
        inspect.Click += (_, _) => InspectPass(passes.CurrentCell?.ColumnIndex ?? 0);
        passes.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                InspectPass(e.ColumnIndex);
        };

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            Size = new Size(920, 580),
            SplitterDistance = 365
        };
        split.Panel1.Controls.Add(slots);
        split.Panel2.Controls.Add(BuildLayout(passTools, passes));
        Controls.Add(BuildLayout(summary, split));
        slots.CurrentCellChanged += (_, _) => DisplayPasses();
        var firstPopulated = slots.Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => row.Tag is TechniqueInfo { PassCount: > 0 }) ??
            slots.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => row.Tag is TechniqueInfo { IsPresent: true });
        if (firstPopulated != null)
            slots.CurrentCell = firstPopulated.Cells[0];
        DisplayPasses();

        void DisplayPasses()
        {
            passes.Rows.Clear();
            if (slots.CurrentRow is not { Tag: TechniqueInfo technique } row)
                return;
            passTitle.Text = technique switch
            {
                { IsPresent: false } => $"Slot {row.Index} is empty",
                { StartOffset: < 0 } => $"Slot {row.Index} has an unresolved shared technique",
                _ => $"Rendering passes for {technique.Name}"
            };
            int number = 0;
            foreach (var pass in technique.Passes)
            {
                int passRow = wii ? passes.Rows.Add(number++, pass.WiiResource ?? "—", $"0x{pass.Offset:X}") :
                    passes.Rows.Add(number++, pass.VertexDeclaration, pass.VertexShader, pass.PixelShader,
                        pass.ArgumentCount, $"0x{pass.Offset:X}");
                if (pc) passes.Rows[passRow].Cells[6].Value = pass.ArgumentLayout;
                passes.Rows[passRow].Tag = pass;
            }
            UpdateInspectButton();
        }

        void InspectPass(int column)
        {
            if (passes.CurrentRow?.Tag is TechniquePassInfo { Iw4Pass: { } iw4 })
            {
                using var inspector = new Iw4AssetInspector(iw4);
                inspector.ShowDialog(this);
                return;
            }
            if (passes.CurrentRow is not { Tag: TechniquePassInfo { WaWPass: { } pass } info } row ||
                slots.CurrentRow?.Tag is not TechniqueInfo technique)
                return;

            int initialTab = column switch { 1 => 3, 3 => 1, 4 => 2, _ => 0 };
            using var viewer = new WaWShaderPassViewerForm(technique.Name, row.Index, info, pass, initialTab, material, zone,
                asset.ReferencedName == null ? applied : null);
            viewer.ShowDialog(this);
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ThemeManager.ApplyTheme(this);
    }

    private static DataGridView CreateGrid(params string[] headers)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            MultiSelect = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        foreach (string header in headers)
        {
            int index = grid.Columns.Add(header, header);
            grid.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
        }
        return grid;
    }

    private static TableLayoutPanel BuildLayout(Control header, Control body)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(body, 0, 1);
        return layout;
    }
}
