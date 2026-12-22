using System;
using System.Globalization;
using System.IO;
using System.Text;
using ScreenRecorder.Encoder;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// The app's diagnostic log: a small text file next to the settings. A few lines per
    /// recording (what it was recorded with, what went wrong, how it ended) and per update
    /// check — enough to answer "why is there no sound in my recording" after the fact.
    /// It never grows without bound: past <see cref="MaxBytes"/> the file becomes the
    /// ".old" file (replacing the previous one) and a new one is started. Writing never
    /// throws; a log that cannot be written is simply not written. Thread-safe.
    /// Logs get attached to public bug reports, so the user's own folder — which is the
    /// account name — is written as "~" wherever it turns up (an error message quoting a path).
    /// </summary>
    public sealed class FileLog : IEngineLog
    {
        public const string FileName = "ScreenRecorder.log";
        public const string OldFileName = "ScreenRecorder.old.log";

        /// <summary>Size at which the file is set aside.</summary>
        public const long DefaultMaxBytes = 512 * 1024;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly object _lock = new object();
        private readonly string _path;
        private readonly string _oldPath;
        private readonly string _home;
        private readonly Func<DateTime> _now;

        public long MaxBytes { get; }

        public string FilePath => _path;

        /// <param name="homeFolder">The user's folder, kept out of the log; null = this user's profile folder.</param>
        public FileLog(string folder, long maxBytes = DefaultMaxBytes, Func<DateTime> now = null, string homeFolder = null)
        {
            _path = Path.Combine(folder ?? string.Empty, FileName);
            _oldPath = Path.Combine(folder ?? string.Empty, OldFileName);
            _home = (homeFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\', '/');
            _now = now ?? (() => DateTime.Now);
            MaxBytes = Math.Max(1, maxBytes);
        }

        public void Write(string message, Exception error = null)
        {
            string line = Format(_now(), message, error);
            if (_home.Length > 3)
                line = line.Replace(_home, "~", StringComparison.OrdinalIgnoreCase);

            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));

                    var file = new FileInfo(_path);
                    if (file.Exists && file.Length >= MaxBytes)
                        File.Move(_path, _oldPath, overwrite: true);

                    File.AppendAllText(_path, line, Utf8NoBom);
                }
                catch
                {
                    // Read-only folder, disk full, file open elsewhere: there is no log then.
                }
            }
        }

        /// <summary>
        /// One line: local time, the message, and for an error its type and message (the
        /// innermost one too, when it differs — that is usually the real cause).
        /// </summary>
        internal static string Format(DateTime time, string message, Exception error)
        {
            var line = new StringBuilder(160);
            line.Append(time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            line.Append("  ");
            line.Append(OneLine(message));

            if (error != null)
            {
                line.Append("  | ").Append(error.GetType().Name).Append(": ").Append(OneLine(error.Message));

                Exception root = error.GetBaseException();
                if (!ReferenceEquals(root, error))
                    line.Append("  <- ").Append(root.GetType().Name).Append(": ").Append(OneLine(root.Message));
            }

            line.Append("\r\n");
            return line.ToString();
        }

        private static string OneLine(string text)
            => string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
