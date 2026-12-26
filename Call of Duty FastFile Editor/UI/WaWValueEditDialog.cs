using System.Globalization;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWValueEditDialog : Form
{
    internal static bool TryValue(TextBox input, out float value) =>
        float.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && float.IsFinite(value);

    public WaWValueEditDialog(string title, string hint, (string Label, float Value)[] fields, Action<float[]> apply)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12) };
        var inputs = new List<TextBox>();
        foreach (var (label, value) in fields)
        {
            var input = new TextBox { Width = 165, AccessibleName = label, Text = value.ToString("R") };
            inputs.Add(input);
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            table.Controls.Add(input);
        }
        var note = new Label { Text = hint + "\nUse File > Save to write the FastFile.", AutoSize = true,
            MaximumSize = new Size(380, 0), Padding = new Padding(0, 6, 0, 6) };
        table.Controls.Add(note);
        table.SetColumnSpan(note, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
        var reset = new Button { Text = "Reset", AutoSize = true };
        var save = new Button { Text = "Apply changes", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([reset, save, cancel]);
        table.Controls.Add(buttons);
        table.SetColumnSpan(buttons, 2);
        Controls.Add(table);
        AcceptButton = save;
        CancelButton = cancel;
        reset.Click += (_, _) =>
        {
            for (int i = 0; i < fields.Length; i++) inputs[i].Text = fields[i].Value.ToString("R");
        };
        save.Click += (_, _) =>
        {
            try
            {
                var values = new float[fields.Length];
                for (int i = 0; i < fields.Length; i++)
                    if (!TryValue(inputs[i], out values[i]))
                    {
                        inputs[i].Focus();
                        throw new InvalidDataException($"Enter a finite number for {fields[i].Label}.");
                    }
                UseWaitCursor = true;
                apply(values);
                DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Cannot apply changes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        };
        ThemeManager.ApplyTheme(this);
    }
}
