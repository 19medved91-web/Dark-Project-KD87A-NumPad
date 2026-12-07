using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    // Owned by the UI thread. Each manifest references only fully written assets.
    internal sealed class ClockAppearance : IDisposable
    {
        internal const string AssetUrlPrefix = "https://medved.local/store-clock-file/";
        private const int ChunkBytes = 256 * 1024;
        private const int ManifestBytes = 32 * 1024;
        private static readonly string[] FontSlots = { "clock", "date", "weekday" };
        private static readonly string[] TextFonts = { "Times New Roman", "Georgia", "Segoe UI", "Arial" };
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex ClockFontId = new Regex(@"\Afont-(?:[0-9]|1[0-9]|20)\z");
        private static readonly Regex Color = new Regex(@"\A#[0-9a-fA-F]{6}\z");
        private static readonly Regex Mime = new Regex(@"\A[a-zA-Z0-9][a-zA-Z0-9._+-]*/[a-zA-Z0-9][a-zA-Z0-9._+-]*\z");

        public sealed class Asset
        {
            public string token { get; set; }
            public string name { get; set; }
            public string mime { get; set; }
            public int size { get; set; }
        }

        public sealed class Manifest
        {
            public int schema { get; set; }
            public Dictionary<string, string> fonts { get; set; }
            public Dictionary<string, string> colors { get; set; }
            public Dictionary<string, Asset> assets { get; set; }

            public Manifest()
            {
                fonts = new Dictionary<string, string>();
                colors = new Dictionary<string, string>();
                assets = new Dictionary<string, Asset>();
            }

            public Manifest Copy()
            {
                return new Manifest
                {
                    schema = schema,
                    fonts = new Dictionary<string, string>(fonts),
                    colors = new Dictionary<string, string>(colors),
                    assets = new Dictionary<string, Asset>(assets)
                };
            }
        }

        private sealed class Transfer
        {
            public readonly long Id;
            public readonly Asset Asset;
            public readonly string Path;
            public readonly FileStream Stream;
            public readonly TaskCompletionSource<bool> Done = new TaskCompletionSource<bool>();

            public Transfer(long id, Asset asset, string path, FileStream stream)
            {
                Id = id;
                Asset = asset;
                Path = path;
                Stream = stream;
            }
        }

        private readonly string directory, manifestPath, backupPath;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = ManifestBytes };
        private readonly Dictionary<string, Transfer> transfers = new Dictionary<string, Transfer>();
        private readonly Dictionary<string, long> latestTransferIds = new Dictionary<string, long>();
        private Manifest current, backup;
        private bool mainValid;
        private long resetRequestId;

        public ClockAppearance(string dataRoot)
        {
            directory = Path.Combine(dataRoot, "clock-appearance");
            manifestPath = Path.Combine(directory, "appearance.json");
            backupPath = Path.Combine(directory, "appearance.json.bak");
            Manifest main = ReadManifest(manifestPath);
            backup = ReadManifest(backupPath);
            mainValid = main != null;
            current = main ?? backup ?? new Manifest { schema = 1 };
        }

        public object Snapshot()
        {
            var assets = new Dictionary<string, object>();
            foreach (var entry in current.assets)
                assets.Add(entry.Key, DescribeAsset(entry.Key, entry.Value));
            return new { fonts = current.fonts, colors = current.colors, assets };
        }

        public Task Pending
        {
            get
            {
                var tasks = new List<Task>();
                foreach (Transfer transfer in transfers.Values) tasks.Add(transfer.Done.Task);
                return Task.WhenAll(tasks);
            }
        }

        public void ResetTransfers()
        {
            var slots = new List<string>(transfers.Keys);
            foreach (string slot in slots) StopTransfer(slot);
            latestTransferIds.Clear();
            resetRequestId = 0;
        }

        public void Dispose() { ResetTransfers(); }

        public Stream OpenAsset(string uri)
        {
            foreach (var entry in current.assets)
            {
                Asset asset = entry.Value;
                if (!String.Equals(uri, AssetUrl(entry.Key, asset.token), StringComparison.Ordinal)) continue;
                try
                {
                    RequireLocal(directory);
                    string path = AssetPath(asset.token);
                    RequireLocal(path);
                    var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (stream.Length == asset.size) return stream;
                    stream.Dispose();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                break;
            }
            return null;
        }

        public object Handle(string command, Dictionary<string, object> message)
        {
            string slot = ReadString(message, command == "storeClockValue" ? "target" : "slot");
            long id = ReadInteger(message, "id");
            if (!IsSlot(slot) || id <= 0) return null;
            try
            {
                if (id <= resetRequestId)
                    throw new ArgumentException("Запрос оформления отменён сбросом настроек.");
                switch (command)
                {
                    case "storeClockReset":
                        Reset(slot, id);
                        return Result(slot, id, true, null, null);
                    case "storeClockValue":
                        SetValue(slot, ReadString(message, "field"), ReadString(message, "value"));
                        return Result(slot, id, true, null, null);
                    case "storeClockBegin":
                        Begin(slot, id, message);
                        return null;
                    case "storeClockChunk":
                        Append(slot, id, ReadInteger(message, "offset"), ReadString(message, "base64"));
                        return null;
                    case "storeClockFinish":
                        return Result(slot, id, true, null, Finish(slot, id));
                    case "storeClockClear":
                        Clear(slot, id);
                        return Result(slot, id, true, null, null);
                    default:
                        return null;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is FormatException)) throw;
                Transfer transfer;
                if (command != "storeClockValue" && transfers.TryGetValue(slot, out transfer) && transfer.Id == id)
                    StopTransfer(slot);
                return Result(slot, id, false, "Не удалось сохранить оформление часов. " + error.Message, null);
            }
        }

        private void SetValue(string slot, string field, string value)
        {
            if (!IsFontSlot(slot) || value == null) throw new ArgumentException("Неверный элемент оформления.");
            Manifest next = current.Copy();
            if (field == "font" && ValidFont(slot, value, current.assets))
                next.fonts[slot] = value;
            else if (field == "color" && Color.IsMatch(value))
                next.colors[slot] = value.ToLowerInvariant();
            else
                throw new ArgumentException("Неверное значение оформления.");
            Save(next);
        }

        private void Begin(string slot, long id, Dictionary<string, object> message)
        {
            string name = ReadString(message, "name");
            string mime = ReadString(message, "mime");
            long size = ReadInteger(message, "size");
            if (!ValidName(name) || !ValidMime(mime) || size <= 0 || size > MaxSize(slot))
                throw new ArgumentException("Недопустимый файл оформления.");

            AdvanceTransfer(slot, id);
            EnsureDirectory();
            var asset = new Asset { token = Guid.NewGuid().ToString("N"), name = name, mime = mime, size = (int)size };
            string stage = Path.Combine(directory, "stage-" + asset.token + ".tmp");
            var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan);
            transfers.Add(slot, new Transfer(id, asset, stage, stream));
        }

        private void Append(string slot, long id, long offset, string encoded)
        {
            Transfer transfer = GetTransfer(slot, id);
            if (offset != transfer.Stream.Position || String.IsNullOrEmpty(encoded) ||
                encoded.Length > ((ChunkBytes + 2) / 3) * 4)
                throw new ArgumentException("Неверный блок файла.");
            byte[] bytes = Convert.FromBase64String(encoded);
            if (bytes.Length == 0 || bytes.Length > ChunkBytes || offset + bytes.Length > transfer.Asset.size)
                throw new ArgumentException("Неверный размер блока файла.");
            transfer.Stream.Write(bytes, 0, bytes.Length);
        }

        private object Finish(string slot, long id)
        {
            Transfer transfer = GetTransfer(slot, id);
            if (transfer.Stream.Position != transfer.Asset.size) throw new IOException("Файл передан не полностью.");
            transfer.Stream.Flush(true);
            transfer.Stream.Dispose();
            RequireLocal(directory);
            string finalPath = AssetPath(transfer.Asset.token);
            File.Move(transfer.Path, finalPath);
            try
            {
                Manifest next = current.Copy();
                next.assets[slot] = transfer.Asset;
                if (IsFontSlot(slot)) next.fonts[slot] = "custom";
                Save(next);
            }
            catch
            {
                TryDelete(finalPath);
                throw;
            }
            StopTransfer(slot);
            return DescribeAsset(slot, transfer.Asset);
        }

        private void Clear(string slot, long id)
        {
            if (slot != "background") throw new ArgumentException("Недопустимый элемент для сброса.");
            AdvanceTransfer(slot, id);
            if (!current.assets.ContainsKey(slot)) return;
            Manifest next = current.Copy();
            next.assets.Remove(slot);
            Save(next);
        }

        private void Reset(string slot, long id)
        {
            if (slot != "background") throw new ArgumentException("Неверный запрос сброса часов.");
            AdvanceTransfer(slot, id);
            // UI request IDs are monotonic across all font/background slots.
            // Fence queued value/chunk/finish messages before canceling writers;
            // none of the previous transfers may repopulate the reset manifest.
            resetRequestId = id;
            var slots = new List<string>(transfers.Keys);
            foreach (string pending in slots) StopTransfer(pending);
            latestTransferIds.Clear();
            latestTransferIds[slot] = id;
            // Preserve the existing atomic manifest/backup and asset-GC policy.
            Save(new Manifest { schema = 1 });
        }

        private void AdvanceTransfer(string slot, long id)
        {
            long latest;
            if (latestTransferIds.TryGetValue(slot, out latest) && id <= latest)
                throw new ArgumentException("Доступен более новый запрос.");
            latestTransferIds[slot] = id;
            StopTransfer(slot);
        }

        private Transfer GetTransfer(string slot, long id)
        {
            Transfer transfer;
            if (!transfers.TryGetValue(slot, out transfer) || transfer.Id != id)
                throw new ArgumentException("Передача файла уже завершена или заменена.");
            return transfer;
        }

        private void StopTransfer(string slot)
        {
            Transfer transfer;
            if (!transfers.TryGetValue(slot, out transfer)) return;
            transfers.Remove(slot);
            try { transfer.Stream.Dispose(); }
            catch (IOException) { }
            finally
            {
                TryDelete(transfer.Path);
                transfer.Done.TrySetResult(true);
            }
        }

        private void Save(Manifest next)
        {
            EnsureDirectory();
            RequireLocal(manifestPath);
            RequireLocal(backupPath);
            string temp = Path.Combine(directory, "manifest-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = Utf8.GetBytes(json.Serialize(next));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                bool collect = mainValid || backup != null;
                bool replace = File.Exists(manifestPath);
                if (replace) File.Replace(temp, manifestPath, mainValid ? backupPath : null, true);
                else File.Move(temp, manifestPath);
                if (replace && mainValid) backup = current;
                current = next;
                mainValid = true;
                if (collect) CleanUnusedAssets();
            }
            finally { TryDelete(temp); }
        }

        private Manifest ReadManifest(string path)
        {
            try
            {
                RequireLocal(directory);
                RequireLocal(path);
                if (!File.Exists(path) || new FileInfo(path).Length > ManifestBytes) return null;
                Manifest manifest = json.Deserialize<Manifest>(File.ReadAllText(path, Utf8));
                if (manifest == null || manifest.schema != 1 || manifest.assets == null ||
                    manifest.colors == null || manifest.fonts == null) return null;
                foreach (var entry in manifest.assets)
                {
                    Asset asset = entry.Value;
                    if (!IsSlot(entry.Key) || asset == null || !ValidToken(asset.token) ||
                        !ValidName(asset.name) || !ValidMime(asset.mime) ||
                        asset.size <= 0 || asset.size > MaxSize(entry.Key)) return null;
                    string assetPath = AssetPath(asset.token);
                    RequireLocal(assetPath);
                    if (!File.Exists(assetPath) || new FileInfo(assetPath).Length != asset.size) return null;
                }
                foreach (var entry in manifest.fonts)
                    if (!ValidFont(entry.Key, entry.Value, manifest.assets)) return null;
                foreach (var entry in manifest.colors)
                    if (!IsFontSlot(entry.Key) || entry.Value == null || !Color.IsMatch(entry.Value)) return null;
                return manifest;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        private void CleanUnusedAssets()
        {
            try
            {
                RequireLocal(directory);
                if (!Directory.Exists(directory)) return;
                var kept = new HashSet<string>();
                foreach (Asset asset in current.assets.Values) kept.Add(asset.token);
                if (backup != null) foreach (Asset asset in backup.assets.Values) kept.Add(asset.token);
                foreach (Transfer transfer in transfers.Values) kept.Add(transfer.Asset.token);
                foreach (string path in Directory.EnumerateFiles(directory))
                {
                    string name = Path.GetFileName(path);
                    if (OwnedUnusedFile(name, "asset-", ".bin", kept) ||
                        OwnedUnusedFile(name, "stage-", ".tmp", kept) ||
                        OwnedUnusedFile(name, "manifest-", ".tmp", kept)) TryDelete(path);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool OwnedUnusedFile(string name, string prefix, string suffix, HashSet<string> kept)
        {
            if (name.Length != prefix.Length + suffix.Length + 32 || !name.StartsWith(prefix, StringComparison.Ordinal) ||
                !name.EndsWith(suffix, StringComparison.Ordinal)) return false;
            string token = name.Substring(prefix.Length, 32);
            return ValidToken(token) && !kept.Contains(token);
        }

        private void EnsureDirectory()
        {
            RequireLocal(directory);
            Directory.CreateDirectory(directory);
            RequireLocal(directory);
        }

        private static void RequireLocal(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Перенаправление файлов оформления не допускается.");
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool ValidName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= 255 &&
                name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        private static bool ValidMime(string value)
        {
            return value != null && (value.Length == 0 || (value.Length <= 127 && Mime.IsMatch(value)));
        }

        private static bool ValidToken(string token)
        {
            Guid parsed;
            return Guid.TryParseExact(token, "N", out parsed) && token == parsed.ToString("N");
        }

        private static bool ValidFont(string slot, string value, Dictionary<string, Asset> assets)
        {
            if (!IsFontSlot(slot) || value == null) return false;
            if (value == "custom") return assets.ContainsKey(slot);
            return slot == "clock" ? ClockFontId.IsMatch(value) : Array.IndexOf(TextFonts, value) >= 0;
        }

        private static bool IsFontSlot(string slot) { return Array.IndexOf(FontSlots, slot) >= 0; }
        private static bool IsSlot(string slot) { return slot == "background" || IsFontSlot(slot); }
        private static int MaxSize(string slot) { return (slot == "background" ? 20 : 10) * 1024 * 1024; }
        private string AssetPath(string token) { return Path.Combine(directory, "asset-" + token + ".bin"); }
        private static string AssetUrl(string slot, string token) { return AssetUrlPrefix + slot + "/" + token; }
        private static object DescribeAsset(string slot, Asset asset)
        {
            return new { name = asset.name, mime = asset.mime, size = asset.size, url = AssetUrl(slot, asset.token) };
        }
        private static object Result(string slot, long id, bool ok, string message, object asset)
        {
            return new { slot, id, ok, message, asset };
        }

        private static string ReadString(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string : null;
        }

        private static long ReadInteger(Dictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value)) return -1;
            if (value is int) return (int)value;
            return value is long ? (long)value : -1;
        }
    }
}
