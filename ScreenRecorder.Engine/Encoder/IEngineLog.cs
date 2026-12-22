using System;

namespace ScreenRecorder.Encoder
{
    /// <summary>
    /// Receives the engine's notes on things that otherwise leave no trace: which encoder a
    /// recording ended up with and why, an audio device that could not be opened, why a
    /// recording was cut short, how many frames were dropped. The engine contains its failures
    /// (a recording goes on, or ends with a finalized file) — which is right for the user and
    /// leaves nothing to look at afterwards unless it is written down somewhere.
    /// A few lines per recording; never per frame. May be called from any thread.
    /// </summary>
    public interface IEngineLog
    {
        void Write(string message, Exception error = null);
    }

    public static class EngineLogExtensions
    {
        /// <summary>Writes a note; no log, or a log that fails, is not the engine's problem.</summary>
        public static void Note(this IEngineLog log, string message, Exception error = null)
        {
            if (log == null)
                return;

            try { log.Write(message, error); } catch { }
        }
    }
}
