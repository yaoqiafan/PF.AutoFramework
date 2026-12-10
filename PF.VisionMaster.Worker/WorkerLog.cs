using System.Text;

namespace PF.VisionMaster.Worker
{
    /// <summary>
    /// worker 日志：<c>D:\PF_Logs\Vision\VisionMasterWorker\yyyyMMdd_HH.log</c>，按小时滚动，保留 30 天。
    /// 不写 exe 所在目录（装在 Program Files 下没有写权限）。
    /// </summary>
    internal static class WorkerLog
    {
        private const string Directory_ = @"D:\PF_Logs\Vision\VisionMasterWorker";
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static bool EchoToConsole { get; set; } = true;

        public static void Info(string message) => Write("INFO", message);

        public static void Warn(string message) => Write("WARN", message);

        public static void Error(string message) => Write("ERROR", message);

        private static void Write(string level, string message)
        {
            var now = DateTime.Now;
            string line = $"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [pid {Pid}] {message}";
            if (EchoToConsole)
            {
                try { Console.WriteLine(line); } catch { }
            }
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Directory_);
                    File.AppendAllText(Path.Combine(Directory_, $"{now:yyyyMMdd_HH}.log"), line + Environment.NewLine, Utf8);
                }
                catch
                {
                    // 日志写不进去不致命
                }
            }
        }

        /// <summary>删除 30 天前的日志。</summary>
        public static void Cleanup()
        {
            try
            {
                if (!Directory.Exists(Directory_)) return;
                var cutoff = DateTime.Now.AddDays(-30);
                foreach (var f in Directory.GetFiles(Directory_, "*.log"))
                {
                    try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        private static readonly int Pid = System.Diagnostics.Process.GetCurrentProcess().Id;
    }
}
