using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

internal static partial class Program
{
    private static void DeployTools(string target)
    {
        string updater = Path.Combine(target, "Update.exe");
        string source = Application.ExecutablePath;
        if (!Paths.Equals(Path.GetFullPath(source), updater))
        {
            if (!File.Exists(updater) || !SameHash(HashFile(source), HashFile(updater)))
            {
                string pending = updater + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(source, pending);
                    if (File.Exists(updater)) File.Replace(pending, updater, null);
                    else File.Move(pending, updater);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            }
        }
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("RF455.StartServer.exe"))
        {
            if (resource == null) return;
            using (var data = new MemoryStream())
            {
                resource.CopyTo(data);
                byte[] bytes = data.ToArray();
                string launcher = Path.Combine(target, "Start_Server.exe");
                if (File.Exists(launcher) && SameHash(HashFile(launcher), HashBytes(bytes))) return;
                string pending = launcher + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(pending, bytes);
                    if (File.Exists(launcher)) File.Replace(pending, launcher, null);
                    else File.Move(pending, launcher);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            }
        }
    }

    private static void PrepareAndStart(string target, Action<string, int> report)
    {
        CheckStopped(target);
        report("Подготовка базы мира...", 100);
        string python = Path.Combine(target, "PatchData", "runtime", "python.exe");
        string script = Path.Combine(target, "PatchData", "prepare_world.py");
        var info = new ProcessStartInfo(python, "\"" + script + "\"")
        {
            WorkingDirectory = target,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        info.EnvironmentVariables["PYTHONUTF8"] = "1";
        using (Process prepare = Process.Start(info))
        {
            var output = prepare.StandardOutput.ReadToEndAsync();
            var error = prepare.StandardError.ReadToEndAsync();
            prepare.WaitForExit();
            if (prepare.ExitCode != 0)
            {
                string details = error.GetAwaiter().GetResult().Trim();
                if (details.Length == 0) details = output.GetAwaiter().GetResult().Trim();
                throw new IOException("Ошибка подготовки базы мира. " + details);
            }
        }
        CheckStopped(target);
        report("Запуск GoMMO Manager...", 100);
        Process.Start(new ProcessStartInfo(Path.Combine(target, "GoMMO_Manager.exe")) { WorkingDirectory = target, UseShellExecute = true });
    }
}

internal sealed class StartupWindow : UpdateWindow
{
    private readonly BackgroundWorker worker = new BackgroundWorker();
    public int Result { get; private set; }

    public StartupWindow(string folder) : base(folder, true)
    {
        Result = 1;
        worker.WorkerReportsProgress = true;
        worker.DoWork += delegate { Program.Install(folder, Program.ReleaseApi, (s, n) => worker.ReportProgress(n, s), true, t => worker.ReportProgress(0, t)); };
        worker.ProgressChanged += panel.ShowProgress;
        worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Error != null)
            {
                string message = e.Error.Message;
                if (e.Error is WebException) message = "Не удалось проверить обновления на GitHub. Проверьте подключение к интернету.\n\n" + message;
                MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else Result = 0;
            Close();
        };
        Shown += delegate { worker.RunWorkerAsync(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (worker.IsBusy) e.Cancel = true; };
    }
}
