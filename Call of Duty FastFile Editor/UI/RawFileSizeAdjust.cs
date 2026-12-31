using System;
using System.ComponentModel;
using System.Windows.Forms;

namespace Call_of_Duty_FastFile_Editor.UI
{
    public partial class RawFileSizeAdjust : Form
    {
        /// <summary>
        /// Gets or sets the current file size. Should be set before showing the form.
        /// </summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int CurrentFileSize { get; set; }
        [DefaultValue(false)]
        public bool CompressedAllocation { get; set; }
        [DefaultValue(false)]
        public bool AllowShrink { get; set; }

        /// <summary>
        /// Gets the new file size entered by the user.
        /// </summary>
        public int NewFileSize { get; private set; }

        public RawFileSizeAdjust()
        {
            InitializeComponent();
        }

        private void RawFileSizeAdjust_Load(object sender, EventArgs e)
        {
            // Update the current size label and set the minimum for the numeric control.
            lblCurrentSize.Text = $"Current file size: {CurrentFileSize} bytes";
            if (AllowShrink)
            {
                Text = "Resize Raw File";
                lblInstruction.Text = "Enter a new allocation in bytes. Shrinking removes trailing zero padding.";
                if (CompressedAllocation)
                {
                    Text = "Resize compressed allocation";
                    lblInstruction.Text = "Enter the stored size in bytes. OK saves immediately.";
                }
                nudNewSize.Minimum = CompressedAllocation ? 1 : 0;
                nudNewSize.Maximum = FastFileLib.RawFileScanner.MaxRawFileSize;
                nudNewSize.Value = CurrentFileSize;
            }
            else
            {
                nudNewSize.Minimum = CurrentFileSize + 1;
                nudNewSize.Value = CurrentFileSize + 1;
            }
        }

        private void btnOK_Click(object sender, EventArgs e)
        {
            if (nudNewSize.Value == CurrentFileSize || (!AllowShrink && nudNewSize.Value < CurrentFileSize))
            {
                MessageBox.Show(AllowShrink ? "Enter a different size." : "The new size must be greater than the current file size.",
                    "Invalid Size", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            NewFileSize = (int)nudNewSize.Value;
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
