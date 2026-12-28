using FastFileLib;
using FastFileLib.AI;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class AssistantReviewForm : Form
{
    public AssistantReviewForm(AssistantReply reply)
    {
        Text = $"Review script changes  ·  {reply.Updates.Count} file(s)";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1100, 720);
        MinimumSize = new Size(740, 440);
        Padding = new Padding(10);
        var diff = new TextDiffGrid("Proposed")
        {
            DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders
        };
        diff.Columns[1].HeaderText = "Current";
        var summary = new TextBox { Dock = DockStyle.Top, Height = 75, Multiline = true, ScrollBars = ScrollBars.Vertical,
            ReadOnly = true, Text = string.Join(Environment.NewLine, reply.Diagnostics.Prepend(reply.Message)).ReplaceLineEndings() };
        var files = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 390 };
        files.Items.AddRange(reply.Updates.Select(u => $"#{u.File}   {u.Name}").ToArray());
        var previous = new Button { Text = "Previous change", AutoSize = true };
        var next = new Button { Text = "Next change", AutoSize = true };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
        toolbar.Controls.AddRange([files, previous, next]);
        var cancel = new Button { Text = "Discard", DialogResult = DialogResult.Cancel, AutoSize = true };
        CancelButton = cancel;
        var apply = new Button { Text = $"Apply all ({reply.Updates.Count})", DialogResult = DialogResult.OK, AutoSize = true };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange([cancel, apply]);
        Controls.AddRange([diff, toolbar, summary, footer]);
        previous.Click += (_, _) => diff.JumpToChange(false);
        next.Click += (_, _) => diff.JumpToChange(true);
        files.SelectedIndexChanged += (_, _) =>
        {
            var change = reply.Updates[files.SelectedIndex];
            diff.SetDiff(FastFileTextDiff.Compare(change.Original.TrimEnd('\0'), change.Pending.TrimEnd('\0')));
            previous.Enabled = next.Enabled = diff.ChangeCount > 1;
        };
        ThemeManager.ApplyTheme(this);
        Shown += (_, _) => files.SelectedIndex = 0;
    }
}
