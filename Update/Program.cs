using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.ComponentModel;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;

[assembly: AssemblyTitle("RF455 Update")]
[assembly: AssemblyDescription("RF Online 4.55 server installer and incremental updater")]
[assembly: AssemblyCompany("SaltyBrain")]
[assembly: AssemblyProduct("RF455 Server Update")]
[assembly: AssemblyVersion("2.3.0.0")]
[assembly: AssemblyFileVersion("2.3.0.0")]

internal static partial class Program
{
    public const string ReleaseApi = "https://api.github.com/repos/SaltyBrain/rf455-server/releases/latest";
    private const string ArchiveName = "RF455-Server.zip";
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

    [STAThread]
    public static int Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        if (args.Length == 2 && args[0] == "--start-server")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new StartupWindow(args[1]))
            {
                Application.Run(window);
                return window.Result;
            }
        }
        if (args.Length != 0)
        {
            try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); }
            catch (IOException) { }
            try
            {
                if (args.Length != 2 && args.Length != 4 || args[0] != "--install" || args.Length == 4 && args[2] != "--release")
                    throw new ArgumentException("Update.exe --install <folder> [--release <local release.json>]");
                Install(args[1], args.Length == 4 ? args[3] : ReleaseApi, delegate(string message, int percent) { Console.WriteLine(message); });
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Installer(Path.GetDirectoryName(Application.ExecutablePath)));
        return 0;
    }

    private sealed class Asset
    {
        public string Name { get; set; }
        public string browser_download_url { get; set; }
        public long size { get; set; }
        public string digest { get; set; }
    }
    private sealed class Release
    {
        public string tag_name { get; set; }
        public Asset[] assets { get; set; }
    }
    private sealed class Descriptor
    {
        public string archive { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
        public string version { get; set; }
    }

    private static HttpWebRequest Request(string url)
    {
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "RF455-Update/2.2";
        r.Accept = "application/vnd.github+json, application/octet-stream, */*";
        r.Timeout = 60000;
        r.ReadWriteTimeout = 60000;
        return r;
    }

    private static string ReadText(string location)
    {
        Uri uri;
        if (!Uri.TryCreate(location, UriKind.Absolute, out uri) || uri.IsFile)
            return File.ReadAllText(location);
        if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Требуется HTTPS.");
        using (var response = Request(location).GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream())) return reader.ReadToEnd();
    }

    private static Asset FindAsset(Release release, string name)
    {
        if (release.assets != null)
            foreach (Asset asset in release.assets)
                if (String.Equals(asset.Name, name, StringComparison.Ordinal)) return asset;
        throw new InvalidDataException("В GitHub Release отсутствует " + name);
    }

    public static void Install(string folder, string source, Action<string, int> report, bool startServer = false, Action<Transfer> notify = null)
    {
        string target = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string parent = Path.GetDirectoryName(target);
        if (String.IsNullOrEmpty(parent)) throw new IOException("Выберите отдельную папку для установки сервера.");
        if (File.Exists(target)) throw new IOException("Выберите папку сервера.");
        string lockName = "Local\\RF455Update-" + HashBytes(System.Text.Encoding.UTF8.GetBytes(target.ToUpperInvariant()));
        using (var mutex = new System.Threading.Mutex(false, lockName))
        {
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (System.Threading.AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Обновление этой папки уже выполняется.");
            try
            {
                InstallCore(target, source, report, notify);
                DeployTools(target);
                if (startServer) PrepareAndStart(target, report);
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static void InstallCore(string target, string source, Action<string, int> report, Action<Transfer> notify)
    {
        Directory.CreateDirectory(target);
        report("Получение информации о выпуске...", 0);
        Descriptor descriptor;
        string archiveSource;
        string manifestSource;
        string manifestDigest = null;
        if (String.Equals(source, ReleaseApi, StringComparison.Ordinal))
        {
            var release = Json.Deserialize<Release>(ReadText(source));
            Asset info = FindAsset(release, "release.json");
            Asset archive = FindAsset(release, ArchiveName);
            descriptor = Json.Deserialize<Descriptor>(ReadText(info.browser_download_url));
            if (archive.size != descriptor.size) throw new InvalidDataException("Размер пакета в GitHub не совпадает с манифестом.");
            archiveSource = archive.browser_download_url;
            Asset index = FindAsset(release, ManifestName);
            manifestSource = index.browser_download_url;
            manifestDigest = index.digest;
        }
        else
        {
            source = Path.GetFullPath(source);
            descriptor = Json.Deserialize<Descriptor>(File.ReadAllText(source));
            archiveSource = Path.Combine(Path.GetDirectoryName(source), ArchiveName);
            manifestSource = Path.Combine(Path.GetDirectoryName(source), ManifestName);
        }
        if (descriptor == null || descriptor.archive != ArchiveName || descriptor.size <= 0 || !ValidHash(descriptor.sha256))
            throw new InvalidDataException("Некорректный манифест выпуска.");
        var manifest = LoadManifest(descriptor, manifestSource, manifestDigest);
        bool existing = File.Exists(Path.Combine(target, ReceiptName)) ||
            File.Exists(Path.Combine(target, "db", "gommo_accounts.db")) ||
            manifest.files.Any(entry => File.Exists(SafePath(target, entry.path)));
        if (existing)
        {
            UpdateExisting(target, manifest, archiveSource, report, notify);
            return;
        }
        string stage = Path.Combine(target, ".rf455-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string downloaded = Path.Combine(stage, ArchiveName);
            Uri uri;
            if (Uri.TryCreate(archiveSource, UriKind.Absolute, out uri) && !uri.IsFile)
            {
                if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Требуется HTTPS.");
                using (var response = Request(archiveSource).GetResponse())
                using (var input = response.GetResponseStream()) Download(input, downloaded, descriptor, report, notify);
            }
            else using (var input = File.OpenRead(archiveSource)) Download(input, downloaded, descriptor, report, notify);
            report("Проверяем целостность архива…", 100);
            using (var hash = SHA256.Create())
            using (var file = File.OpenRead(downloaded))
            {
                string value = BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
                if (!String.Equals(value, descriptor.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма пакета не совпадает.");
            }
            string content = Path.Combine(stage, "server");
            Directory.CreateDirectory(content);
            Extract(downloaded, content, report);
            InstallExtractedFiles(target, content, manifest, report);
            report("Установка завершена. Запустите Start_Server.exe.", 100);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static void InstallExtractedFiles(string target, string content, ServerManifest manifest, Action<string, int> report)
    {
        report("Проверяем распакованные файлы…", 100);
        foreach (var entry in manifest.files)
        {
            string source = SafePath(content, entry.path);
            if (!File.Exists(source) || new FileInfo(source).Length != entry.size || !SameHash(HashFile(source), entry.sha256))
                throw new InvalidDataException("Ошибка проверки файла из архива: " + entry.path);
            string destination = SafePath(target, entry.path);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Во время загрузки в папке появился файл с таким именем: " + entry.path + ". Повторите проверку.");
        }
        CheckStopped(target);
        var installed = new List<string>();
        try
        {
            foreach (var entry in manifest.files.OrderBy(entry => Paths.Equals(entry.path, "client/manifest.txt") ? 1 : 0))
            {
                string destination = SafePath(target, entry.path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Move(SafePath(content, entry.path), destination);
                installed.Add(destination);
            }
            WriteReceipt(target, manifest);
        }
        catch
        {
            foreach (string path in installed.AsEnumerable().Reverse()) File.Delete(path);
            throw;
        }
    }

    private static void Download(Stream input, string output, Descriptor descriptor, Action<string, int> report, Action<Transfer> notify)
    {
        var transfer = new Transfer(1, descriptor.size, notify);
        transfer.Begin(ArchiveName, descriptor.size);
        byte[] buffer = new byte[1024 * 1024];
        long done = 0;
        int last = -1;
        using (var destination = File.Create(output))
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                done += read;
                if (done > descriptor.size) throw new InvalidDataException("Размер скачанного пакета превышает ожидаемый.");
                destination.Write(buffer, 0, read);
                transfer.Add(read);
                if (notify != null) continue;
                int percent = (int)(done * 70 / descriptor.size);
                if (last == percent) continue;
                last = percent;
                report(String.Format("Загрузка {0:N0} / {1:N0} МБ", done / 1048576.0, descriptor.size / 1048576.0), percent);
            }
        }
        if (done != descriptor.size) throw new EndOfStreamException("Загрузка пакета прервана.");
        transfer.Finish();
    }

    private static void Extract(string archive, string destination, Action<string, int> report)
    {
        string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using (var zip = ZipFile.OpenRead(archive))
        {
            int count = 0;
            foreach (var entry in zip.Entries)
            {
                string path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || entry.FullName.IndexOf(':') >= 0)
                    throw new InvalidDataException("Недопустимый путь в архиве.");
                if (String.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var from = entry.Open())
                    using (var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) from.CopyTo(to);
                }
                count++;
                if (count == 1 || count % 50 == 0 || count == zip.Entries.Count)
                    report("Распаковано файлов  ·  " + count + " / " + zip.Entries.Count, count * 99 / zip.Entries.Count);
            }
        }
    }
}

internal sealed class Installer : UpdateWindow
{
    private readonly string target;
    private readonly Button install;
    private readonly BackgroundWorker worker = new BackgroundWorker();

    public Installer(string folder) : base(folder, false)
    {
        target = folder;
        install = RetryButton();
        worker.WorkerReportsProgress = true;
        worker.DoWork += delegate { Program.Install(target, Program.ReleaseApi, (s, n) => worker.ReportProgress(n, s), false, t => worker.ReportProgress(0, t)); };
        worker.ProgressChanged += panel.ShowProgress;
        worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
        {
            install.Visible = true;
            if (e.Error != null)
            {
                panel.Failure();
                string message = e.Error.Message;
                if (e.Error is WebException) message = "Не удалось проверить обновления на GitHub. Проверьте подключение к интернету.\n\n" + message;
                MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        install.Click += delegate { BeginCheck(); };
        Shown += delegate { BeginCheck(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (worker.IsBusy) { e.Cancel = true; MessageBox.Show(this, "Дождитесь завершения загрузки и распаковки."); } };
    }

    private void BeginCheck()
    {
        install.Visible = false;
        panel.ResetDisplay();
        worker.RunWorkerAsync();
    }
}
