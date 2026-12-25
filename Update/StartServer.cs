using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Reflection;

[assembly: AssemblyTitle("RF455 Start Server")]
[assembly: AssemblyDescription("Check for server updates and open GoMMO Manager")]
[assembly: AssemblyCompany("SaltyBrain")]
[assembly: AssemblyProduct("RF455 Server Update")]
[assembly: AssemblyVersion("2.3.0.0")]
[assembly: AssemblyFileVersion("2.3.0.0")]

internal static class StartServer
{
    [STAThread]
    private static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string updater = Path.Combine(root, "Update.exe");
        try
        {
            if (!File.Exists(updater)) throw new FileNotFoundException("Поместите актуальный Update.exe в папку сервера.");
            Process.Start(new ProcessStartInfo(updater, "--start-server \"" + root + "\"") { WorkingDirectory = root, UseShellExecute = true });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "RF455 — запуск сервера", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
