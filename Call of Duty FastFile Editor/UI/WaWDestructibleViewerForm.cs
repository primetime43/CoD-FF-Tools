using System.Text;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWDestructibleViewerForm : Form
{
    public WaWDestructibleViewerForm(WaWAssetRange asset, WaWDestructibleDefinition definition, byte[] zone)
    {
        Text = $"Destructible – {asset.Name?.TrimStart(',') ?? "Unnamed"}";
        Size = new Size(1080, 560);
        MinimumSize = new Size(700, 400);
        StartPosition = FormStartPosition.CenterParent;

        WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var scriptStrings);
        var pieces = CreateList("Pieces", ("Piece", 60), ("Name", 140), ("Health", 70), ("Tag +0xCC", 155),
            ("Tag +0xF4", 155), ("Constraints", 95), ("Sound", 90), ("Effect", 90), ("Secondary sound", 110));
        var stages = CreateList("Stages", ("Stage", 68), ("Model", 100), ("Effect", 100), ("Sound", 100),
            ("Text +0x14", 100), ("Text +0x18", 100), ("Extra model 1", 100), ("Extra model 2", 100),
            ("Extra model 3", 100), ("Zone offset", 105));
        string pieceCount = definition.Pieces.Count == definition.DeclaredPieceCount
            ? $"{definition.Pieces.Count:N0} pieces"
            : $"{definition.Pieces.Count:N0} inline pieces / {definition.DeclaredPieceCount:N0} declared";
        var summary = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"{pieceCount}  •  Pristine model {Pointer(definition.PristineModelPointer)}" +
                $"  •  Header +0x10 0x{definition.HeaderWord:X8}  •  Zone offset 0x{asset.StartOffset:X}"
        };
        var stageLabel = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 5, 8, 5) };
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(1040, 480), SplitterDistance = 230
        };
        split.Panel1.Controls.Add(pieces);
        split.Panel2.Controls.Add(stages);
        split.Panel2.Controls.Add(stageLabel);
        Controls.Add(split);
        Controls.Add(summary);

        for (int i = 0; i < definition.Pieces.Count; i++)
        {
            var piece = definition.Pieces[i];
            string name = piece.Name.InlineOffset >= 0
                ? Encoding.Latin1.GetString(zone, piece.Name.InlineOffset, piece.Name.InlineLength)
                : Pointer(piece.Name.Pointer);
            pieces.Items.Add(new ListViewItem([(i + 1).ToString(), name, piece.BaseHealth.ToString(),
                TagName(piece.TagId), TagName(piece.SecondaryTagId), Pointer(piece.ConstraintsPointer),
                Pointer(piece.PrimarySoundPointer), Pointer(piece.EffectPointer), Pointer(piece.SecondarySoundPointer)])
                { ToolTipText = $"Zone offset 0x{piece.Offset:X}" });
        }

        pieces.SelectedIndexChanged += (_, _) => SelectPiece();
        Shown += (_, _) =>
        {
            if (pieces.Items.Count > 0)
                pieces.Items[0].Selected = true;
            SelectPiece();
        };
        ThemeManager.ApplyTheme(this);

        void SelectPiece()
        {
            stages.Items.Clear();
            if (pieces.SelectedIndices.Count != 1)
            {
                stageLabel.Text = pieces.Items.Count == 0 ? "No inline pieces" : "Select a piece to see its stages";
                return;
            }
            int index = pieces.SelectedIndices[0];
            var piece = definition.Pieces[index];
            stageLabel.Text = $"Stages for piece {index + 1}";
            for (int i = 0; i < piece.Stages.Count; i++)
            {
                var stage = piece.Stages[i];
                stages.Items.Add(new ListViewItem([(i + 1).ToString(), Pointer(stage.ModelPointer), Pointer(stage.EffectPointer),
                    Pointer(stage.SoundPointer), Pointer(stage.TextPointer), Pointer(stage.SecondaryTextPointer),
                    Pointer(stage.ExtraModel1Pointer), Pointer(stage.ExtraModel2Pointer), Pointer(stage.ExtraModel3Pointer),
                    $"0x{stage.Offset:X}"]));
            }
        }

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
