using System;
using System.IO;
using BepInEx.Logging;

namespace PolyBridgeCoop.Diagnostics
{
    /// <summary>
    /// Writes to the BepInEx log and to BepInEx/coop-&lt;player&gt;.log with millisecond timestamps,
    /// so the two players' logs can be lined up. The previous session is kept as .prev.log.
    /// </summary>
    public static class CoopLog
    {
        private static ManualLogSource _source;
        private static StreamWriter _file;
        private static Func<bool> _verbose = () => false;
        private static readonly object Lock = new object();

        public static string FilePath { get; private set; }

        public static void Init(ManualLogSource source, string directory, string playerName, Func<bool> verbose)
        {
            _source = source;
            _verbose = verbose;
            try
            {
                var safe = string.Join("_", (playerName ?? "player").Split(Path.GetInvalidFileNameChars()));
                FilePath = Path.Combine(directory, "coop-" + safe + ".log");
                var previous = Path.Combine(directory, "coop-" + safe + ".prev.log");
                if (File.Exists(FilePath))
                {
                    if (File.Exists(previous))
                    {
                        File.Delete(previous);
                    }
                    File.Move(FilePath, previous);
                }
                _file = new StreamWriter(FilePath, false) { AutoFlush = true };
            }
            catch (Exception e)
            {
                source.LogWarning("Coop log file unavailable: " + e.Message);
            }
        }

        public static bool Verbose => _verbose();

        /// <summary>Only written when Debug.Verbose is on.</summary>
        public static void Debug(string message)
        {
            if (Verbose)
            {
                Write("DEBUG", message);
            }
        }

        public static void Info(string message) => Write("INFO ", message);

        public static void Warn(string message) => Write("WARN ", message);

        public static void Error(string message) => Write("ERROR", message);

        public static void Error(Exception e) => Write("ERROR", e.ToString());

        private static void Write(string level, string message)
        {
            switch (level)
            {
                case "WARN ": _source?.LogWarning(message); break;
                case "ERROR": _source?.LogError(message); break;
                case "DEBUG": _source?.LogDebug(message); break;
                default: _source?.LogInfo(message); break;
            }
            lock (Lock)
            {
                try
                {
                    _file?.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " " + message);
                }
                catch
                {
                    // Logging must never break the game.
                }
            }
        }
    }
}
