using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    internal sealed class DisplayThemeDescriptor
    {
        public DisplayThemeDescriptor() { }
        public int schema { get; set; }
        public string id { get; set; }
        public string name { get; set; }
        public string description { get; set; }
        public string version { get; set; }
        public string preview { get; set; }
        public DisplayThemeField[] settings { get; set; }
        public DisplayThemeExport[] exports { get; set; }
        public bool positionEditing { get; set; }
        public string kdUnavailableReason { get; set; }
        public string revision { get; set; }
        internal bool ImportedExplicitly { get; set; }
        internal string StoreCardId { get; set; }
    }

    internal sealed class DisplayThemeField
    {
        public DisplayThemeField() { }
        public string key { get; set; }
        public string label { get; set; }
        public string group { get; set; }
        public string type { get; set; }
        public object @default { get; set; }
        public DisplayThemeChoice[] options { get; set; }
        public double? min { get; set; }
        public double? max { get; set; }
        public double? step { get; set; }
        public string[] extensions { get; set; }
        public int? maxBytes { get; set; }
    }

    internal sealed class DisplayThemeChoice
    {
        public DisplayThemeChoice() { }
        public string value { get; set; }
        public string label { get; set; }
    }

    internal sealed class DisplayThemeExport
    {
        public DisplayThemeExport() { }
        public string format { get; set; }
        public string path { get; set; }
        public string sha256 { get; set; }
    }

    internal sealed class DisplayThemeLibrary
    {
        internal const int MaximumPackageBytes = 32 * 1024 * 1024;
        private const int MaximumExpandedBytes = 64 * 1024 * 1024;
        private const int MaximumImageBytes = 16 * 1024 * 1024;
        private const int MaximumFontBytes = 10 * 1024 * 1024;
        private const int MaximumTextBytes = 4 * 1024 * 1024;
        private const int MaximumManifestBytes = 128 * 1024;
        private const int MaximumEntries = 256;
        private const string ManifestFile = "theme.json";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Identifier = new Regex(@"\A[a-z][a-z0-9-]{0,62}\z", RegexOptions.CultureInvariant);
        private static readonly Regex Segment = new Regex(@"\A[A-Za-z0-9_.-]{1,100}\z", RegexOptions.CultureInvariant);
        private static readonly Regex ReservedSegment = new Regex(@"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex VersionText = new Regex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex Color = new Regex(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.CultureInvariant);
        private static readonly Regex Hash = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex FormatName = new Regex(@"\A[A-Z][A-Z0-9-]{0,15}\z", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Builtins = new HashSet<string>(new[] { "animation", "clock", "bear", "base", "daisy" }, StringComparer.Ordinal);
        private static readonly uint[] CrcTable = CreateCrcTable();

        private sealed class ThemeState
        {
            public ThemeState() { }
            public int schema { get; set; }
            public string revision { get; set; }
            public bool imported { get; set; }
            public string storeCardId { get; set; }
            public Dictionary<string, SavedOption> values { get; set; }
        }

        private sealed class SavedOption
        {
            public SavedOption() { }
            public string type { get; set; }
            public object value { get; set; }
            public SavedAsset asset { get; set; }
        }

        private sealed class SavedAsset
        {
            public SavedAsset() { }
            public string name { get; set; }
            public string revision { get; set; }
            public int bytes { get; set; }
        }

        private sealed class ThemeRecord
        {
            internal DisplayThemeDescriptor Descriptor;
            internal ThemeState State;
            internal bool Primary;
        }

        private readonly object gate = new object();
        private readonly string dataRoot, root;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaximumManifestBytes, RecursionLimit = 20 };

        internal DisplayThemeLibrary(string dataRoot) : this(dataRoot, "DisplayThemes") { }

        internal DisplayThemeLibrary(string dataRoot, string directory)
        {
            this.dataRoot = Path.GetFullPath(dataRoot);
            root = Path.Combine(this.dataRoot, directory);
        }

        internal DisplayThemeDescriptor[] List()
        {
            lock (gate)
            {
                CheckRoot();
                if (!Directory.Exists(root)) return new DisplayThemeDescriptor[0];
                return Directory.GetDirectories(root).Select(Path.GetFileName).Where(ValidId)
                    .Select(ReadTheme).Where(item => item != null).Select(item => item.Descriptor)
                    .OrderBy(item => item.name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(item => item.id, StringComparer.Ordinal).ToArray();
            }
        }

        internal DisplayThemeDescriptor Find(string id)
        {
            lock (gate)
            {
                ThemeRecord theme = ValidId(id) ? ReadTheme(id) : null;
                return theme == null ? null : theme.Descriptor;
            }
        }

        internal DisplayThemeDescriptor Import(string packagePath)
        {
            return Import(packagePath, CancellationToken.None);
        }

        internal DisplayThemeDescriptor Import(string packagePath, CancellationToken token)
        {
            return Import(packagePath, token, null);
        }

        internal DisplayThemeDescriptor Import(string packagePath, CancellationToken token, string expectedId)
        {
            return Import(packagePath, token, expectedId, null);
        }

        internal DisplayThemeDescriptor Import(string packagePath, CancellationToken token, string expectedId, string storeCardId)
        {
            lock (gate)
            {
                RequirePlain(packagePath);
                using (var input = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length <= 0 || input.Length > MaximumPackageBytes)
                        throw new InvalidDataException("Пакет темы превышает допустимый размер 32 МБ или пуст.");
                    token.ThrowIfCancellationRequested();
                    string revision = Digest(input);
                    input.Position = 0;
                    using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true))
                    {
                        Dictionary<string, ZipArchiveEntry> entries = PackageEntries(zip);
                        Dictionary<ZipArchiveEntry, uint> checksums = PackageChecksums(input, zip);
                        ZipArchiveEntry manifest;
                        if (!entries.TryGetValue(ManifestFile, out manifest) || manifest.FullName != ManifestFile)
                            throw new InvalidDataException("В корне пакета требуется theme.json.");
                        DisplayThemeDescriptor descriptor = ParseDescriptor(Text(ReadEntry(manifest, MaximumManifestBytes, checksums[manifest])), revision);
                        descriptor.StoreCardId = storeCardId;
                        if (expectedId != null && !String.Equals(expectedId, descriptor.id, StringComparison.Ordinal))
                            throw new InvalidDataException("Идентификатор темы в пакете не совпадает с каталогом.");
                        ValidatePackageLinks(descriptor, entries);
                        ThemeRecord before = ReadTheme(descriptor.id);
                        bool localFolder = false;
#if LOCAL_DISPLAY_THEMES
                        localFolder = storeCardId == MainWindow.LocalDisplayThemeSource;
#endif
                        if (before != null && before.Descriptor.revision == revision && before.Descriptor.ImportedExplicitly &&
                            before.Descriptor.StoreCardId == storeCardId)
                            return before.Descriptor;
                        if (before != null && before.Descriptor.revision == revision)
                        {
                            before.Descriptor.ImportedExplicitly = true;
                            before.Descriptor.StoreCardId = storeCardId;
                            SaveState(before.Descriptor, CompatibleValues(before.Descriptor, before.State.values), before.Primary);
                            return before.Descriptor;
                        }
                        if (before != null)
                        {
                            int order = Version.Parse(descriptor.version).CompareTo(Version.Parse(before.Descriptor.version));
                            if (order < 0 || order == 0 && !localFolder)
                                throw new InvalidDataException("Установлен пакет этой темы с таким же или более новым номером. Укажите новую версию темы.");
                        }
                        descriptor.ImportedExplicitly = true;
                        InstallRevision(descriptor, entries, checksums, before, token);
                        return descriptor;
                    }
                }
            }
        }

        internal Dictionary<string, object> ReadValues(string id)
        {
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                return DescribeValues(theme.Descriptor, CompatibleValues(theme.Descriptor, theme.State.values));
            }
        }

        internal Dictionary<string, object> SetValue(string id, string key, object value)
        {
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                DisplayThemeField field = RequireField(theme.Descriptor, key);
                object normalized;
                if (IsFileField(field) || !TryValue(field, value, out normalized))
                    throw new InvalidDataException("Недопустимое значение настройки темы.");
                var values = CompatibleValues(theme.Descriptor, theme.State.values);
                values[key] = new SavedOption { type = field.type, value = normalized };
                SaveState(theme.Descriptor, values, theme.Primary);
                return DescribeValues(theme.Descriptor, values);
            }
        }

        internal Dictionary<string, object> SetPositions(string id, Dictionary<string, object> positions)
        {
            if (positions == null || positions.Count == 0 || positions.Count > 16)
                throw new InvalidDataException("Некорректный набор координат темы.");
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                if (!theme.Descriptor.positionEditing)
                    throw new InvalidDataException("Тема не поддерживает настройку положения.");
                var values = CompatibleValues(theme.Descriptor, theme.State.values);
                foreach (var position in positions)
                {
                    DisplayThemeField field = RequireField(theme.Descriptor, position.Key);
                    object normalized;
                    if (field.type != "number" || !field.key.StartsWith("position-", StringComparison.Ordinal) ||
                        !TryValue(field, position.Value, out normalized))
                        throw new InvalidDataException("Недопустимая координата элемента темы.");
                    values[field.key] = new SavedOption { type = field.type, value = normalized };
                }
                SaveState(theme.Descriptor, values, theme.Primary);
                return DescribeValues(theme.Descriptor, values);
            }
        }

        internal Dictionary<string, object> SetAsset(string id, string key, string filePath)
        {
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                DisplayThemeField field = RequireFileField(theme.Descriptor, key);
                string name = Path.GetFileName(filePath);
                string extension = name == null ? "" : Path.GetExtension(name).ToLowerInvariant();
                if (!ValidAssetName(name) || !field.extensions.Contains(extension))
                    throw new InvalidDataException("Тип файла отсутствует в списке разрешённых для этой настройки.");
                RequirePlain(filePath);
                byte[] bytes;
                using (var input = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    bytes = ReadExact(input, input.Length, field.maxBytes.Value);
                ValidateResource(extension, bytes);
                string digest;
                using (var stream = new MemoryStream(bytes, false)) digest = Digest(stream);
                var asset = new SavedAsset { name = name, revision = digest, bytes = bytes.Length };
                EnsureFolder(ThemePath(id, "assets"));
                string path = AssetPath(id, asset);
                if (!File.Exists(path) || !Matches(path, asset.bytes, digest))
                    SaveBytes(path, bytes, null);
                var values = CompatibleValues(theme.Descriptor, theme.State.values);
                values[key] = new SavedOption { type = field.type, asset = asset };
                SaveState(theme.Descriptor, values, theme.Primary);
                return DescribeValues(theme.Descriptor, values);
            }
        }

        internal Dictionary<string, object> ClearAsset(string id, string key)
        {
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                RequireFileField(theme.Descriptor, key);
                var values = CompatibleValues(theme.Descriptor, theme.State.values);
                if (values.Remove(key)) SaveState(theme.Descriptor, values, theme.Primary);
                return DescribeValues(theme.Descriptor, values);
            }
        }

        internal Dictionary<string, object> Reset(string id)
        {
            lock (gate)
            {
                ThemeRecord theme = RequireTheme(id);
                var values = new Dictionary<string, SavedOption>(StringComparer.Ordinal);
                SaveState(theme.Descriptor, values, theme.Primary);
                return DescribeValues(theme.Descriptor, values);
            }
        }

        internal Stream OpenFile(string id, string revision, string path, out string mime)
        {
            mime = null;
            if (!ValidId(id) || !ValidDigest(revision) || !ValidRelative(path)) return null;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            string contentType = Mime(extension);
            if (contentType == null || String.Equals(path, ManifestFile, StringComparison.OrdinalIgnoreCase)) return null;
            lock (gate)
            {
                ThemeRecord theme = ReadTheme(id);
                if (theme == null || theme.Descriptor.revision != revision) return null;
                try
                {
                    Stream file = OpenBounded(ThemePath(id, "revisions", revision, path.Replace('/', Path.DirectorySeparatorChar)), SizeLimit(extension));
                    mime = contentType;
                    return file;
                }
                catch (IOException) { return null; }
                catch (InvalidDataException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }

        internal Stream OpenAsset(string id, string revision, string key, out string mime)
        {
            return OpenAsset(id, revision, key, null, out mime);
        }

        internal Stream OpenAsset(string id, string revision, string key, string assetRevision, out string mime)
        {
            mime = null;
            if (!ValidId(id) || !ValidDigest(revision) || !ValidKey(key) ||
                assetRevision != null && !ValidDigest(assetRevision)) return null;
            lock (gate)
            {
                ThemeRecord theme = ReadTheme(id);
                if (theme == null || theme.Descriptor.revision != revision) return null;
                DisplayThemeField field = theme.Descriptor.settings.FirstOrDefault(item => item.key == key);
                SavedOption saved;
                if (field == null || !IsFileField(field) || !theme.State.values.TryGetValue(key, out saved) ||
                    !ValidSavedAsset(theme.Descriptor.id, field, saved) ||
                    assetRevision != null && saved.asset.revision != assetRevision) return null;
                try
                {
                    var stream = OpenBounded(AssetPath(id, saved.asset), saved.asset.bytes);
                    try
                    {
                        if (stream.Length != saved.asset.bytes || Digest(stream) != saved.asset.revision)
                        { stream.Dispose(); return null; }
                        stream.Position = 0;
                        mime = Mime(Path.GetExtension(saved.asset.name).ToLowerInvariant());
                        return stream;
                    }
                    catch { stream.Dispose(); throw; }
                }
                catch (IOException) { return null; }
                catch (InvalidDataException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }

        internal Stream OpenExport(string id, string revision, string format)
        {
            if (!ValidId(id) || !ValidDigest(revision) || format != "MTH1") return null;
            lock (gate)
            {
                ThemeRecord theme = ReadTheme(id);
                if (theme == null || theme.Descriptor.revision != revision) return null;
                DisplayThemeExport export = theme.Descriptor.exports.FirstOrDefault(item => item.format == format);
                if (export == null) return null;
                try
                {
                    using (Stream stream = OpenBounded(ThemePath(id, "revisions", revision, export.path.Replace('/', Path.DirectorySeparatorChar)), MaximumImageBytes))
                    {
                        byte[] bytes = ReadExact(stream, stream.Length, MaximumImageBytes);
                        if (!Word(bytes, 0, "MTH1") || !HasDigest(bytes, export.sha256)) return null;
                        return new MemoryStream(bytes, false);
                    }
                }
                catch (IOException) { return null; }
                catch (InvalidDataException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }

        private ThemeRecord RequireTheme(string id)
        {
            ThemeRecord theme = ValidId(id) ? ReadTheme(id) : null;
            if (theme == null) throw new InvalidDataException("Тема экрана отсутствует или повреждена.");
            return theme;
        }

        private ThemeRecord ReadTheme(string id)
        {
            return ReadTheme(id, "state.json", true) ?? ReadTheme(id, "state.json.bak", false);
        }

        private ThemeRecord ReadTheme(string id, string stateName, bool primary)
        {
            try
            {
                string stateFile = ThemePath(id, stateName);
                if (!File.Exists(stateFile)) return null;
                ThemeState state = json.Deserialize<ThemeState>(ReadTextFile(stateFile, MaximumManifestBytes));
                if (state == null || state.schema != 1 || !ValidDigest(state.revision) || state.values == null || state.values.Count > MaximumEntries)
                    return null;
                string manifest = ThemePath(id, "revisions", state.revision, ManifestFile);
                DisplayThemeDescriptor descriptor = ParseDescriptor(ReadTextFile(manifest, MaximumManifestBytes), state.revision);
                descriptor.ImportedExplicitly = state.imported;
                descriptor.StoreCardId = state.storeCardId;
                if (descriptor.id != id || !File.Exists(ThemePath(id, "revisions", state.revision, descriptor.preview.Replace('/', Path.DirectorySeparatorChar))))
                    return null;
                return new ThemeRecord { Descriptor = descriptor, State = state, Primary = primary };
            }
            catch (Exception error)
            {
                if (!Recoverable(error)) throw;
                return null;
            }
        }

        private static bool Recoverable(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is InvalidOperationException || error is OverflowException;
        }

        private static DisplayThemeField RequireField(DisplayThemeDescriptor descriptor, string key)
        {
            DisplayThemeField field = descriptor.settings.FirstOrDefault(item => item.key == key);
            if (field == null) throw new InvalidDataException("Неизвестная настройка темы.");
            return field;
        }

        private static DisplayThemeField RequireFileField(DisplayThemeDescriptor descriptor, string key)
        {
            DisplayThemeField field = RequireField(descriptor, key);
            if (!IsFileField(field)) throw new InvalidDataException("Эта настройка не принимает файлы.");
            return field;
        }

        private Dictionary<string, SavedOption> CompatibleValues(DisplayThemeDescriptor descriptor, Dictionary<string, SavedOption> input)
        {
            var result = new Dictionary<string, SavedOption>(StringComparer.Ordinal);
            foreach (DisplayThemeField field in descriptor.settings)
            {
                SavedOption saved;
                if (!input.TryGetValue(field.key, out saved) || saved == null || field.type != saved.type) continue;
                if (IsFileField(field))
                {
                    if (ValidSavedAsset(descriptor.id, field, saved)) result.Add(field.key, saved);
                }
                else
                {
                    object normalized;
                    if (TryValue(field, saved.value, out normalized))
                        result.Add(field.key, new SavedOption { type = field.type, value = normalized });
                }
            }
            return result;
        }

        private bool ValidSavedAsset(string id, DisplayThemeField field, SavedOption saved)
        {
            if (saved == null || saved.type != field.type || saved.asset == null) return false;
            SavedAsset asset = saved.asset;
            if (!ValidAssetName(asset.name) || !ValidDigest(asset.revision) || asset.bytes <= 0 ||
                asset.bytes > field.maxBytes.Value || !field.extensions.Contains(Path.GetExtension(asset.name).ToLowerInvariant())) return false;
            try
            {
                return new FileInfo(AssetPath(id, asset)).Length == asset.bytes;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static Dictionary<string, object> DescribeValues(DisplayThemeDescriptor descriptor, Dictionary<string, SavedOption> stored)
        {
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (DisplayThemeField field in descriptor.settings)
            {
                SavedOption saved;
                if (!stored.TryGetValue(field.key, out saved)) values.Add(field.key, field.@default);
                else if (IsFileField(field))
                {
                    SavedAsset asset = saved.asset;
                    values.Add(field.key, new { asset.name, asset.revision, mime = Mime(Path.GetExtension(asset.name).ToLowerInvariant()) });
                }
                else values.Add(field.key, saved.value);
            }
            return values;
        }

        private void SaveState(DisplayThemeDescriptor descriptor, Dictionary<string, SavedOption> values, bool primary)
        {
            var state = new ThemeState { schema = 1, revision = descriptor.revision, values = values,
                imported = descriptor.ImportedExplicitly, storeCardId = descriptor.StoreCardId };
            string target = ThemePath(descriptor.id, "state.json");
            string backup = primary ? ThemePath(descriptor.id, "state.json.bak") : null;
            SaveBytes(target, Utf8.GetBytes(json.Serialize(state)), backup);
        }

        private static void SaveBytes(string path, byte[] bytes, string backup)
        {
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                RequirePlain(path);
                if (backup != null) RequirePlain(backup);
                if (File.Exists(path)) File.Replace(pending, path, backup);
                else File.Move(pending, path);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }

        private static Dictionary<string, ZipArchiveEntry> PackageEntries(ZipArchive zip)
        {
            if (zip.Entries.Count == 0 || zip.Entries.Count > MaximumEntries)
                throw new InvalidDataException("В пакете недопустимое количество файлов.");
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                string path = directory ? entry.FullName.Substring(0, entry.FullName.Length - 1) : entry.FullName;
                int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (!ValidRelative(path) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                    unixType != 0 && unixType != (directory ? 0x4000 : 0x8000))
                    throw new InvalidDataException("Недопустимый путь или тип записи в пакете темы.");
                if (directory)
                {
                    if (entry.Length != 0 || !directories.Add(path) || entries.ContainsKey(path))
                        throw new InvalidDataException("Повторяющийся или повреждённый каталог в пакете темы.");
                    continue;
                }
                string extension = Path.GetExtension(path).ToLowerInvariant();
                int limit = String.Equals(path, ManifestFile, StringComparison.OrdinalIgnoreCase) ? MaximumManifestBytes : SizeLimit(extension);
                if (limit == 0 || entry.Length <= 0 || entry.Length > limit || entries.ContainsKey(path) || directories.Contains(path))
                    throw new InvalidDataException("Недопустимый тип, размер или повторяющийся файл пакета: " + path);
                total += entry.Length;
                if (total > MaximumExpandedBytes) throw new InvalidDataException("Распакованный пакет темы превышает 64 МБ.");
                entries.Add(path, entry);
            }
            foreach (string path in entries.Keys.Concat(directories))
            {
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                    if (entries.ContainsKey(path.Substring(0, slash)))
                        throw new InvalidDataException("Путь к каталогу совпал с именем файла в пакете темы.");
            }
            return entries;
        }

        private static void ValidatePackageLinks(DisplayThemeDescriptor descriptor, Dictionary<string, ZipArchiveEntry> entries)
        {
            ZipArchiveEntry entry;
            if (!entries.TryGetValue(descriptor.preview, out entry) || entry.FullName != descriptor.preview)
                throw new InvalidDataException("В пакете отсутствует HTML-файл предпросмотра, указанный в theme.json.");
            foreach (DisplayThemeExport export in descriptor.exports)
                if (!entries.TryGetValue(export.path, out entry) || entry.FullName != export.path)
                    throw new InvalidDataException("В пакете отсутствует файл экспорта для KD.");
            foreach (string path in entries.Keys)
                if (IsExportExtension(Path.GetExtension(path).ToLowerInvariant()) && !descriptor.exports.Any(item => item.path == path))
                    throw new InvalidDataException("Файл экспорта для KD отсутствует в описателе темы.");
        }

        // The Framework ZipArchive exposes no CRC and does not check it when reading an entry.
        // The bounded package format uses the ordinary, single-part ZIP central directory.
        private static Dictionary<ZipArchiveEntry, uint> PackageChecksums(Stream input, ZipArchive zip)
        {
            long tailStart = Math.Max(0, input.Length - 65557);
            input.Position = tailStart;
            using (var reader = new BinaryReader(input, Utf8, true))
            {
                byte[] tail = reader.ReadBytes((int)(input.Length - tailStart));
                for (int end = tail.Length - 22; end >= 0; end--)
                {
                    if (Little32(tail, end) != 0x06054B50 || end + 22 + Little16(tail, end + 20) != tail.Length) continue;
                    int count = Little16(tail, end + 10);
                    long centralStart = Little32(tail, end + 16), centralEnd = tailStart + end;
                    if (Little32(tail, end + 4) != 0 || count != Little16(tail, end + 8) ||
                        count != zip.Entries.Count || centralStart + Little32(tail, end + 12) != centralEnd) break;
                    var result = new Dictionary<ZipArchiveEntry, uint>();
                    input.Position = centralStart;
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        byte[] header = reader.ReadBytes(46);
                        if (header.Length != 46 || Little32(header, 0) != 0x02014B50 ||
                            Little32(header, 20) != entry.CompressedLength || Little32(header, 24) != entry.Length)
                            throw new InvalidDataException("Повреждён каталог ZIP.");
                        long next = input.Position + Little16(header, 28) + Little16(header, 30) + Little16(header, 32);
                        if (next > centralEnd) throw new InvalidDataException("Повреждён каталог ZIP.");
                        result.Add(entry, Little32(header, 16));
                        input.Position = next;
                    }
                    if (input.Position != centralEnd) throw new InvalidDataException("Повреждён каталог ZIP.");
                    return result;
                }
            }
            throw new InvalidDataException("Не найден обычный каталог ZIP. Разделённые архивы и ZIP64 не поддерживаются.");
        }

        private void InstallRevision(DisplayThemeDescriptor descriptor, Dictionary<string, ZipArchiveEntry> entries,
            Dictionary<ZipArchiveEntry, uint> checksums, ThemeRecord before, CancellationToken token)
        {
            string id = descriptor.id;
            EnsureFolder(ThemePath(id, "revisions"));
            string revisionPath = ThemePath(id, "revisions", descriptor.revision);
            string pending = ThemePath(id, "revisions", "pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            try
            {
                foreach (var item in entries)
                {
                    token.ThrowIfCancellationRequested();
                    string extension = Path.GetExtension(item.Key).ToLowerInvariant();
                    byte[] data = ReadEntry(item.Value, SizeLimit(extension), checksums[item.Value]);
                    DisplayThemeExport export = descriptor.exports.FirstOrDefault(candidate => candidate.path == item.Key);
                    if (export == null) ValidateResource(extension, data);
                    else if (!HasDigest(data, export.sha256) || export.format == "MTH1" && !Word(data, 0, "MTH1"))
                        throw new InvalidDataException("Проверка содержимого файла экспорта для KD не пройдена.");
                    string path = Path.Combine(pending, item.Key.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        output.Write(data, 0, data.Length);
                    if (Directory.Exists(revisionPath) && !Matches(Path.Combine(revisionPath, item.Key.Replace('/', Path.DirectorySeparatorChar)), data.Length, Digest(data)))
                        throw new InvalidDataException("Сохранённая копия этой версии темы отличается от импортируемого пакета.");
                }
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(revisionPath)) Directory.Move(pending, revisionPath);
                Dictionary<string, SavedOption> values = before == null ? new Dictionary<string, SavedOption>(StringComparer.Ordinal) :
                    CompatibleValues(descriptor, before.State.values);
                SaveState(descriptor, values, before != null && before.Primary);
            }
            finally
            {
                if (Directory.Exists(pending)) Directory.Delete(pending, true);
            }
        }

        private DisplayThemeDescriptor ParseDescriptor(string contents, string revision)
        {
            DisplayThemeDescriptor descriptor;
            try { descriptor = json.Deserialize<DisplayThemeDescriptor>(contents); }
            catch (Exception error)
            {
                if (!Recoverable(error)) throw;
                throw new InvalidDataException("Не удалось разобрать описатель темы.", error);
            }
            Version version;
            if (descriptor == null || descriptor.schema != 1 || !ValidId(descriptor.id) || !ValidText(descriptor.name, 100) ||
                descriptor.version == null || !VersionText.IsMatch(descriptor.version) || !Version.TryParse(descriptor.version, out version) ||
                !ValidRelative(descriptor.preview) || !String.Equals(Path.GetExtension(descriptor.preview), ".html", StringComparison.OrdinalIgnoreCase) ||
                descriptor.settings == null || descriptor.settings.Length > 64 || descriptor.exports == null || descriptor.exports.Length > 8 ||
                descriptor.kdUnavailableReason != null && !ValidText(descriptor.kdUnavailableReason, 400))
                throw new InvalidDataException("Неверные поля описателя темы или неподдерживаемая версия описателя.");
            if (!ValidText(descriptor.description, 400)) descriptor.description = null;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (DisplayThemeField field in descriptor.settings)
                if (field == null || !ValidKey(field.key) || !keys.Add(field.key) || !ValidText(field.label, 120) ||
                    field.group != null && !ValidText(field.group, 64) || !ValidateField(field))
                    throw new InvalidDataException("Некорректная настройка или значение по умолчанию в описателе темы.");
            var formats = new HashSet<string>(StringComparer.Ordinal);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DisplayThemeExport export in descriptor.exports)
            {
                if (export == null || export.format == null || !FormatName.IsMatch(export.format) || !formats.Add(export.format) ||
                    !ValidRelative(export.path) || !paths.Add(export.path) || !IsExportExtension(Path.GetExtension(export.path).ToLowerInvariant()) ||
                    !ValidDigest(export.sha256 == null ? null : export.sha256.ToLowerInvariant()))
                    throw new InvalidDataException("Некорректное описание экспорта для KD.");
                export.sha256 = export.sha256.ToLowerInvariant();
            }
            descriptor.revision = revision;
            return descriptor;
        }

        private static bool ValidateField(DisplayThemeField field)
        {
            if (IsFileField(field))
            {
                int limit = field.type == "image" ? MaximumImageBytes : MaximumFontBytes;
                if (field.@default != null || field.extensions == null || field.extensions.Length == 0 || !field.maxBytes.HasValue ||
                    field.maxBytes.Value <= 0 || field.maxBytes.Value > limit) return false;
                var extensions = new HashSet<string>(StringComparer.Ordinal);
                string prefix = field.type + "/";
                foreach (string extension in field.extensions)
                {
                    string mime = Mime(extension);
                    if (mime == null || !mime.StartsWith(prefix, StringComparison.Ordinal) || !extensions.Add(extension)) return false;
                }
                return true;
            }
            if (field.type == "select")
            {
                if (field.options == null || field.options.Length == 0 || field.options.Length > 64) return false;
                var options = new HashSet<string>(StringComparer.Ordinal);
                foreach (DisplayThemeChoice option in field.options)
                    if (option == null || !ValidText(option.value, 100) || !ValidText(option.label, 120) || !options.Add(option.value)) return false;
            }
            if (field.type == "number" &&
                (!field.min.HasValue || !field.max.HasValue || !field.step.HasValue ||
                !Finite(field.min.Value) || !Finite(field.max.Value) || !Finite(field.step.Value) ||
                field.min.Value < -1000000000 || field.max.Value > 1000000000 || field.max.Value < field.min.Value ||
                field.step.Value < 0.000001 || field.step.Value > 1000000000))
                return false;
            object normalized;
            if (!TryValue(field, field.@default, out normalized)) return false;
            field.@default = normalized;
            return true;
        }

        private static bool TryValue(DisplayThemeField field, object input, out object normalized)
        {
            normalized = null;
            switch (field.type)
            {
                case "boolean":
                    if (!(input is bool)) return false;
                    normalized = input;
                    return true;
                case "select":
                    string option = input as string;
                    if (option == null || !field.options.Any(item => item.value == option)) return false;
                    normalized = option;
                    return true;
                case "color":
                    string color = input as string;
                    if (color == null || !Color.IsMatch(color)) return false;
                    normalized = color.ToLowerInvariant();
                    return true;
                case "number":
                    if (!(input is int || input is long || input is decimal || input is double || input is float)) return false;
                    double number = Convert.ToDouble(input, CultureInfo.InvariantCulture);
                    if (!Finite(number) || number < field.min.Value || number > field.max.Value) return false;
                    double steps = (number - field.min.Value) / field.step.Value;
                    if (Math.Abs(steps - Math.Round(steps)) > 0.000001) return false;
                    normalized = number;
                    return true;
                default: return false;
            }
        }

        private string AssetPath(string id, SavedAsset asset)
        {
            return ThemePath(id, "assets", asset.revision + Path.GetExtension(asset.name).ToLowerInvariant());
        }

        private string ThemePath(string id, params string[] parts)
        {
            CheckRoot();
            string path = Path.Combine(root, id);
            RequirePlain(path);
            foreach (string part in parts)
            {
                foreach (string segment in part.Split(Path.DirectorySeparatorChar))
                {
                    path = Path.Combine(path, segment);
                    RequirePlain(path);
                }
            }
            return path;
        }

        private void CheckRoot()
        {
            RequirePlain(dataRoot);
            RequirePlain(root);
        }

        private static void RequirePlain(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Недопустимая ссылка в пути темы экрана.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void EnsureFolder(string path)
        {
            RequirePlain(path);
            Directory.CreateDirectory(path);
            RequirePlain(path);
        }

        private static bool ValidId(string id) { return ValidKey(id) && !Builtins.Contains(id); }
        private static bool ValidKey(string key) { return key != null && Identifier.IsMatch(key); }
        private static bool ValidDigest(string value) { return value != null && Hash.IsMatch(value); }
        private static bool ValidText(string value, int length) { return !String.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(Char.IsControl); }
        private static bool ValidAssetName(string name) { return ValidText(name, 180) && name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0; }
        private static bool IsFileField(DisplayThemeField field) { return field.type == "font" || field.type == "image"; }
        private static bool IsExportExtension(string extension) { return extension == ".theme" || extension == ".mth"; }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        private static bool ValidRelative(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length <= 180 &&
                path.Split('/').All(part => Segment.IsMatch(part) && !part.EndsWith(".", StringComparison.Ordinal) && !ReservedSegment.IsMatch(part));
        }

        private static string Mime(string extension)
        {
            switch (extension)
            {
                case ".html": return "text/html";
                case ".css": return "text/css";
                case ".js": case ".mjs": return "text/javascript";
                case ".json": return "application/json";
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".ttf": return "font/ttf";
                case ".otf": return "font/otf";
                case ".woff": return "font/woff";
                case ".woff2": return "font/woff2";
                default: return null;
            }
        }

        private static int SizeLimit(string extension)
        {
            string mime = Mime(extension);
            if (IsExportExtension(extension)) return MaximumImageBytes;
            if (mime == null) return 0;
            if (mime.StartsWith("image/", StringComparison.Ordinal)) return MaximumImageBytes;
            if (mime.StartsWith("font/", StringComparison.Ordinal)) return MaximumFontBytes;
            return MaximumTextBytes;
        }

        private static Stream OpenBounded(string path, int maximum)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 0 && stream.Length <= maximum) return stream;
            stream.Dispose();
            throw new InvalidDataException("Недопустимый размер файла темы.");
        }

        private static string ReadTextFile(string path, int limit)
        {
            using (Stream input = OpenBounded(path, limit)) return Text(ReadExact(input, input.Length, limit));
        }

        private static string Text(byte[] data)
        {
            string text = Utf8.GetString(data).TrimStart('\ufeff');
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException("Текстовые ресурсы темы должны содержать UTF-8.");
            return text;
        }

        private static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint remainder = i;
                for (int bit = 0; bit < 8; bit++)
                    remainder = (remainder & 1) != 0 ? 0xEDB88320 ^ (remainder >> 1) : remainder >> 1;
                table[i] = remainder;
            }
            return table;
        }

        private static byte[] ReadEntry(ZipArchiveEntry entry, int limit, uint expected)
        {
            byte[] data;
            using (Stream stream = entry.Open()) data = ReadExact(stream, entry.Length, limit);
            uint crc = UInt32.MaxValue;
            foreach (byte value in data) crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8);
            if (~crc != expected) throw new InvalidDataException("Контрольная сумма файла пакета темы не совпала: " + entry.FullName);
            return data;
        }

        private static byte[] ReadExact(Stream stream, long length, int limit)
        {
            if (length <= 0 || length > limit) throw new InvalidDataException("Недопустимый размер файла темы.");
            var result = new byte[(int)length];
            int offset = 0;
            while (offset < result.Length)
            {
                int count = stream.Read(result, offset, result.Length - offset);
                if (count == 0) throw new InvalidDataException("Не удалось полностью прочитать файл темы.");
                offset += count;
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException("Файл темы превышает указанный размер.");
            return result;
        }

        private static string Digest(Stream input)
        {
            using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        private static string Digest(byte[] bytes)
        {
            using (var input = new MemoryStream(bytes, false)) return Digest(input);
        }

        private static bool HasDigest(byte[] bytes, string expected) { return Digest(bytes) == expected; }

        private static bool Matches(string path, int length, string digest)
        {
            RequirePlain(path);
            if (!File.Exists(path)) return false;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                return stream.Length == length && Digest(stream) == digest;
        }

        private static void ValidateResource(string extension, byte[] data)
        {
            string mime = Mime(extension);
            if (mime == null) throw new InvalidDataException("Неизвестный тип файла темы.");
            if (mime.StartsWith("image/", StringComparison.Ordinal))
            {
                if (!ValidateImage(extension, data)) throw new InvalidDataException("Повреждённое изображение, неверный формат или слишком большое разрешение.");
            }
            else if (mime.StartsWith("font/", StringComparison.Ordinal))
            {
                if (!ValidateFont(extension, data)) throw new InvalidDataException("Повреждённый шрифт или неверный формат.");
            }
            else Text(data);
        }

        private static bool ValidateImage(string extension, byte[] bytes)
        {
            long width, height;
            if (extension == ".png")
            {
                if (bytes.Length < 33 || Big32(bytes, 0) != 0x89504E47 || Big32(bytes, 4) != 0x0D0A1A0A || Big32(bytes, 8) != 13 || !Word(bytes, 12, "IHDR")) return false;
                width = Big32(bytes, 16); height = Big32(bytes, 20);
            }
            else if (extension == ".gif")
            {
                if (bytes.Length < 13 || !Word(bytes, 0, "GIF87a") && !Word(bytes, 0, "GIF89a")) return false;
                width = Little16(bytes, 6); height = Little16(bytes, 8);
            }
            else if (extension == ".webp")
            {
                if (!WebpSize(bytes, out width, out height)) return false;
            }
            else if (!JpegSize(bytes, out width, out height)) return false;
            return width > 0 && height > 0 && width <= 8192 && height <= 8192 && width * height <= 33554432;
        }

        private static bool WebpSize(byte[] data, out long width, out long height)
        {
            width = height = 0;
            if (data.Length < 25 || !Word(data, 0, "RIFF") || !Word(data, 8, "WEBP") ||
                (long)Little32(data, 4) + 8 != data.Length || (long)Little32(data, 16) + 20 > data.Length) return false;
            if (data.Length >= 30 && Word(data, 12, "VP8X") && Little32(data, 16) == 10)
            {
                width = Little24(data, 24) + 1; height = Little24(data, 27) + 1;
            }
            else if (Word(data, 12, "VP8L") && Little32(data, 16) >= 5 && data[20] == 0x2F)
            {
                uint layout = Little32(data, 21);
                width = (layout & 0x3fff) + 1; height = ((layout >> 14) & 0x3fff) + 1;
            }
            else if (data.Length >= 30 && Word(data, 12, "VP8 ") && Little32(data, 16) >= 10 &&
                data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
            {
                width = Little16(data, 26) & 0x3fff; height = Little16(data, 28) & 0x3fff;
            }
            return width != 0 && height != 0;
        }

        private static bool JpegSize(byte[] data, out long width, out long height)
        {
            width = height = 0;
            if (data.Length < 11 || data[0] != 0xFF || data[1] != 0xD8) return false;
            int offset = 2;
            while (offset + 2 < data.Length && data[offset++] == 0xFF)
            {
                while (offset < data.Length && data[offset] == 0xFF) offset++;
                if (offset >= data.Length) break;
                int marker = data[offset++];
                if (marker == 0xDA || marker == 0xD9 || offset + 2 > data.Length) break;
                int length = Big16(data, offset);
                if (length < 2 || offset + length > data.Length) break;
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    if (length < 8) break;
                    height = Big16(data, offset + 3); width = Big16(data, offset + 5);
                    return true;
                }
                offset += length;
            }
            return false;
        }

        private static bool ValidateFont(string extension, byte[] bytes)
        {
            if (extension == ".woff" || extension == ".woff2")
            {
                int minimum = extension == ".woff" ? 44 : 48;
                return bytes.Length >= minimum && Word(bytes, 0, extension == ".woff" ? "wOFF" : "wOF2") &&
                    Big32(bytes, 8) == bytes.Length && Big16(bytes, 12) > 0 && Big16(bytes, 12) <= 256 &&
                    Big32(bytes, 16) > 0 && Big32(bytes, 16) <= MaximumExpandedBytes;
            }
            if (bytes.Length < 12 ||
                Big32(bytes, 0) != 0x00010000 && !Word(bytes, 0, "true") && (extension != ".otf" || !Word(bytes, 0, "OTTO"))) return false;
            int count = Big16(bytes, 4), tableEnd = 12 + count * 16;
            if (count == 0 || count > 256 || tableEnd > bytes.Length) return false;
            for (int offset = 12; offset < tableEnd; offset += 16)
                if ((long)Big32(bytes, offset + 8) + Big32(bytes, offset + 12) > bytes.Length) return false;
            return true;
        }

        private static bool Word(byte[] bytes, int offset, string value)
        {
            if (offset + value.Length > bytes.Length) return false;
            for (int i = 0; i < value.Length; i++)
                if (bytes[offset + i] != value[i]) return false;
            return true;
        }

        private static int Big16(byte[] bytes, int i) { return bytes[i] << 8 | bytes[i + 1]; }
        private static uint Big32(byte[] bytes, int i) { return (uint)bytes[i] << 24 | (uint)bytes[i + 1] << 16 | (uint)bytes[i + 2] << 8 | bytes[i + 3]; }
        private static int Little16(byte[] bytes, int i) { return bytes[i] | bytes[i + 1] << 8; }
        private static int Little24(byte[] bytes, int i) { return Little16(bytes, i) | bytes[i + 2] << 16; }
        private static uint Little32(byte[] bytes, int i) { return (uint)Little24(bytes, i) | (uint)bytes[i + 3] << 24; }
    }
}
