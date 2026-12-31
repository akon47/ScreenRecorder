using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// Loads and saves <see cref="AppSettings"/> as <c>settings.json</c> in the app-data folder.
    /// Saving is automatic: any change to the settings schedules one write a moment later
    /// (rapid changes collapse into a single write), and the write is atomic — a temp file
    /// replaces the real one — so a crash mid-write cannot corrupt the settings.
    /// On first run after an upgrade from a version that used the old XML files, those are
    /// imported once (<see cref="LegacySettingsImporter"/>).
    /// </summary>
    public sealed class SettingsStore : IDisposable
    {
        public const string FileName = "settings.json";

        private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() },
        };

        private readonly object _sync = new object();
        private readonly string _filePath;
        private readonly Timer _saveTimer;
        private readonly bool _keepFile;
        private bool _dirty;
        private bool _disposed;

        public AppSettings Settings { get; }

        /// <summary>Full path of the settings file.</summary>
        public string FilePath => _filePath;

        /// <summary>Opens (or creates) the settings in <paramref name="directory"/>.</summary>
        public SettingsStore(string directory)
        {
            _filePath = Path.Combine(directory, FileName);
            Settings = LoadOrImport(directory, _filePath, out bool needsSave, out _keepFile);

            _saveTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            Settings.PropertyChanged += OnSettingsChanged;

            if (needsSave)
                RequestSave();
        }

        /// <param name="keepFile">
        /// The file is there but could not be read: this session runs with defaults, and must
        /// not write them over settings that are perfectly fine.
        /// </param>
        private static AppSettings LoadOrImport(string directory, string filePath, out bool needsSave, out bool keepFile)
        {
            needsSave = false;
            keepFile = false;

            if (File.Exists(filePath))
            {
                if (!TryRead(filePath, out string json))
                {
                    keepFile = true;
                    return new AppSettings();
                }

                try
                {
                    return Deserialize(json);
                }
                catch
                {
                    // Not valid (hand-edited, truncated...): keep it for inspection, start fresh.
                    try { File.Copy(filePath, filePath + ".invalid", true); } catch { }
                    needsSave = true;
                    return new AppSettings();
                }
            }

            needsSave = true;
            for (int attempt = 1; ; attempt++)
            {
                AppSettings imported = LegacySettingsImporter.TryImport(directory, out bool inUse);
                if (imported != null || !inUse)
                    return imported ?? new AppSettings();

                if (attempt == ReadAttempts)
                {
                    // Import them next time: once there is a settings file, nobody looks again.
                    keepFile = true;
                    return new AppSettings();
                }

                Thread.Sleep(ReadRetryDelay);
            }
        }

        private const int ReadAttempts = 8;
        private const int ReadRetryDelay = 200;

        /// <summary>
        /// Reads the file even while another program (a backup, a sync client, a virus scanner)
        /// has it open, waiting a moment for one that lets nobody else in.
        /// </summary>
        private static bool TryRead(string filePath, out string text)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    text = reader.ReadToEnd();
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (attempt == ReadAttempts)
                    {
                        text = null;
                        return false;
                    }

                    Thread.Sleep(ReadRetryDelay);
                }
            }
        }

        /// <summary>Settings as JSON text.</summary>
        public static string Serialize(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);

        /// <summary>Settings from JSON text (validated; throws on malformed JSON).</summary>
        public static AppSettings Deserialize(string json)
        {
            AppSettings settings;
            try
            {
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch (JsonException)
            {
                settings = DeserializeWhatIsValid(json);
            }

            settings.FrameRate = SettingsMigration.MigrateFrameRate(settings.Version, settings.FrameRate);
            settings.Validate();
            return settings;
        }

        /// <summary>
        /// Leaves out the values this build cannot read (a typing error, a choice only a newer
        /// version knows) instead of giving up all the others with them. Still throws when the
        /// text is not JSON at all.
        /// </summary>
        private static AppSettings DeserializeWhatIsValid(string json)
        {
            var documentOptions = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            JsonNode node;
            try
            {
                node = JsonNode.Parse(json, null, documentOptions);
            }
            catch (JsonException ex)
            {
                throw new JsonException(ex.Message, ex);
            }

            if (!(node is JsonObject root))
                throw new JsonException("Settings must be a JSON object.");

            RemoveInvalid(root, value => value);
            return root.Deserialize<AppSettings>(JsonOptions) ?? new AppSettings();
        }

        /// <param name="wrap">Puts an object with a single member where it belongs in the file.</param>
        private static void RemoveInvalid(JsonObject parent, Func<JsonObject, JsonObject> wrap)
        {
            foreach (string name in parent.Select(member => member.Key).ToArray())
            {
                if (IsValid(wrap(new JsonObject { [name] = parent[name]?.DeepClone() })))
                    continue;

                // One bad shortcut does not cost the others either.
                if (parent.Parent == null && parent[name] is JsonObject group)
                    RemoveInvalid(group, member => new JsonObject { [name] = member });
                else
                    parent.Remove(name);
            }
        }

        private static bool IsValid(JsonObject settings)
        {
            try
            {
                settings.Deserialize<AppSettings>(JsonOptions);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) => RequestSave();

        /// <summary>Schedules a save shortly from now (restarting the delay if one is pending).</summary>
        public void RequestSave()
        {
            lock (_sync)
            {
                if (_disposed || _keepFile)
                    return;

                _dirty = true;
                _saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>
        /// Runs <paramref name="update"/> on the settings while no save is reading them, then
        /// schedules a save. For changes to non-observable parts such as the shortcut table.
        /// </summary>
        public void Update(Action<AppSettings> update)
        {
            lock (_sync)
            {
                update(Settings);
            }

            RequestSave();
        }

        /// <summary>Writes pending changes now.</summary>
        public void Flush()
        {
            lock (_sync)
            {
                if (!_dirty)
                    return;

                try
                {
                    Save(_filePath, Settings);
                    _dirty = false;
                }
                catch
                {
                    // Disk full / folder not writable: keep running with in-memory settings and
                    // retry on the next change.
                }
            }
        }

        /// <summary>Writes <paramref name="settings"/> to <paramref name="filePath"/> atomically.</summary>
        public static void Save(string filePath, AppSettings settings)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            Directory.CreateDirectory(directory);

            string temp = filePath + ".tmp";
            File.WriteAllText(temp, Serialize(settings));
            File.Move(temp, filePath, overwrite: true);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;
                _disposed = true;
            }

            Settings.PropertyChanged -= OnSettingsChanged;
            _saveTimer.Dispose();
            Flush();
        }
    }
}
