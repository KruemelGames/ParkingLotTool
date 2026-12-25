using System;
namespace UnityEngine
{
    public class Object
    {
        public string name { get; set; }
        public static bool operator ==(Object a, Object b) => ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !ReferenceEquals(a, b);
        public override bool Equals(object o) => ReferenceEquals(this, o);
        public override int GetHashCode() => 0;
    }
    public enum LogType { Error, Assert, Warning, Log, Exception }
    public interface ILogHandler { void LogFormat(LogType logType, Object context, string format, params object[] args); void LogException(Exception exception, Object context); }
    public interface ILogger : ILogHandler { ILogHandler logHandler { get; set; } void LogFormat(LogType logType, string format, params object[] args); }
    public sealed class StilleAusgabe : ILogHandler { public void LogFormat(LogType t, Object c, string f, params object[] a) { } public void LogException(Exception e, Object c) { } }
    public class Logger : ILogger
    {
        public ILogHandler logHandler { get; set; } = new StilleAusgabe();
        public void LogFormat(LogType t, string f, params object[] a) => logHandler.LogFormat(t, null, f, a);
        public void LogFormat(LogType t, Object c, string f, params object[] a) => logHandler.LogFormat(t, c, f, a);
        public void LogException(Exception e, Object c) => logHandler.LogException(e, c);
    }
    public static class Debug { public static ILogger unityLogger { get; } = new Logger(); }
    public static class Application { public static string persistentDataPath { get; set; } }
}
