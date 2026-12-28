using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Read-only details for one placement in the graphics world's original draw table.</summary>
internal sealed class WaWPropInspector : Panel
{
    private readonly Label _hint;
    private readonly Font _headingFont;
    private readonly TableLayoutPanel _fields;
    private readonly TextBox _name, _index, _offset, _x, _y, _z, _pitch, _yaw, _roll, _scale;

    public WaWPropInspector()
    {
        Dock = DockStyle.Right;
        Width = LogicalToDeviceUnits(252);
        Padding = new Padding(10);
        AutoScroll = true;
        AccessibleName = "XModel placement";
        Visible = false;
        _headingFont = new Font(Font, FontStyle.Bold);
        var title = new Label { Text = "Placed XModel  ·  Read-only", Font = _headingFont, Dock = DockStyle.Top, Height = Font.Height * 2 };
        _hint = new Label { Text = "Click a prop on the map to inspect it.", Dock = DockStyle.Top, Height = Font.Height * 4 };
        _fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Visible = false };
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_fields);
        Controls.Add(_hint);
        Controls.Add(title);

        _name = new TextBox { ReadOnly = true, Multiline = true, Height = Font.Height * 3, Dock = DockStyle.Top,
            AccessibleName = "XModel name" };
        _fields.Controls.Add(_name, 0, _fields.RowCount++);
        _fields.SetColumnSpan(_name, 2);
        _index = Field("Instance");
        _offset = Field("Zone offset");
        Heading("Position");
        _x = Field("X");
        _y = Field("Y");
        _z = Field("Z");
        Heading("Rotation (degrees)");
        _pitch = Field("Pitch");
        _yaw = Field("Yaw");
        _roll = Field("Roll");
        Heading("Size");
        _scale = Field("Scale");
    }

    private void Heading(string text)
    {
        var heading = new Label { Text = text, Font = _headingFont, AutoSize = true, Margin = new Padding(3, 14, 3, 5) };
        _fields.Controls.Add(heading, 0, _fields.RowCount++);
        _fields.SetColumnSpan(heading, 2);
    }

    private TextBox Field(string label)
    {
        int row = _fields.RowCount++;
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var value = new TextBox { ReadOnly = true, Dock = DockStyle.Top, AccessibleName = label };
        _fields.Controls.Add(value, 1, row);
        return value;
    }

    public void Inspect(WaWPropPlacement? selection, WaWGraphicsWorld world, byte[] zone)
    {
        _fields.Visible = selection.HasValue;
        _hint.Visible = !selection.HasValue;
        if (selection is not { } prop) return;
        var instance = world.Models[prop.ModelIndex];
        _name.Text = prop.Name ?? "(unnamed XModel)";
        _index.Text = prop.ModelIndex.ToString();
        _offset.Text = $"0x{instance.InstanceOffset:X}";
        _x.Text = prop.Origin.X.ToString("G");
        _y.Text = prop.Origin.Y.ToString("G");
        _z.Text = prop.Origin.Z.ToString("G");
        if (instance.TryReadPose(zone, out var angles, out float scale))
        {
            _pitch.Text = Angle(angles.X);
            _yaw.Text = Angle(angles.Y);
            _roll.Text = Angle(angles.Z);
            _scale.Text = scale.ToString("G");
        }
        else _pitch.Text = _yaw.Text = _roll.Text = _scale.Text = "Unavailable";

        static string Angle(float degrees) => degrees == 0 ? "0" : degrees.ToString("0.###");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _headingFont.Dispose();
        base.Dispose(disposing);
    }
}
