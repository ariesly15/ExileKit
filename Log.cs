using System;
using System.IO;
using System.Text;

namespace ExileKit
{
    /// <summary>轻量文件日志：写入 exe 目录 logs\yyyy-MM-dd.log。</summary>
    public static class Log
    {
        static readonly object _lock = new();

        /// <summary>单文件上限：超过就归档成 .1，避免日志无限增长。</summary>
        const long MaxFileBytes = 5L * 1024 * 1024;

        static bool _dirReady;
        static bool _fallbackWarned;

        public static string Dir { get; private set; } =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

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
                EnsureDir();
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
                var path = Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd}.log");
                lock (_lock)
                {
                    Rotate(path);
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        /// <summary>目录只建一次；exe 同级不可写（装到 Program Files）时降级到 %TEMP%，
        /// 否则日志整份静默丢失、事后无从排查。</summary>
        static void EnsureDir()
        {
            if (_dirReady) return;
            try
            {
                Directory.CreateDirectory(Dir);
                _dirReady = true;
                return;
            }
            catch { }

            Dir = Path.Combine(Path.GetTempPath(), "ExileKit", "logs");
            try { Directory.CreateDirectory(Dir); } catch { }
            _dirReady = true;   // 先置位：下面这条 Warn 会再次进 Write，不能再触发一次降级
            if (_fallbackWarned) return;
            _fallbackWarned = true;
            Write("WARN", "日志目录不可写，已降级到 " + Dir);
        }

        static void Rotate(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < MaxFileBytes) return;
            var archived = path + ".1";
            if (File.Exists(archived)) File.Delete(archived);
            File.Move(path, archived);
        }
    }
}
