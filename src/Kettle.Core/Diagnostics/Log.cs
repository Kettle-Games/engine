using System;
using System.Collections.Generic;
using System.IO;

namespace Kettle
{
    public enum LogLevel { Info, Warning, Error }

    /// <summary>Engine log: console + logs/latest.log. Thread-safe. "not yet:" lines mark unimplemented API, once each.</summary>
    public static class Log
    {
        static readonly object gate = new object();
        static StreamWriter file;
        static readonly HashSet<string> notYetSeen = new HashSet<string>();
        public static bool Echo = true;
        public static event Action<LogLevel, string> Logged;

        public static void Open(string directory)
        {
            Directory.CreateDirectory(directory);
            lock (gate)
            {
                file?.Dispose();
                // A second engine process (e.g. a network client next to the host) writes latest-2.log, latest-3.log, ...
                file = null;
                for (int n = 1; file == null; n++)
                {
                    try { file = new StreamWriter(Path.Combine(directory, n == 1 ? "latest.log" : $"latest-{n}.log"), false) { AutoFlush = true }; }
                    catch (IOException) when (n < 8) { }
                }
            }
        }

        public static void Info(string message) => Write(LogLevel.Info, message);
        public static void Warn(string message) => Write(LogLevel.Warning, message);
        public static void Error(string message) => Write(LogLevel.Error, message);
        public static void Exception(Exception e, string context = null) => Write(LogLevel.Error, (context != null ? context + ": " : "") + e);

        /// <summary>Logs "not yet: what" the first time only.</summary>
        public static void NotYet(string what)
        {
            lock (gate) { if (!notYetSeen.Add(what)) return; }
            Write(LogLevel.Warning, "not yet: " + what);
        }

        public static IReadOnlyCollection<string> NotYetList { get { lock (gate) return new List<string>(notYetSeen); } }

        public static void Write(LogLevel level, string message)
        {
            string prefix = level == LogLevel.Error ? "[E] " : level == LogLevel.Warning ? "[W] " : "";
            string line = prefix + message;
            lock (gate)
            {
                file?.WriteLine(line);
                if (Echo) (level == LogLevel.Error ? Console.Error : Console.Out).WriteLine(line);
            }
            Logged?.Invoke(level, message);
        }
    }
}
