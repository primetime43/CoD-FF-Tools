using System.Text;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDestructibleViewerForm : Form
{
    public WaWDestructibleViewerForm(WaWAssetRange asset, byte[] zone, IReadOnlyList<WaWAssetRange> assets,
        Action<WaWMaterialDetails, IWin32Window> openMaterial, Action<WaWValueEdit>? record,
        Func<WaWFixedDestructibleEdit, WaWAssetRange>? applyFixed)
    {
        var definition = asset.Destructible!;
        Text = $"Destructible – {asset.Name?.TrimStart(',') ?? "Unnamed"}";
        Size = new Size(1250, 740);
        MinimumSize = new Size(880, 540);
        StartPosition = FormStartPosition.CenterParent;

        ZoneAssetPool.TryReadScriptStrings(zone, GameVersion.WaW, false, false, definition.NativePlatform == Platform.Wii,
            out _, out _, out var scriptStrings);
        var pieces = CreateList("Pieces", ("Piece", 60), ("Name", 140), ("Health", 70), ("Tag +0xCC", 155),
            ("Tag +0xF4", 155), ("Constraints", 95), ("Sound", 90), ("Effect", 90), ("Secondary sound", 110));
        var stages = CreateList("Stages", ("Stage", 54), ("Break at", 80), ("Model", 220), ("Effect", 100), ("Sound", 100),
            ("Break notify", 120), ("Loop sound", 120), ("Extra model 1", 100), ("Extra model 2", 100),
            ("Extra model 3", 100), ("Zone offset", 105));
        string pieceCount = definition.Pieces.Count == definition.DeclaredPieceCount
            ? definition.Pieces.Count == 1 ? "1 piece" : $"{definition.Pieces.Count:N0} pieces"
            : $"{definition.Pieces.Count:N0} inline pieces / {definition.DeclaredPieceCount:N0} declared";
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{pieceCount}  •  Pristine model {definition.PristineModel?.AssetName ?? Pointer(definition.PristineModelPointer)}" +
                $"  •  Header +0x10 0x{definition.HeaderWord:X8}  •  Zone offset 0x{asset.StartOffset:X}"
        };
        var stageLabel = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 5, 8, 5) };
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(450, 610), SplitterDistance = 260
        };
        var layout = new SplitContainer { Dock = DockStyle.Fill, Width = 1230, SplitterDistance = 440,
            Panel1MinSize = 315, Panel2MinSize = 350 };
        var host = new Panel { Dock = DockStyle.Fill };
        var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top,
            AccessibleName = "Preview model", DropDownWidth = 530 };
        var models = new List<(WaWModel? Model, uint Pointer)>();
        bool editable = (record != null || applyFixed != null) && WaWDestructibleEditor.CanEdit(asset);
        var health = new NumericUpDown { Minimum = int.MinValue, Maximum = int.MaxValue, Width = 100,
            AccessibleName = "Base health" };
        var apply = new Button { Text = "Apply health", AutoSize = true };
        var threshold = new Button { Text = "Edit threshold…", AutoSize = true, Visible = editable, Enabled = false };
        var healthBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Visible = editable };
        healthBar.Controls.AddRange([new Label { Text = "Base health", Anchor = AnchorStyles.Left, AutoSize = true },
            health, apply]);
        var stageBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        stageBar.Controls.AddRange([stageLabel, threshold]);
        split.Panel1.Controls.Add(pieces);
        split.Panel1.Controls.Add(healthBar);
        split.Panel2.Controls.Add(stages);
        split.Panel2.Controls.Add(stageBar);
        split.Panel2.Controls.Add(new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4),
            Text = editable ? "Break at = remaining health fraction. Negative and empty slots are locked.\nUse File > Save to write applied changes." :
                "Read-only definition" });
        layout.Panel1.Controls.Add(split);
        layout.Panel2.Controls.Add(host);
        layout.Panel2.Controls.Add(picker);
        Controls.Add(layout);
        Controls.Add(summary);

        for (int i = 0; i < definition.Pieces.Count; i++)
        {
            var piece = definition.Pieces[i];
            string name = piece.Name.InlineOffset >= 0
                ? Encoding.Latin1.GetString(zone, piece.Name.InlineOffset, piece.Name.InlineLength)
                : Pointer(piece.Name.Pointer);
            pieces.Items.Add(new ListViewItem([(i + 1).ToString(), name, piece.BaseHealth.ToString(),
                TagName(piece.TagId), TagName(piece.SecondaryTagId), Pointer(piece.ConstraintsPointer),
                LabelFor(piece.DamageSound, piece.PrimarySoundPointer), LabelFor(piece.BurnEffect, piece.EffectPointer),
                LabelFor(piece.BurnSound, piece.SecondarySoundPointer)])
                { ToolTipText = $"Zone offset 0x{piece.Offset:X}" });
        }

        int PieceIndex() => pieces.SelectedIndices.Count == 1 ? pieces.SelectedIndices[0] : -1;
        int StageIndex() => stages.SelectedIndices.Count == 1 ? stages.SelectedIndices[0] : -1;
        void UpdateHealth()
        {
            int i = PieceIndex();
            apply.Enabled = i >= 0 && health.Value != definition.Pieces[i].BaseHealth;
        }
        void Commit(int piece, int? stage = null, float fraction = 0)
        {
            if (applyFixed != null)
                asset = applyFixed(stage is int index
                    ? WaWFixedDestructibleEdit.BreakHealth(asset, piece, index, fraction)
                    : WaWFixedDestructibleEdit.BaseHealth(asset, piece, (int)health.Value));
            else
            {
                var edit = stage is int slot
                    ? WaWDestructibleEditor.SetBreakHealth(zone, asset, piece, slot, fraction)
                    : WaWDestructibleEditor.SetBaseHealth(zone, asset, piece, (int)health.Value);
                record!(edit);
                asset = edit.References.AssetRanges.Single(r => r.PoolOffset == asset.PoolOffset);
            }
            definition = asset.Destructible!;
            int i = PieceIndex();
            pieces.Items[i].SubItems[2].Text = definition.Pieces[i].BaseHealth.ToString();
            int j = StageIndex();
            if (j >= 0)
                stages.Items[j].SubItems[1].Text = definition.Pieces[i].Stages[j].BreakHealth.ToString("R");
            UpdateHealth();
        }
        health.ValueChanged += (_, _) => UpdateHealth();
        health.TextChanged += (_, _) =>
        {
            if (health.Focused) apply.Enabled = true;
        };
        apply.Click += (_, _) =>
        {
            try
            {
                UseWaitCursor = true;
                Commit(PieceIndex());
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Cannot apply health", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        };
        threshold.Click += (_, _) =>
        {
            int i = PieceIndex(), j = StageIndex();
            if (i < 0 || j < 0) return;
            using var dialog = new WaWValueEditDialog($"Piece {i + 1} · Stage {j + 1}",
                "Use a fraction of base health, e.g. 0.5 for half. Keep thresholds in descending order.",
                [("Break at", definition.Pieces[i].Stages[j].BreakHealth)],
                values => Commit(i, j, values[0]));
            dialog.ShowDialog(this);
        };
        picker.SelectedIndexChanged += (_, _) => Preview();
        stages.SelectedIndexChanged += (_, _) =>
        {
            if (StageIndex() >= 0) SelectStage();
            else threshold.Enabled = false;
        };
        pieces.SelectedIndexChanged += (_, _) => SelectPiece();
        Shown += (_, _) =>
        {
            if (pieces.Items.Count > 0)
                pieces.Items[0].Selected = true;
            else SelectPiece();
        };
        ThemeManager.ApplyTheme(this);

        void SelectPiece()
        {
            stages.Items.Clear();
            threshold.Enabled = false;
            health.Enabled = PieceIndex() >= 0;
            UpdateHealth();
            if (pieces.SelectedIndices.Count != 1)
            {
                stageLabel.Text = pieces.Items.Count == 0 ? "No inline pieces" : "Select a piece to see its stages";
                if (pieces.Items.Count == 0) SelectStage();
                return;
            }
            int index = pieces.SelectedIndices[0];
            var piece = definition.Pieces[index];
            health.Value = piece.BaseHealth;
            stageLabel.Text = $"Stages for piece {index + 1}";
            for (int i = 0; i < piece.Stages.Count; i++)
            {
                var stage = piece.Stages[i];
                stages.Items.Add(new ListViewItem([(i + 1).ToString(), stage.BreakHealth.ToString("R"),
                    stage.Model?.AssetName ?? Pointer(stage.ModelPointer), LabelFor(stage.BreakEffect, stage.EffectPointer),
                    LabelFor(stage.BreakSound, stage.SoundPointer), LabelFor(stage.BreakNotify, stage.TextPointer),
                    LabelFor(stage.LoopSound, stage.SecondaryTextPointer),
                    stage.ExtraModels.ElementAtOrDefault(0)?.AssetName ?? Pointer(stage.ExtraModel1Pointer),
                    stage.ExtraModels.ElementAtOrDefault(1)?.AssetName ?? Pointer(stage.ExtraModel2Pointer),
                    stage.ExtraModels.ElementAtOrDefault(2)?.AssetName ?? Pointer(stage.ExtraModel3Pointer),
                    $"0x{stage.Offset:X}"]));
            }
            if (stages.Items.Count > 0) stages.Items[0].Selected = true;
            else SelectStage();
        }

        void SelectStage()
        {
            picker.Items.Clear();
            models.Clear();
            threshold.Enabled = false;
            Add("Pristine", definition.PristineModel, definition.PristineModelPointer);
            int i = PieceIndex(), j = StageIndex();
            if (i >= 0 && j >= 0)
            {
                var stage = definition.Pieces[i].Stages[j];
                threshold.Enabled = editable && WaWDestructibleEditor.CanEditStage(stage);
                Add($"Stage {j + 1}", stage.Model, stage.ModelPointer);
                uint[] extras = [stage.ExtraModel1Pointer, stage.ExtraModel2Pointer, stage.ExtraModel3Pointer];
                for (int k = 0; k < extras.Length; k++)
                    if (extras[k] != 0) Add($"Stage {j + 1} · extra {k + 1}", stage.ExtraModels.ElementAtOrDefault(k), extras[k]);
            }
            picker.SelectedIndex = models.Count > 1 ? 1 : 0;

            void Add(string label, WaWModel? model, uint pointer)
            {
                if (model?.AssetName is { Length: > 1 } name && name[0] == ',')
                    model = assets.FirstOrDefault(a => a.Model != null &&
                        string.Equals(a.Name, name[1..], StringComparison.OrdinalIgnoreCase)).Model ?? model;
                models.Add((model, pointer));
                picker.Items.Add($"{label}   ·   {model?.AssetName ?? Pointer(pointer)}");
            }
        }

        void Preview()
        {
            if (picker.SelectedIndex < 0) return;
            while (host.Controls.Count > 0) host.Controls[0].Dispose();
            var (model, pointer) = models[picker.SelectedIndex];
            if (model is { Surfaces.Count: > 0 })
                host.Controls.Add(new WaWModelViewer(asset with { Name = model.AssetName }, model, zone, openMaterial)
                    { Dock = DockStyle.Fill });
            else
                host.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    Text = pointer == 0 ? "No model in this slot." :
                        $"No local mesh for {model?.AssetName?.TrimStart(',') ?? Pointer(pointer)}." });
            ThemeManager.ApplyTheme(host);
        }

        string LabelFor(WaWMenuText text, uint pointer) => text.InlineOffset >= 0 && text.InlineLength > 0
            ? Encoding.Latin1.GetString(zone, text.InlineOffset, text.InlineLength)
            : Pointer(pointer);

        string TagName(ushort id) => id < scriptStrings.Length && scriptStrings[id] is { Offset: int offset, Length: > 0 } value
            ? $"{Encoding.Latin1.GetString(zone, offset, value.Length)} ({id})"
            : id.ToString();
    }

    private static string Pointer(uint value) => value switch
    {
        0 => "—",
        uint.MaxValue => "Inline",
        uint.MaxValue - 1 => "Inline alias",
        _ => $"0x{value:X8}"
    };

    private static ListView CreateList(string name, params (string Text, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = name, Dock = DockStyle.Fill, View = View.Details, GridLines = true,
            HideSelection = false, FullRowSelect = true, MultiSelect = false, ShowItemToolTips = true
        };
        foreach (var column in columns)
            list.Columns.Add(column.Text, column.Width);
        return list;
    }
}
