using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public partial class RenameDialog : Form
    {
        public string NewFileName { get; private set; } = string.Empty;

        public RenameDialog(string currentName)
        {
            InitializeComponent();
            SuspendLayout();
            Text = "Rename raw file";
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Padding = new Padding(18);
            ClientSize = LogicalToDeviceUnits(new Size(470, 148));
            btnOk.Text = "Rename";
            txtNewFileName.Dock = DockStyle.Top;
            txtNewFileName.AccessibleName = "New file name";
            txtNewFileName.TextChanged += (_, _) => btnOk.Enabled = !string.IsNullOrWhiteSpace(txtNewFileName.Text);
            btnOk.Enabled = false;
            txtNewFileName.Text = currentName;
            Controls.Add(new Label
            {
                Text = "New file name", Dock = DockStyle.Top, Height = Font.Height + 7, AutoSize = false
            });
            Controls.Add(EditorStyle.Actions(btnOk, btnCancel));
            AcceptButton = btnOk;
            CancelButton = btnCancel;
            ResumeLayout(true);
            Shown += (_, _) =>
            {
                txtNewFileName.Focus();
                int start = currentName.Length - Path.GetFileName(currentName).Length;
                txtNewFileName.Select(start, Path.GetFileNameWithoutExtension(currentName).Length);
            };
        }

        private void btnOK_Click(object sender, EventArgs e)
        {
            NewFileName = txtNewFileName.Text.Trim();
            if (string.IsNullOrEmpty(NewFileName))
            {
                MessageBox.Show("File name cannot be empty.", "Invalid Name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.Cancel;
            this.Close();
        }
    }
}
