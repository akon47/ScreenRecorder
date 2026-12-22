using System;
using System.Collections.Generic;
using ScreenRecorder.Encoder;

namespace ScreenRecorder.Tests.Support
{
    /// <summary>An engine log that keeps what it is told.</summary>
    internal sealed class ListLog : IEngineLog
    {
        private readonly List<(string Message, Exception Error)> _notes = new List<(string, Exception)>();

        public void Write(string message, Exception error = null)
        {
            lock (_notes)
                _notes.Add((message, error));
        }

        public (string Message, Exception Error)[] Notes
        {
            get { lock (_notes) return _notes.ToArray(); }
        }
    }
}
