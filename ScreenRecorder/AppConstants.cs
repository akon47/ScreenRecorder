using System;
using System.IO;

internal static class AppConstants
{
    public const string AppName = "ScreenRecorder";

    /// <summary>The name shown to the user (window title, notification-area icon).</summary>
    public const string AppDisplayName = "Screen Recorder";

    /// <summary>
    /// Where config files live. Default: %APPDATA%\ScreenRecorder. Portable mode: when a
    /// "portable" marker file sits next to the exe (the portable zip ships one), config is kept
    /// in a UserData folder next to the exe instead — falling back to %APPDATA% when that
    /// location is not writable (e.g. a stray marker inside Program Files).
    /// </summary>
    public static readonly string AppDataFolderPath = ResolveAppDataFolderPath();

    /// <summary>True for the portable copy (the "portable" marker sits next to the exe).</summary>
    public static bool IsPortable { get; private set; }

    /// <summary>This build's version (major.minor.patch; stamped at release).</summary>
    public static Version Version { get; } = ReadVersion();

    private static Version ReadVersion()
    {
        Version v = typeof(AppConstants).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    private static string ResolveAppDataFolderPath()
    {
        try
        {
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable")))
            {

                string portableFolder = Path.Combine(AppContext.BaseDirectory, "UserData");
                Directory.CreateDirectory(portableFolder);

                string writeProbe = Path.Combine(portableFolder, ".writable");
                File.WriteAllText(writeProbe, string.Empty);
                File.Delete(writeProbe);

                IsPortable = true;
                return portableFolder;
            }
        }
        catch { }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
    }
}
