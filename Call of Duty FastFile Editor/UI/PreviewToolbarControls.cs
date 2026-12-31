using System.ComponentModel;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class ToolStripCheckBox : ToolStripControlHost
{
    public static ToolStripCheckBox HighDetail() => new("High detail")
    {
        ToolTipText = "Model detail adjusts automatically to the scene. Check to force the highest available detail."
    };

    public ToolStripCheckBox(string text) : base(new CheckBox
    {
        Text = text,
        AutoSize = true,
        BackColor = Color.Transparent,
        UseVisualStyleBackColor = true
    })
    {
        Margin = new Padding(4, 0, 4, 0);
    }

    [DefaultValue(false)]
    public bool Checked
    {
        get => ((CheckBox)Control).Checked;
        set => ((CheckBox)Control).Checked = value;
    }

    public event EventHandler? CheckedChanged
    {
        add => ((CheckBox)Control).CheckedChanged += value;
        remove => ((CheckBox)Control).CheckedChanged -= value;
    }
}

internal sealed class PreviewSurfacePicker : ToolStripComboBox
{
    public PreviewSurfacePicker()
    {
        AccessibleName = "Display mode";
        DropDownStyle = ComboBoxStyle.DropDownList;
        AutoSize = false;
        Width = 96;
        Items.AddRange(["Shaded", "Wireframe"]);
        SelectedIndex = 0;
    }

    public SurfaceMode Mode => SelectedIndex == 1 ? SurfaceMode.Wireframe : SurfaceMode.Shaded;
}
