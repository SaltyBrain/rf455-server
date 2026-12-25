using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static partial class Program
{
    private const string ManifestName = "server-manifest.json";
    private const string ReceiptName = ".rf455-server-manifest.json";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    private sealed class ServerManifest
    {
        public string version { get; set; }
        public string archive { get; set; }
        public long archive_size { get; set; }
        public string archive_sha256 { get; set; }
        public FileEntry[] files { get; set; }
    }

    private sealed class FileEntry
    {
        public string path { get; set; }
        public long size { get; set; }
        public string sha256 { get; set; }
        public long offset { get; set; }
        public long compressed_size { get; set; }
        public int method { get; set; }
    }

    private sealed class Receipt
    {
        public string version { get; set; }
        public ReceiptEntry[] files { get; set; }
    }

    private sealed class ReceiptEntry
    {
        public string path { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
        public long modified { get; set; }
        public long created { get; set; }
    }

    private sealed class AppliedChange
    {
        public string Destination;
        public string Backup;
    }

    private static string HashFile(string path)
    {
        using (var hash = SHA256.Create())
        using (var file = File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
    }

    private static string HashBytes(byte[] bytes)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    private static bool ValidHash(string hash)
    {
        return hash != null && hash.Length == 64 && hash.All(Uri.IsHexDigit);
    }

    private static bool SameHash(string first, string second)
    {
        return String.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    private static string SafePath(string root, string relative)
    {
        if (String.IsNullOrEmpty(relative) || relative.IndexOf('\\') >= 0 || relative.IndexOf(':') >= 0 ||
            Path.IsPathRooted(relative) || relative.Split('/').Any(p => p == ".." || p == "." || p.Length == 0))
            throw new InvalidDataException("Недопустимый путь в манифесте.");
        string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(prefix, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Недопустимый путь в манифесте.");
        return path;
    }

    private static bool Preserved(string name)
    {
        return name.StartsWith("settings/", StringComparison.OrdinalIgnoreCase) ||
            Paths.Equals(name, "db/gommo_rf455.db") || Paths.Equals(name, "Launcher/launcher.ini") ||
            Paths.Equals(name, "client/launcher.ini");
    }

    private static bool ContentDatabase(string name)
    {
        return Paths.Equals(name, "db/gamedata_rf455.db");
    }

    private static bool Forbidden(string name)
    {
        string[] pieces = name.Split('/');
        return Paths.Equals(name, ReceiptName) || pieces.Any(p => Paths.Equals(p, "backups") || Paths.Equals(p, "backup") ||
            Paths.Equals(p, "hotbackup") || Paths.Equals(p, "logs") || Paths.Equals(p, "studio-link") ||
            Paths.Equals(p, "gommo_accounts.db") || Paths.Equals(p, "admin-token") || Paths.Equals(p, "install-id"));
    }

    private static ServerManifest LoadManifest(Descriptor descriptor, string manifestSource, string digest)
    {
        string raw = ReadText(manifestSource);
        if (!String.IsNullOrEmpty(digest))
        {
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                !SameHash(HashBytes(Encoding.UTF8.GetBytes(raw)), digest.Substring(7)))
                throw new InvalidDataException("Контрольная сумма манифеста GitHub не совпадает.");
        }
        var manifest = Json.Deserialize<ServerManifest>(raw);
        if (manifest == null || manifest.files == null || manifest.files.Length == 0 ||
            manifest.archive != descriptor.archive || manifest.version != descriptor.version ||
            manifest.archive_size != descriptor.size || !SameHash(manifest.archive_sha256, descriptor.sha256))
            throw new InvalidDataException("Манифест не соответствует архиву выпуска.");
        var names = new HashSet<string>(Paths);
        foreach (var entry in manifest.files)
        {
            SafePath(Path.GetTempPath(), entry.path);
            if (Forbidden(entry.path) || !names.Add(entry.path) || !ValidHash(entry.sha256) ||
                entry.size < 0 || entry.compressed_size < 0 || entry.offset < 0 ||
                entry.offset > descriptor.size || entry.compressed_size > descriptor.size - entry.offset ||
                entry.method != 0 && entry.method != 8 || entry.method == 0 && entry.size != entry.compressed_size ||
                entry.compressed_size == 0 && entry.size != 0)
                throw new InvalidDataException("Некорректная запись манифеста " + entry.path);
        }
        foreach (string required in new[] {"GoMMO_Manager.exe", "Start_RF455.cmd", "client/manifest.txt", "Launcher/rflauncher.exe", "PatchData/initial-world.db", "db/gamedata_rf455.db"})
            if (!names.Contains(required)) throw new InvalidDataException("В манифесте отсутствует " + required);
        return manifest;
    }

    private static Dictionary<string, ReceiptEntry> ReadReceipt(string target)
    {
        var result = new Dictionary<string, ReceiptEntry>(Paths);
        string path = Path.Combine(target, ReceiptName);
        if (!File.Exists(path)) return result;
        try
        {
            var receipt = Json.Deserialize<Receipt>(File.ReadAllText(path));
            if (receipt == null || receipt.files == null) return result;
            foreach (var entry in receipt.files)
            {
                SafePath(target, entry.path);
                if (!Forbidden(entry.path) && ValidHash(entry.sha256)) result[entry.path] = entry;
            }
        }
        catch (Exception)
        {
            result.Clear();
        }
        return result;
    }

    private static void WriteReceipt(string target, ServerManifest manifest)
    {
        var receipt = new Receipt { version = manifest.version, files = manifest.files.Select(entry =>
        {
            var info = new FileInfo(SafePath(target, entry.path));
            return new ReceiptEntry { path = entry.path, sha256 = entry.sha256, size = info.Exists ? info.Length : -1,
                modified = info.Exists ? info.LastWriteTimeUtc.Ticks : 0, created = info.Exists ? info.CreationTimeUtc.Ticks : 0 };
        }).ToArray() };
        string path = Path.Combine(target, ReceiptName);
        string raw = Json.Serialize(receipt);
        if (File.Exists(path) && File.ReadAllText(path) == raw) return;
        string pending = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(pending, raw, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static void CheckStopped(string target)
    {
        string prefix = target.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (string name in new[] { "gameserver", "webserver", "GoMMO_Manager" })
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    string executable;
                    try { executable = process.MainModule.FileName; }
                    catch (InvalidOperationException) { continue; }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        if (process.HasExited) continue;
                        throw new IOException("Закройте " + name + ", чтобы проверить, что сервер остановлен.");
                    }
                    if (executable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Остановите gameserver и webserver и закройте GoMMO Manager перед обновлением.");
                }
            }
        }
    }

    private static bool NeedsFile(string target, FileEntry entry, Dictionary<string, ReceiptEntry> previous)
    {
        var file = new FileInfo(SafePath(target, entry.path));
        if (Preserved(entry.path))
        {
            if (file.Exists) return false;
            if (Paths.Equals(entry.path, "db/gommo_rf455.db") && File.Exists(Path.Combine(target, "db", "gommo_accounts.db"))) return false;
        }
        if (!file.Exists) return true;
        ReceiptEntry cached;
        if (previous.TryGetValue(entry.path, out cached) && SameHash(cached.sha256, entry.sha256))
        {
            // GoMMO and Studio can legitimately modify the content database locally.
            if (ContentDatabase(entry.path)) return false;
            if (file.Length == entry.size && file.Length == cached.size &&
                file.LastWriteTimeUtc.Ticks == cached.modified && file.CreationTimeUtc.Ticks == cached.created) return false;
        }
        return file.Length != entry.size || !SameHash(HashFile(file.FullName), entry.sha256);
    }

    private static void CheckDatabaseJournal(string path)
    {
        foreach (string suffix in new[] { "-wal", "-journal" })
            if (File.Exists(path + suffix) && new FileInfo(path + suffix).Length != 0)
                throw new IOException("В базе игровых данных осталась незавершенная запись. Штатно остановите сервер перед обновлением.");
    }

    private static void UpdateExisting(string target, ServerManifest manifest, string archiveSource, Action<string, int> report, Action<Transfer> notify)
    {
        CheckStopped(target);
        var previous = ReadReceipt(target);
        var names = new HashSet<string>(manifest.files.Select(entry => entry.path), Paths);
        var changed = new List<FileEntry>();
        int checkedFiles = 0;
        foreach (var entry in manifest.files)
        {
            if (NeedsFile(target, entry, previous)) changed.Add(entry);
            checkedFiles++;
            if (checkedFiles % 100 == 0) report("Проверено файлов  ·  " + checkedFiles + " / " + manifest.files.Length, checkedFiles * 100 / manifest.files.Length);
        }
        var removed = previous.Keys.Where(path => !names.Contains(path) && !Preserved(path) && File.Exists(SafePath(target, path))).ToList();
        if (changed.Count == 0 && removed.Count == 0)
        {
            WriteReceipt(target, manifest);
            report(notify == null ? "Обновлений нет. Скачано 0 файлов (0 байт)." : "Установлена последняя версия", 100);
            return;
        }
        // Publish the client manifest only after the actual client files have been replaced.
        changed = changed.OrderBy(entry => Paths.Equals(entry.path, "client/manifest.txt") ? 1 : 0).ToList();
        foreach (var entry in changed.Where(entry => ContentDatabase(entry.path))) CheckDatabaseJournal(SafePath(target, entry.path));
        long total = changed.Sum(entry => entry.compressed_size);
        long transferred = 0;
        report("Подготовка загрузки  ·  " + Transfer.Format(total), 0);
        string stage = Path.Combine(target, ".rf455-update-" + Guid.NewGuid().ToString("N"));
        string backupRoot = Path.Combine(target, "backups", "update-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        var applied = new List<AppliedChange>();
        Directory.CreateDirectory(stage);
        try
        {
            var reader = new RangeReader(archiveSource, manifest.archive_size);
            var transfer = new Transfer(changed.Count, total, notify);
            foreach (var entry in changed)
            {
                string output = SafePath(stage, entry.path);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                transfer.Begin(entry.path, entry.compressed_size);
                reader.Fetch(entry, output, stage, transfer.Add);
                transfer.Finish();
                transferred += entry.compressed_size;
                if (notify == null) report("Скачано файлов: " + transfer.Completed + " / " + changed.Count + " · " + Transfer.Pair(transferred, total),
                    15 + (total == 0 ? 70 : (int)(transferred * 70 / total)));
            }
            report("Устанавливаем обновление…", 100);
            CheckStopped(target);
            foreach (var entry in changed.Where(entry => ContentDatabase(entry.path))) CheckDatabaseJournal(SafePath(target, entry.path));
            // Remove retired package files and back them up locally before writing replacements.
            foreach (string name in removed) ApplyChange(target, backupRoot, name, null, applied);
            foreach (var entry in changed)
            {
                if (ContentDatabase(entry.path))
                    foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                        if (File.Exists(SafePath(target, entry.path) + suffix)) ApplyChange(target, backupRoot, entry.path + suffix, null, applied);
                ApplyChange(target, backupRoot, entry.path, SafePath(stage, entry.path), applied);
            }
            WriteReceipt(target, manifest);
        }
        catch
        {
            foreach (var item in applied.AsEnumerable().Reverse())
            {
                if (item.Backup != null && File.Exists(item.Backup))
                {
                    if (File.Exists(item.Destination)) File.Replace(item.Backup, item.Destination, null);
                    else File.Move(item.Backup, item.Destination);
                }
                else if (item.Backup == null && File.Exists(item.Destination)) File.Delete(item.Destination);
            }
            throw;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        report(String.Format("Готово. Обновлено файлов: {0}. Удалено: {1}.", changed.Count, removed.Count), 100);
    }

    private static void ApplyChange(string target, string backupRoot, string name, string replacement, List<AppliedChange> applied)
    {
        string destination = SafePath(target, name);
        string backup = null;
        if (File.Exists(destination))
        {
            backup = SafePath(backupRoot, name);
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            if (replacement == null) File.Move(destination, backup);
            else File.Replace(replacement, destination, backup);
        }
        else if (replacement != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            File.Move(replacement, destination);
        }
        else return;
        applied.Add(new AppliedChange { Destination = destination, Backup = backup });
    }

    private sealed class RangeReader
    {
        private readonly string source;
        private readonly long archiveSize;
        private readonly bool remote;
        private string redirected;

        public RangeReader(string source, long archiveSize)
        {
            this.source = source;
            this.archiveSize = archiveSize;
            Uri uri;
            remote = Uri.TryCreate(source, UriKind.Absolute, out uri) && !uri.IsFile;
        }

        public void Fetch(FileEntry entry, string output, string stage, Action<int> received)
        {
            string compressed = Path.Combine(stage, ".range-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var raw = new FileStream(compressed, FileMode.CreateNew, FileAccess.Write))
                {
                    if (entry.compressed_size != 0)
                    {
                        if (remote) FetchRemote(entry, raw, received);
                        else using (var input = File.OpenRead(source))
                        {
                            if (input.Length != archiveSize) throw new InvalidDataException("Размер локального архива отличается от манифеста.");
                            input.Seek(entry.offset, SeekOrigin.Begin);
                            CopyBytes(input, raw, entry.compressed_size, false, received);
                        }
                    }
                }
                using (var input = File.OpenRead(compressed))
                using (var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                {
                    if (entry.method == 8)
                    {
                        using (var inflated = new DeflateStream(input, CompressionMode.Decompress)) CopyBytes(inflated, destination, entry.size, true);
                    }
                    else CopyBytes(input, destination, entry.size, true);
                }
                if (!SameHash(HashFile(output), entry.sha256)) throw new InvalidDataException("Ошибка контрольной суммы: " + entry.path);
            }
            finally { if (File.Exists(compressed)) File.Delete(compressed); }
        }

        private void FetchRemote(FileEntry entry, Stream destination, Action<int> received)
        {
            long end = entry.offset + entry.compressed_size - 1;
            string url = redirected ?? source;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (new Uri(url).Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Требуется HTTPS.");
                var request = Request(url);
                request.AllowAutoRedirect = false;
                request.Accept = "application/octet-stream";
                request.AddRange(entry.offset, end);
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException ex)
                {
                    using (var failed = ex.Response as HttpWebResponse)
                    {
                        if (redirected != null && failed != null && (failed.StatusCode == HttpStatusCode.Forbidden || failed.StatusCode == HttpStatusCode.Unauthorized))
                        {
                            redirected = null;
                            url = source;
                            continue;
                        }
                    }
                    throw;
                }
                using (response)
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string location = response.Headers["Location"];
                        if (String.IsNullOrEmpty(location)) throw new InvalidDataException("GitHub вернул некорректное перенаправление.");
                        url = new Uri(new Uri(url), location).AbsoluteUri;
                        continue;
                    }
                    string expected = String.Format("bytes {0}-{1}/{2}", entry.offset, end, archiveSize);
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Headers["Content-Range"] != expected || response.ContentLength != entry.compressed_size)
                        throw new InvalidDataException("GitHub не подтвердил частичную загрузку файла " + entry.path);
                    redirected = url;
                    using (var input = response.GetResponseStream()) CopyBytes(input, destination, entry.compressed_size, true, received);
                    return;
                }
            }
            throw new IOException("Не удалось получить ссылку на файл GitHub.");
        }
    }

    private static void CopyBytes(Stream input, Stream output, long size, bool requireEnd = false, Action<int> received = null)
    {
        byte[] buffer = new byte[128 * 1024];
        long remaining = size;
        while (remaining > 0)
        {
            int read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0) throw new EndOfStreamException("Получен неполный файл.");
            output.Write(buffer, 0, read);
            remaining -= read;
            if (received != null) received(read);
        }
        if (requireEnd && input.ReadByte() != -1) throw new InvalidDataException("Размер полученного файла отличается от манифеста.");
    }
}
