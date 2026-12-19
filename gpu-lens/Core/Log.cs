using System;
using System.Collections.Generic;
using System.IO;

namespace GpuLens.Core
{
    /// <summary>Plain-text logs in %LocalAppData%\GpuLens. Never throws.</summary>
    public static class Log
    {
        static readonly object Gate = new();
        static readonly Dictionary<string, DateTime> LastWarning = new();

        public static void Write(string fileName, string text)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    File.AppendAllText(Path.Combine(AppSettings.Folder, fileName),
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Records a problem in gpulens.log, at most once every 10 minutes per key.</summary>
        public static void Warn(string key, Exception ex) => Warn(key, $"{key}: {ex.GetType().Name}: {ex.Message}");

        public static void Warn(string key, string text)
        {
            lock (Gate)
            {
                if (LastWarning.TryGetValue(key, out DateTime last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(10)) return;
                LastWarning[key] = DateTime.UtcNow;
            }
            Write("gpulens.log", text);
        }
    }
}
