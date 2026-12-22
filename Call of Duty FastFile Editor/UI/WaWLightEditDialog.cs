using System.Globalization;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWLightEditDialog : Form
{
    public WaWPrimaryLight EditedLight { get; private set; }

    public WaWLightEditDialog(WaWPrimaryLight light, Func<WaWPrimaryLight, WaWPrimaryLight, WaWPrimaryLight> apply)
    {
        Text = $"Edit light {light.Index}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var fields = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Controls.Add(fields);
        var color = Field("Linear RGB", Format(light.Color));
        var position = light.HasPosition ? Field("Position X Y Z", Format(light.Origin)) : null;
        var direction = light.Type is 1 or 2 ? Field("Stored direction X Y Z", Format(light.Direction)) : null;
        var range = light.HasPosition ? Field("Range", FormatNumber(light.Radius)) : null;
        string innerText = FormatNumber(Degrees(light.InnerCosine)), outerText = FormatNumber(Degrees(light.OuterCosine));
        var inner = light.Type == 2 ? Field("Inner half-angle (°)", innerText) : null;
        var outer = light.Type == 2 ? Field("Outer half-angle (°)", outerText) : null;

        var error = new Label { AutoSize = true, MaximumSize = new Size(450, 0), ForeColor = Color.Firebrick, Visible = false };
        fields.Controls.Add(error, 0, fields.RowCount++);
        fields.SetColumnSpan(error, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        var save = new Button { Text = "Apply", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        fields.Controls.Add(buttons, 0, fields.RowCount++);
        fields.SetColumnSpan(buttons, 2);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) =>
        {
            try
            {
                var update = light with
                {
                    Color = ParseVector(color.Text),
                    Origin = position == null ? light.Origin : ParseVector(position.Text),
                    Direction = direction == null ? light.Direction : ParseVector(direction.Text),
                    Radius = range == null ? light.Radius : ParseNumber(range.Text),
                    InnerCosine = inner == null || inner.Text == innerText ? light.InnerCosine : Cosine(inner.Text),
                    OuterCosine = outer == null || outer.Text == outerText ? light.OuterCosine : Cosine(outer.Text)
                };
                EditedLight = apply(light, update);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException)
            {
                error.Text = ex.Message;
                error.Visible = true;
            }
        };
        ThemeManager.ApplyTheme(this);

        TextBox Field(string label, string value)
        {
            int row = fields.RowCount++;
            fields.Controls.Add(new Label { Text = label, Anchor = AnchorStyles.Left, AutoSize = true }, 0, row);
            var input = new TextBox { Text = value, AccessibleName = label, Width = 270 };
            fields.Controls.Add(input, 1, row);
            return input;
        }
    }

    private static string Format(Vector3 vector) =>
        $"{FormatNumber(vector.X)} {FormatNumber(vector.Y)} {FormatNumber(vector.Z)}";
    private static string FormatNumber(float number) => number.ToString("R", CultureInfo.InvariantCulture);
    private static float Degrees(float cosine) => MathF.Acos(cosine) * (180 / MathF.PI);

    private static float ParseNumber(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number)
            ? number : throw new FormatException("Enter finite numbers using a period for decimals.");

    private static Vector3 ParseVector(string text)
    {
        var fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3)
            throw new FormatException("Enter three numbers separated by spaces.");
        return new Vector3(ParseNumber(fields[0]), ParseNumber(fields[1]), ParseNumber(fields[2]));
    }

    private static float Cosine(string text)
    {
        float angle = ParseNumber(text);
        if (angle is < 0 or > 90)
            throw new FormatException("Cone half-angles must be between 0° and 90°.");
        return Math.Max(0, MathF.Cos(angle * (MathF.PI / 180)));
    }
}
