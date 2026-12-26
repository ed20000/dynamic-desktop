using System;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopVideoWallpaper
{
    /// <summary>桌面壁纸层信息：宿主窗口 + 插入位置。</summary>
    internal sealed class DesktopHostInfo
    {
        public IntPtr Host;
        public IntPtr InsertAfter; // 0 表示放到宿主子窗口最底层
        public bool UseLayered;    // Win11 新布局必须用分层子窗口
        public string Layout;
    }

    /// <summary>
    /// 兼容两种桌面布局：
    ///   Win11 新布局：SHELLDLL_DefView 直接挂在 Progman 下 → 挂到 Progman，插在图标层正下方；
    ///   Win10 旧布局：SHELLDLL_DefView 在一个 WorkerW 里 → 挂到它后面那个空 WorkerW。
    /// </summary>
    internal static class DesktopHost
    {
        public static DesktopHostInfo ResolveHost()
        {
            IntPtr progman = NativeMethods.FindWindow("Progman", null);
            if (progman == IntPtr.Zero)
            {
                Log.Write("找不到 Progman");
                return null;
            }

            IntPtr defView;
            IntPtr defViewParent;
            FindDefView(progman, out defView, out defViewParent);

            Log.Write("桌面布局：Progman=" + Hex(progman) +
                      " DefView=" + Hex(defView) +
                      " DefView父窗口=" + Hex(defViewParent) +
                      (defViewParent != IntPtr.Zero ? "(" + ClassName(defViewParent) + ")" : ""));

            // Win11 新布局：图标层直接是 Progman 的子窗口
            if (defView != IntPtr.Zero && defViewParent == progman)
            {
                // 有的系统版本里，背景是由 Progman 下的 WorkerW 绘制的；
                // 没有这个 WorkerW 时 DefView 会自己画背景，把壁纸窗口整片盖住。
                // 先请 Explorer 生成一个（0x052C），再重新定位图标层。
                SpawnWallpaperWorker(progman);
                IntPtr newDefView;
                IntPtr newParent;
                FindDefView(progman, out newDefView, out newParent);
                if (newDefView != IntPtr.Zero && newParent == progman)
                {
                    defView = newDefView;
                }

                Log.Write("Win11 分支：Progman 下的 WorkerW=" +
                          Hex(NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null)));

                return new DesktopHostInfo
                {
                    Host = progman,
                    InsertAfter = defView,
                    UseLayered = true,
                    Layout = "Win11（Progman + 分层子窗口）"
                };
            }

            // 旧布局（Win10）：需要请 Explorer 生成放壁纸的 WorkerW
            SpawnWallpaperWorker(progman);
            FindDefView(progman, out defView, out defViewParent);
            Log.Write("生成 WorkerW 后：DefView=" + Hex(defView) +
                      " 父窗口=" + Hex(defViewParent) +
                      (defViewParent != IntPtr.Zero ? "(" + ClassName(defViewParent) + ")" : ""));

            if (defView != IntPtr.Zero && defViewParent == progman)
            {
                return new DesktopHostInfo
                {
                    Host = progman,
                    InsertAfter = defView,
                    UseLayered = true,
                    Layout = "Progman + 分层子窗口"
                };
            }

            // 经典布局：图标层在某个 WorkerW 里，用紧挨着它后面的空 WorkerW
            if (defView != IntPtr.Zero && defViewParent != IntPtr.Zero &&
                ClassName(defViewParent) == "WorkerW")
            {
                IntPtr wallpaperWorker = NativeMethods.FindWindowEx(IntPtr.Zero, defViewParent, "WorkerW", null);
                if (wallpaperWorker != IntPtr.Zero && wallpaperWorker != defViewParent)
                {
                    return new DesktopHostInfo
                    {
                        Host = wallpaperWorker,
                        InsertAfter = IntPtr.Zero,
                        UseLayered = false,
                        Layout = "Win10（WorkerW）"
                    };
                }
            }

            // 兜底：任意可见的全屏 WorkerW
            IntPtr fallbackWorker = FindVisibleWorker(defViewParent);
            if (fallbackWorker != IntPtr.Zero)
            {
                return new DesktopHostInfo
                {
                    Host = fallbackWorker,
                    InsertAfter = IntPtr.Zero,
                    UseLayered = false,
                    Layout = "WorkerW 兜底"
                };
            }

            // 最后兜底：仍然挂 Progman（不保证可见）
            return new DesktopHostInfo
            {
                Host = progman,
                InsertAfter = defView,
                UseLayered = true,
                Layout = "Progman 兜底"
            };
        }

        private static void SpawnWallpaperWorker(IntPtr progman)
        {
            IntPtr result;
            NativeMethods.SendMessageTimeout(progman, NativeMethods.WM_SPAWN_WORKER, IntPtr.Zero, IntPtr.Zero, 0, 1000, out result);
            NativeMethods.SendMessageTimeout(progman, NativeMethods.WM_SPAWN_WORKER, new IntPtr(0xD), IntPtr.Zero, 0, 1000, out result);
            Thread.Sleep(350);
        }

        public static bool Attach(IntPtr child, DesktopHostInfo info)
        {
            if (info == null || info.Host == IntPtr.Zero)
            {
                return false;
            }

            NativeMethods.SetParent(child, info.Host);
            IntPtr parent = NativeMethods.GetAncestor(child, NativeMethods.GA_PARENT);
            Log.Write("SetParent: GA_PARENT=" + Hex(parent) + " 目标=" + Hex(info.Host) +
                      " => " + (parent == info.Host ? "已挂载" : "失败"));

            if (parent != info.Host)
            {
                return false;
            }

            long exStyle = NativeMethods.GetWindowLongPtr(child, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(
                child,
                NativeMethods.GWL_EXSTYLE,
                new IntPtr(exStyle | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW));

            NativeMethods.ShowWindow(child, NativeMethods.SW_SHOWNOACTIVATE);
            Rectangle screen = new Rectangle(0, 0, Screen.PrimaryScreen.Bounds.Width, Screen.PrimaryScreen.Bounds.Height);
            Place(child, info, screen);

            if (info.UseLayered)
            {
                long withLayered = NativeMethods.GetWindowLongPtr(child, NativeMethods.GWL_EXSTYLE).ToInt64();
                NativeMethods.SetWindowLongPtr(
                    child,
                    NativeMethods.GWL_EXSTYLE,
                    new IntPtr(withLayered | NativeMethods.WS_EX_LAYERED));
                NativeMethods.SetLayeredWindowAttributes(child, 0, 255, NativeMethods.LWA_ALPHA);
                Place(child, info, screen);
            }

            Log.Write("壁纸层：" + info.Layout);
            LogZOrder(info.Host, child, "挂载后");
            return true;
        }

        public static void Place(IntPtr child, DesktopHostInfo info, Rectangle rect)
        {
            IntPtr insertAfter = FindDefViewIn(info.Host);
            if (insertAfter == IntPtr.Zero)
            {
                insertAfter = info.InsertAfter;
            }

            NativeMethods.SetWindowPos(
                child,
                insertAfter,
                rect.X,
                rect.Y,
                rect.Width,
                rect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        /// <summary>实时查找宿主下的图标层，避免 Explorer 重建后用到失效的旧句柄。</summary>
        public static IntPtr FindDefViewIn(IntPtr host)
        {
            if (host == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            return NativeMethods.FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
        }

        /// <summary>
        /// 判断壁纸窗口是否正好位于图标层下方（图标应显示在画面上方）。
        /// 没有图标层时返回 true，不做干预。
        /// </summary>
        public static bool IsRightBelowIcons(IntPtr child, DesktopHostInfo info)
        {
            if (info == null || info.Host == IntPtr.Zero)
            {
                return false;
            }

            if (NativeMethods.GetAncestor(child, NativeMethods.GA_PARENT) != info.Host)
            {
                return false;
            }

            IntPtr defView = FindDefViewIn(info.Host);
            if (defView == IntPtr.Zero)
            {
                return true;
            }

            return NativeMethods.GetWindow(child, NativeMethods.GW_HWNDPREV) == defView;
        }

        /// <summary>宿主（Progman）下是否有负责绘制背景的 WorkerW。</summary>
        public static bool HasWorkerW(IntPtr host)
        {
            return host != IntPtr.Zero &&
                   NativeMethods.FindWindowEx(host, IntPtr.Zero, "WorkerW", null) != IntPtr.Zero;
        }

        /// <summary>把宿主的子窗口 Z 序（上→下）写进日志，便于排查层级问题。</summary>
        public static void LogZOrder(IntPtr host, IntPtr child, string tag)
        {
            if (host == IntPtr.Zero)
            {
                return;
            }

            var parts = new StringBuilder();
            IntPtr w = NativeMethods.GetWindow(host, NativeMethods.GW_CHILD);
            int count = 0;
            while (w != IntPtr.Zero && count < 12)
            {
                if (parts.Length > 0)
                {
                    parts.Append(" > ");
                }

                parts.Append(ClassName(w));
                if (w == child)
                {
                    parts.Append("(本程序)");
                }

                w = NativeMethods.GetWindow(w, NativeMethods.GW_HWNDNEXT);
                count++;
            }

            Log.Write(tag + " 子窗口Z序(上→下)：" + parts);
        }

        public static string Hex(IntPtr value)
        {
            return "0x" + value.ToInt64().ToString("X");
        }

        internal static string ClassName(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static void FindDefView(IntPtr progman, out IntPtr defView, out IntPtr defViewParent)
        {
            IntPtr foundView = IntPtr.Zero;
            IntPtr foundParent = IntPtr.Zero;

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                IntPtr dv = NativeMethods.FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero)
                {
                    foundView = dv;
                    foundParent = hWnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            if (foundView == IntPtr.Zero)
            {
                // 有些布局里 Progman 本身就有 DefView 子窗口
                IntPtr direct = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (direct != IntPtr.Zero)
                {
                    foundView = direct;
                    foundParent = progman;
                }
            }

            defView = foundView;
            defViewParent = foundParent;
        }

        private static IntPtr FindVisibleWorker(IntPtr exclude)
        {
            IntPtr found = IntPtr.Zero;
            int bestArea = 0;
            Rectangle screen = Screen.PrimaryScreen.Bounds;

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == exclude || ClassName(hWnd) != "WorkerW" || !NativeMethods.IsWindowVisible(hWnd))
                {
                    return true;
                }

                RECT rect;
                if (!NativeMethods.GetWindowRect(hWnd, out rect))
                {
                    return true;
                }

                if (rect.Width < screen.Width * 0.8 || rect.Height < screen.Height * 0.8)
                {
                    return true;
                }

                int area = rect.Width * rect.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    found = hWnd;
                }

                return true;
            }, IntPtr.Zero);

            return found;
        }
    }
}
