using System;
using Kettle;

namespace UnityEngine
{
    public enum LogType { Error, Assert, Warning, Log, Exception }

    public static class Debug
    {
        public static bool isDebugBuild => true;
        public static ILogger unityLogger { get; } = new Logger();
        public static void Log(object message) => Kettle.Log.Info(Str(message));
        public static void Log(object message, Object context) => Kettle.Log.Info(Str(message));
        public static void LogFormat(string format, params object[] args) => Kettle.Log.Info(string.Format(format, args));
        public static void LogFormat(Object context, string format, params object[] args) => Kettle.Log.Info(string.Format(format, args));
        public static void LogWarning(object message) => Kettle.Log.Warn(Str(message));
        public static void LogWarning(object message, Object context) => Kettle.Log.Warn(Str(message));
        public static void LogWarningFormat(string format, params object[] args) => Kettle.Log.Warn(string.Format(format, args));
        public static void LogWarningFormat(Object context, string format, params object[] args) => Kettle.Log.Warn(string.Format(format, args));
        public static void LogError(object message) => Kettle.Log.Error(Str(message));
        public static void LogError(object message, Object context) => Kettle.Log.Error(Str(message));
        public static void LogErrorFormat(string format, params object[] args) => Kettle.Log.Error(string.Format(format, args));
        public static void LogErrorFormat(Object context, string format, params object[] args) => Kettle.Log.Error(string.Format(format, args));
        public static void LogException(Exception e) => Kettle.Log.Exception(e);
        public static void LogException(Exception e, Object context) => Kettle.Log.Exception(e);
        public static void Assert(bool condition) { if (!condition) Kettle.Log.Error("Assertion failed"); }
        public static void Assert(bool condition, object message) { if (!condition) Kettle.Log.Error("Assertion failed: " + Str(message)); }
        public static void Assert(bool condition, string message) { if (!condition) Kettle.Log.Error("Assertion failed: " + message); }
        public static void Assert(bool condition, object message, Object context) { if (!condition) Kettle.Log.Error("Assertion failed: " + Str(message)); }
        public static void DrawLine(Vector3 start, Vector3 end) => Gizmos.DebugLine(start, end, Color.white, 0);
        public static void DrawLine(Vector3 start, Vector3 end, Color color) => Gizmos.DebugLine(start, end, color, 0);
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration) => Gizmos.DebugLine(start, end, color, duration);
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration, bool depthTest) => Gizmos.DebugLine(start, end, color, duration);
        public static void DrawRay(Vector3 start, Vector3 dir) => Gizmos.DebugLine(start, start + dir, Color.white, 0);
        public static void DrawRay(Vector3 start, Vector3 dir, Color color) => Gizmos.DebugLine(start, start + dir, color, 0);
        public static void DrawRay(Vector3 start, Vector3 dir, Color color, float duration) => Gizmos.DebugLine(start, start + dir, color, duration);
        public static void DrawRay(Vector3 start, Vector3 dir, Color color, float duration, bool depthTest) => Gizmos.DebugLine(start, start + dir, color, duration);
        public static void Break() { }
        static string Str(object o) => o == null ? "Null" : o.ToString();
    }

    public interface ILogHandler { void LogFormat(LogType logType, Object context, string format, params object[] args); void LogException(Exception exception, Object context); }
    public interface ILogger : ILogHandler
    {
        bool logEnabled { get; set; }
        LogType filterLogType { get; set; }
        void Log(object message);
        void Log(LogType logType, object message);
    }
    public class Logger : ILogger
    {
        public bool logEnabled { get; set; } = true;
        public LogType filterLogType { get; set; } = LogType.Log;
        public void Log(object message) { if (logEnabled) Debug.Log(message); }
        public void Log(LogType logType, object message)
        {
            if (!logEnabled) return;
            if (logType == LogType.Warning) Debug.LogWarning(message); else if (logType == LogType.Error || logType == LogType.Exception) Debug.LogError(message); else Debug.Log(message);
        }
        public void LogFormat(LogType logType, Object context, string format, params object[] args) => Log(logType, string.Format(format, args));
        public void LogException(Exception exception, Object context) => Debug.LogException(exception);
    }
}
