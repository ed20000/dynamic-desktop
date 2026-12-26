using System;
using System.Drawing;
using System.Windows.Forms;

namespace DesktopVideoWallpaper
{
    /// <summary>
    /// 桌面壁纸宿主窗口。支持两种系统布局（见 DesktopHost），
    /// 画面在 WM_PAINT 里从视频帧缓冲绘制。
    /// </summary>
    internal sealed class WallpaperHost : Form
    {
        private DesktopHostInfo _hostInfo;
        private bool _zOrderWarned;
        private DateTime _lastZOrderLog = DateTime.MinValue;

        public WallpaperHost()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-10000, -10000);
            Size = new Size(320, 180);
            BackColor = Color.Black;
            Text = "DesktopVideoWallpaperHost";
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 画面由 OnPaint 从视频帧缓冲绘制，这里不要擦背景，避免闪烁。
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintCount++;

            var video = Video;
            if (video == null)
            {
                return;
            }

            IntPtr hdc = e.Graphics.GetHdc();
            try
            {
                video.DrawFrame(hdc);
            }
            finally
            {
                e.Graphics.ReleaseHdc(hdc);
            }
        }

        /// <summary>视频帧提供者，由外部在加载视频后赋值。</summary>
        public FfmpegVideoPlayer Video { get; set; }

        /// <summary>WM_PAINT 实际执行次数。</summary>
        public int PaintCount { get; private set; }

        public DesktopHostInfo HostInfo
        {
            get { return _hostInfo; }
        }

        public bool AttachToDesktop()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                Log.Write("壁纸宿主：拿不到窗口句柄");
                return false;
            }

            _hostInfo = DesktopHost.ResolveHost();
            if (_hostInfo == null)
            {
                Log.Write("壁纸宿主：找不到可用的桌面层");
                return false;
            }

            if (!DesktopHost.Attach(hwnd, _hostInfo))
            {
                Log.Write("壁纸宿主：挂载失败");
                return false;
            }

            FitToPrimaryScreen();
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            EnsureZOrder();
            Log.Write("壁纸宿主已挂载：" + _hostInfo.Layout);
            return true;
        }

        public void FitToPrimaryScreen()
        {
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            Location = screen.Location;
            Size = screen.Size;

            if (_hostInfo == null)
            {
                return;
            }

            DesktopHost.Place(Handle, _hostInfo, screen);
        }

        public bool IsAttachedToDesktop()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd) || _hostInfo == null)
            {
                return false;
            }

            if (!NativeMethods.IsWindow(_hostInfo.Host))
            {
                return false;
            }

            return NativeMethods.GetAncestor(hwnd, NativeMethods.GA_PARENT) == _hostInfo.Host;
        }

        /// <summary>
        /// 自检：壁纸窗口必须紧贴在图标层下方。若被 Explorer/系统挪到图标上方，
        /// 重新插入到图标层下面，保证桌面图标始终可见。
        /// </summary>
        public bool EnsureZOrder()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero || _hostInfo == null)
            {
                return false;
            }

            if (DesktopHost.IsRightBelowIcons(hwnd, _hostInfo))
            {
                if (_zOrderWarned)
                {
                    Log.Write("层级已恢复正常：壁纸窗口位于图标层下方");
                    _zOrderWarned = false;
                }

                return true;
            }

            if (!_zOrderWarned || (DateTime.Now - _lastZOrderLog).TotalSeconds >= 15)
            {
                _lastZOrderLog = DateTime.Now;
                DesktopHost.LogZOrder(_hostInfo.Host, hwnd, "层级异常");
            }

            _zOrderWarned = true;
            DesktopHost.Place(hwnd, _hostInfo, Screen.PrimaryScreen.Bounds);
            NativeMethods.InvalidateRect(hwnd, IntPtr.Zero, false);

            bool ok = DesktopHost.IsRightBelowIcons(hwnd, _hostInfo);
            if (ok)
            {
                Log.Write("层级已修正：壁纸窗口已回到图标层下方");
                _zOrderWarned = false;
            }
            else if ((DateTime.Now - _lastZOrderLog).TotalSeconds >= 15)
            {
                _lastZOrderLog = DateTime.Now;
                Log.Write("层级修正失败：壁纸窗口仍不在图标层下方");
                DesktopHost.LogZOrder(_hostInfo.Host, hwnd, "修正失败后");
            }

            return ok;
        }
    }
}
