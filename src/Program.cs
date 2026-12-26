using System;
using System.Threading;

namespace DesktopVideoWallpaper
{
    internal static class Program
    {
        private const string MutexName = @"Local\DesktopVideoWallpaper.SingleInstance";
        private const string ShowEventName = @"Local\DesktopVideoWallpaper.ShowSettings";

        [STAThread]
        private static void Main()
        {
            try
            {
                Log.Write("进程启动，pid=" + System.Diagnostics.Process.GetCurrentProcess().Id +
                          "，exe=" + AppSettings.ExePath);
            }
            catch
            {
            }

            try
            {
                Run();
            }
            catch (Exception ex)
            {
                Log.Write("启动失败：" + ex);
                throw;
            }
        }

        private static void Run()
        {
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
            }
            catch
            {
                // 托盘菜单样式优化失败不影响功能
            }

            // 覆盖更新后旧实例可能还在跑，先结束它，避免双击只是唤起旧窗口。
            KillOtherInstances();

            Mutex mutex = AcquireMutex();
            if (mutex == null)
            {
                Log.Write("已有实例在运行，通知它打开设置窗口");
                SignalExistingInstance();
                return;
            }

            using (mutex)
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            {
                var app = new WallpaperApp(showEvent);
                app.Run();
            }
        }

        private static Mutex AcquireMutex()
        {
            for (int i = 0; i < 20; i++)
            {
                bool createdNew;
                var mutex = new Mutex(true, MutexName, out createdNew);
                if (createdNew)
                {
                    return mutex;
                }

                mutex.Dispose();
                Thread.Sleep(150);
            }

            return null;
        }

        private static void KillOtherInstances()
        {
            try
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(AppSettings.ExePath);
                string selfPath = System.IO.Path.GetFullPath(AppSettings.ExePath);
                int currentId = System.Diagnostics.Process.GetCurrentProcess().Id;

                foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
                {
                    if (process.Id == currentId)
                    {
                        continue;
                    }

                    // 同一个 exe 的另一个实例交给单实例逻辑处理（打开设置窗口）；
                    // 但如果磁盘上的 exe 比正在运行的进程更新（覆盖升级过），说明跑的是旧版本，结束它。
                    string otherPath = null;
                    try
                    {
                        otherPath = process.MainModule != null ? process.MainModule.FileName : null;
                    }
                    catch
                    {
                    }

                    if (otherPath != null &&
                        string.Equals(System.IO.Path.GetFullPath(otherPath), selfPath, StringComparison.OrdinalIgnoreCase) &&
                        !selfFileIsNewerThan(process))
                    {
                        continue;
                    }

                    try
                    {
                        Log.Write("结束旧版本实例 pid=" + process.Id + " path=" + otherPath);
                        process.Kill();
                        process.WaitForExit(3000);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("结束旧实例失败：" + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("枚举旧实例失败：" + ex.Message);
            }
        }

        /// <summary>当前磁盘上的 exe 是否比某个运行中的进程更新（即那个进程跑的是旧文件）。</summary>
        private static bool selfFileIsNewerThan(System.Diagnostics.Process process)
        {
            try
            {
                DateTime fileTime = System.IO.File.GetLastWriteTime(System.IO.Path.GetFullPath(AppSettings.ExePath));
                return fileTime > process.StartTime.AddSeconds(2);
            }
            catch
            {
                return false;
            }
        }

        private static void SignalExistingInstance()
        {
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    using (var handle = EventWaitHandle.OpenExisting(ShowEventName))
                    {
                        handle.Set();
                        return;
                    }
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    Thread.Sleep(150);
                }
                catch (Exception)
                {
                    return;
                }
            }
        }
    }
}
