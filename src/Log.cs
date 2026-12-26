using System;
using System.IO;
using System.Text;

namespace DesktopVideoWallpaper
{
    internal static class Log
    {
        private static readonly object Sync = new object();
        private static bool _disabled;

        public static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wallpaper.log"); }
        }

        public static void Write(string message)
        {
            if (_disabled)
            {
                return;
            }

            try
            {
                lock (Sync)
                {
                    var file = new FileInfo(FilePath);
                    if (file.Exists && file.Length > 512 * 1024)
                    {
                        file.Delete();
                    }

                    File.AppendAllText(
                        FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine,
                        Encoding.UTF8);
                }
            }
            catch
            {
                _disabled = true;
            }
        }
    }
}
