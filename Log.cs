using System;
using System.IO;
using System.Text;

namespace RedBeastTool.Wpf
{
    /// <summary>轻量文件日志：写入 exe 目录 logs\yyyy-MM-dd.log。</summary>
    public static class Log
    {
        static readonly object _lock = new();
        public static string Dir { get; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

        public static void Info(string msg) => Write("INFO", msg);
        public static void Warn(string msg) => Write("WARN", msg);
        public static void Error(string msg, Exception ex = null)
        {
            if (ex == null) { Write("ERR ", msg); return; }
            var sb = new StringBuilder(msg + " | " + ex.GetType().Name + ": " + ex.Message + "\r\n      " + ex.StackTrace);
            for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                sb.Append("\r\n  INNER → ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
            Write("ERR ", sb.ToString());
        }

        static void Write(string level, string msg)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
                lock (_lock)
                    File.AppendAllText(Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd}.log"),
                        line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
