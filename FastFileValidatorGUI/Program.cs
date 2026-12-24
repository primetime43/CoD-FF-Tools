using FastFileLib.WinForms;

namespace FastFileValidatorGUI;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length > 1)
        {
            MessageBox.Show("Open one FastFile or zone at a time. Add companion files inside the validator.",
                "FastFile Validator", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var window = new FastFileValidationForm(args.FirstOrDefault())
        {
            StartPosition = FormStartPosition.CenterScreen
        };
        if (args.Length == 1)
            window.Shown += (_, _) => window.AcceptButton?.PerformClick();
        Application.Run(window);
    }
}
