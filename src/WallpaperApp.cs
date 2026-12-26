using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace DesktopVideoWallpaper
{
    internal sealed class WallpaperApp : Application
    {
        private readonly EventWaitHandle _showSettingsEvent;

        private AppSettings _settings;
        private WallpaperHost _host;
        private FfmpegVideoPlayer _video;
        private WallpaperTray _tray;
        private DispatcherTimer _watchdog;
        private SettingsWindow _settingsWindow;
        private bool _paused;
        private bool _exiting;
        private bool _backgroundSwitched;
        private bool _backgroundBalloonShown;
        private string _lastBackgroundSignature;

        public WallpaperApp(EventWaitHandle showSettingsEvent)
        {
            _showSettingsEvent = showSettingsEvent;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Log.Write("=== 动态桌面壁纸启动");

            try
            {
                Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch
            {
            }

            _settings = AppSettings.Load();
            Log.Write("配置：VideoPath=" + _settings.VideoPath + " Volume=" + _settings.Volume +
                      " Muted=" + _settings.Muted + " Stretch=" + _settings.Stretch);

            string video = ResolveVideo();
            StartWallpaper(video);

            _tray = new WallpaperTray();
            _tray.TogglePlayRequested += OnTogglePlay;
            _tray.ToggleMuteRequested += OnToggleMute;
            _tray.VolumeSelected += OnVolumeSelected;
            _tray.ChooseVideoRequested += OnChooseVideo;
            _tray.SettingsRequested += ShowSettings;
            _tray.ReloadRequested += OnReload;
            _tray.OpenLogRequested += OnOpenLog;
            _tray.ResourceUsageRequested += ShowResourceUsage;
            _tray.CaptureRequested += CaptureDiagnostics;
            _tray.AutoStartToggleRequested += OnToggleAutoStart;
            _tray.ExitRequested += OnExitRequested;
            UpdateTrayState();

            if (video == null)
            {
                _tray.ShowBalloon("动态桌面壁纸", "没有找到视频文件，请右键托盘图标选择视频。", 5000);
            }
            else
            {
                _tray.ShowBalloon("动态桌面壁纸", "视频壁纸已启动，右键托盘图标可设置。", 3000);
            }

            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _watchdog.Tick += OnWatchdogTick;
            _watchdog.Start();

            CheckDesktopBackground();

            ScheduleDecodeCheck();
            StartPaintWatch();
            StartStabilityWatch();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            ThreadPool.RegisterWaitForSingleObject(
                _showSettingsEvent,
                delegate { Dispatcher.BeginInvoke(new Action(ShowSettings)); },
                null,
                Timeout.Infinite,
                false);

            try
            {
                if (_showSettingsEvent.WaitOne(0))
                {
                    Dispatcher.BeginInvoke(new Action(ShowSettings));
                }
            }
            catch
            {
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _exiting = true;
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
            }
            catch
            {
            }

            if (_watchdog != null)
            {
                _watchdog.Stop();
            }

            if (_tray != null)
            {
                _tray.Dispose();
                _tray = null;
            }

            DisposeWallpaper();

            RestoreDesktopBackground();

            if (_settings != null)
            {
                _settings.Save();
            }

            Log.Write("=== 已退出");
            base.OnExit(e);
        }

        private void StartWallpaper(string video)
        {
            try
            {
                _host = new WallpaperHost();
                _host.Show();

                if (!_host.AttachToDesktop())
                {
                    Log.Write("壁纸宿主挂载失败，桌面不会有变化");
                }

                _video = new FfmpegVideoPlayer(_host);
                _host.Video = _video;
                _video.SetVolume(_settings.Volume / 100.0);
                _video.SetMuted(_settings.Muted);
                _video.SetStretch(_settings.Stretch);

                if (video != null)
                {
                    LoadVideo(video, true);
                }
                else
                {
                    Log.Write("没有找到可播放的视频");
                }
            }
            catch (Exception ex)
            {
                Log.Write("启动壁纸失败：" + ex);
            }
        }

        private void DisposeWallpaper()
        {
            if (_video != null)
            {
                try
                {
                    _video.Dispose();
                }
                catch
                {
                }

                _video = null;
            }

            if (_host != null)
            {
                try
                {
                    _host.Close();
                    _host.Dispose();
                }
                catch
                {
                }

                _host = null;
            }
        }

        private void OnWatchdogTick(object sender, EventArgs e)
        {
            if (_exiting)
            {
                return;
            }

            try
            {
                if (_host == null || _host.IsDisposed || !NativeMethods.IsWindow(_host.Handle))
                {
                    Log.Write("壁纸窗口丢失，重新创建");
                    DisposeWallpaper();
                    StartWallpaper(ResolveVideo());
                    return;
                }

                if (!_host.IsAttachedToDesktop())
                {
                    Log.Write("壁纸窗口已脱离桌面层（Explorer 可能重启），重新挂载");
                    _host.AttachToDesktop();
                }
                else
                {
                    // 保证壁纸始终在图标层下方，图标被遮住时立刻纠正。
                    _host.EnsureZOrder();
                }

                Rectangle screen = WF.Screen.PrimaryScreen.Bounds;
                RECT rect;
                bool hasRect = NativeMethods.GetWindowRect(_host.Handle, out rect);
                if (hasRect && rect.Left == screen.Left && rect.Top == screen.Top &&
                    rect.Width == screen.Width && rect.Height == screen.Height)
                {
                    return;
                }

                Log.Write("屏幕尺寸变化，重新适配：" + screen);
                _host.FitToPrimaryScreen();
                if (_video != null && !string.IsNullOrEmpty(_video.CurrentPath))
                {
                    _video.Load(_video.CurrentPath);
                    if (_paused)
                    {
                        _video.Pause();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("自检失败：" + ex.Message);
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_host != null && !_host.IsDisposed)
                    {
                        _host.FitToPrimaryScreen();
                    }

                    // 分辨率变了要按新尺寸重新解码，否则旧分辨率的帧只画在左上角。
                    if (_video != null && !string.IsNullOrEmpty(_video.CurrentPath))
                    {
                        _video.Load(_video.CurrentPath);
                        if (_paused)
                        {
                            _video.Pause();
                        }
                    }
                }));
            }
            catch
            {
            }
        }

        /// <summary>锁屏 / 远程断开时暂停解码，回来再继续，省电省 CPU。</summary>
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            try
            {
                switch (e.Reason)
                {
                    case SessionSwitchReason.SessionLock:
                    case SessionSwitchReason.ConsoleDisconnect:
                    case SessionSwitchReason.RemoteDisconnect:
                        if (_video != null)
                        {
                            _video.Pause();
                        }

                        Log.Write("会话锁定/断开，暂停播放");
                        break;

                    case SessionSwitchReason.SessionUnlock:
                    case SessionSwitchReason.ConsoleConnect:
                    case SessionSwitchReason.RemoteConnect:
                        if (_video != null && !_paused)
                        {
                            _video.Resume();
                        }

                        Log.Write("会话恢复，继续播放");
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Write("处理会话切换失败：" + ex.Message);
            }
        }

        /// <summary>启动后检查解码情况：硬件解码不出帧就退回软件解码，彻底失败再提示。</summary>
        private void ScheduleDecodeCheck()
        {
            var hwTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            hwTimer.Tick += delegate
            {
                hwTimer.Stop();
                if (!_paused && _video != null && _video.FramesPainted == 0 && _video.UsingHwAccel)
                {
                    _video.RestartWithoutHwAccel();
                }
            };
            hwTimer.Start();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            timer.Tick += delegate
            {
                timer.Stop();
                if (_video != null && _video.FramesPainted == 0 && !string.IsNullOrEmpty(_video.CurrentPath))
                {
                    Log.Write("9 秒内没有解出任何帧");
                    if (_tray != null)
                    {
                        _tray.ShowBalloon("动态桌面壁纸", "视频解码失败，请查看 wallpaper.log。", 6000);
                    }
                }
            };
            timer.Start();
        }


        /// <summary>每 60 秒检查一次容易“变掉”的系统状态：背景类型、背景 WorkerW。</summary>
        private void StartStabilityWatch()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            timer.Tick += delegate
            {
                try
                {
                    if (_exiting)
                    {
                        return;
                    }

                    int type = GetDesktopBackgroundType();
                    if (type == 1)
                    {
                        _lastBackgroundSignature = null;
                    }
                    else if (type != -1)
                    {
                        // 只在背景状态真的变了（用户又换回了图片/聚焦等）时才重新切换，
                        // 避免每分钟都调一次 SPI_SETDESKWALLPAPER 导致桌面闪一下。
                        string sig = DesktopBackgroundSignature(type);
                        if (sig != _lastBackgroundSignature)
                        {
                            Log.Write("稳定性检查：桌面背景不是纯色（" + type + "），重新切换");
                            CheckDesktopBackground();
                        }
                    }

                    if (_host != null && !_host.IsDisposed && _host.HostInfo != null)
                    {
                        IntPtr host = _host.HostInfo.Host;
                        if (host == NativeMethods.FindWindow("Progman", null) && !DesktopHost.HasWorkerW(host))
                        {
                            Log.Write("稳定性检查：Progman 下缺少 WorkerW，重新挂载");
                            _host.AttachToDesktop();
                        }
                    }
                }
                catch
                {
                }
            };
            timer.Start();
        }

        /// <summary>每 10 秒检查一次：解码在出帧但窗口不重绘，说明 WM_PAINT 没被派发。</summary>
        private void StartPaintWatch()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timer.Tick += delegate
            {
                try
                {
                    if (_host == null || _host.IsDisposed || _video == null)
                    {
                        return;
                    }

                    int paints = _host.PaintCount;
                    long frames = _video.FramesPainted;

                    // 解码线程意外结束（ffmpeg 退出/崩溃）时自动重启，避免画面停在最后一帧。
                    if (!_paused && !_video.IsDecoding &&
                        !string.IsNullOrEmpty(_video.CurrentPath) &&
                        (DateTime.Now - _lastDecodeRestart).TotalSeconds >= 15)
                    {
                        _lastDecodeRestart = DateTime.Now;
                        if (_video.UsingHwAccel && frames == 0)
                        {
                            Log.Write("解码线程结束且没有帧，关闭硬件解码重试");
                            _video.RestartWithoutHwAccel();
                        }
                        else
                        {
                            Log.Write("解码线程结束，自动重启视频");
                            _video.Load(_video.CurrentPath);
                        }

                        _lastPaintCount = paints;
                        _lastFrameCount = frames;
                        return;
                    }

                    if (frames > _lastFrameCount && paints == _lastPaintCount)
                    {
                        Log.Write("异常：解码在出帧（" + frames + "），但窗口 10 秒没有重绘（绘制=" + paints + "）");
                    }

                    _lastPaintCount = paints;
                    _lastFrameCount = frames;
                }
                catch
                {
                }
            };
            timer.Start();
        }

        /// <summary>托盘菜单“保存桌面截图”：抓全屏图并把窗口状态写进日志，方便排查显示问题。</summary>
        private void CaptureDiagnostics()
        {
            try
            {
                Rectangle bounds = WF.Screen.PrimaryScreen.Bounds;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "诊断截图.png");
                using (var bmp = new Bitmap(bounds.Width, bounds.Height))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }

                var sb = new System.Text.StringBuilder();
                sb.Append("诊断：背景类型=").Append(GetDesktopBackgroundType());

                if (_host != null && !_host.IsDisposed)
                {
                    RECT rect;
                    bool hasRect = NativeMethods.GetWindowRect(_host.Handle, out rect);
                    IntPtr parent = NativeMethods.GetAncestor(_host.Handle, NativeMethods.GA_PARENT);
                    sb.Append(" 父=").Append(DesktopHost.Hex(parent));
                    sb.Append(" 窗口=").Append(hasRect
                        ? rect.Left + "," + rect.Top + " " + rect.Width + "x" + rect.Height
                        : "取不到");
                    sb.Append(" 可见=").Append(NativeMethods.IsWindowVisible(_host.Handle));
                    sb.Append(" 绘制=").Append(_host.PaintCount);
                }

                sb.Append(" 解码帧=").Append(_video != null ? _video.FramesPainted : 0);
                sb.Append(" 截图=").Append(path);
                Log.Write(sb.ToString());

                if (_host != null && !_host.IsDisposed && _host.HostInfo != null)
                {
                    DesktopHost.LogZOrder(_host.HostInfo.Host, _host.Handle, "诊断");
                }

                if (_tray != null)
                {
                    _tray.ShowBalloon("动态桌面壁纸", "已保存桌面截图：诊断截图.png", 4000);
                }
            }
            catch (Exception ex)
            {
                Log.Write("保存诊断截图失败：" + ex.Message);
            }
        }

        private int _lastPaintCount;
        private long _lastFrameCount;
        private DateTime _lastDecodeRestart = DateTime.MinValue;

        /// <summary>
        /// 这台机器上只有「纯色」背景由 Progman 自己绘制（在壁纸窗口下面）；
        /// 「图片」「幻灯片」「Windows 聚焦」都由系统合成器单独绘制，会盖住视频。
        /// 所以检测到不是纯色时，临时切换成纯色，并把原壁纸记下来，退出时恢复。
        /// </summary>
        private void CheckDesktopBackground()
        {
            int type = GetDesktopBackgroundType();
            Log.Write("桌面背景类型：" + type + "（0=图片 1=纯色 2=幻灯片 3=Windows 聚焦）");

            if (type == 1)
            {
                return;
            }

            // 已经是处理过的状态（同一背景），不要重复调用 SPI_SETDESKWALLPAPER，
            // 每次调用都会让 Explorer 重建背景层，画面上会闪一下。
            if (type != -1 && _lastBackgroundSignature != null &&
                DesktopBackgroundSignature(type) == _lastBackgroundSignature)
            {
                return;
            }

            // 记下用户原来的壁纸；如果用户在运行期间又换过壁纸，也更新成最新的那张。
            string currentWallpaper = ReadDesktopValue("WallPaper");
            if (!string.IsNullOrEmpty(currentWallpaper) &&
                !string.Equals(currentWallpaper, _settings.OriginalWallpaper, StringComparison.OrdinalIgnoreCase))
            {
                _settings.OriginalWallpaper = currentWallpaper;
                _settings.OriginalWallpaperStyle = ReadDesktopValue("WallpaperStyle");
                _settings.Save();
            }
            else if (string.IsNullOrEmpty(_settings.OriginalWallpaper))
            {
                _settings.OriginalWallpaperStyle = ReadDesktopValue("WallpaperStyle");
                _settings.Save();
            }

            bool ok = NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETDESKWALLPAPER,
                0,
                "",
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
            if (ok)
            {
                _backgroundSwitched = true;
            }

            int after = GetDesktopBackgroundType();
            if (!ok)
            {
                _lastBackgroundSignature = null;
            }
            else if (after == 1)
            {
                _lastBackgroundSignature = null;
            }
            else
            {
                _lastBackgroundSignature = DesktopBackgroundSignature(after);
            }

            Log.Write("已临时把桌面背景切换为纯色：调用" + (ok ? "成功" : "失败") +
                      "，原壁纸=" + _settings.OriginalWallpaper +
                      "，切换后类型=" + after);

            if (_tray != null && !_backgroundBalloonShown)
            {
                _backgroundBalloonShown = true;
                _tray.ShowBalloon(
                    "动态桌面壁纸",
                    "当前的桌面背景会盖住视频画面，已临时切换为纯色。\n" +
                    "退出程序时会自动恢复原来的壁纸。",
                    8000);
            }
        }

        /// <summary>退出时把临时改成纯色的背景恢复成用户原来的壁纸。</summary>
        private void RestoreDesktopBackground()
        {
            if (!_backgroundSwitched || _settings == null)
            {
                return;
            }

            try
            {
                if (!string.IsNullOrEmpty(_settings.OriginalWallpaper) &&
                    File.Exists(_settings.OriginalWallpaper))
                {
                    if (!string.IsNullOrEmpty(_settings.OriginalWallpaperStyle))
                    {
                        WriteDesktopValue("WallpaperStyle", _settings.OriginalWallpaperStyle);
                    }

                    NativeMethods.SystemParametersInfo(
                        NativeMethods.SPI_SETDESKWALLPAPER,
                        0,
                        _settings.OriginalWallpaper,
                        NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
                    Log.Write("已恢复原来的桌面壁纸：" + _settings.OriginalWallpaper);
                }
                else
                {
                    Log.Write("原壁纸路径不可用，桌面背景保持纯色");
                }

                _settings.OriginalWallpaper = "";
                _settings.OriginalWallpaperStyle = "";
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log.Write("恢复桌面壁纸失败：" + ex.Message);
            }
        }

        private static string ReadDesktopValue(string name)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (key != null)
                    {
                        object value = key.GetValue(name);
                        return value as string ?? "";
                    }
                }
            }
            catch
            {
            }

            return "";
        }

        private static void WriteDesktopValue(string name, string value)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
                {
                    if (key != null)
                    {
                        key.SetValue(name, value, RegistryValueKind.String);
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>背景状态签名：类型 + 壁纸路径。用来判断背景是否被用户再次改过。</summary>
        private static string DesktopBackgroundSignature(int type)
        {
            return type + "|" + ReadDesktopValue("WallPaper");
        }

        private static int GetDesktopBackgroundType()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers"))
                {
                    if (key != null)
                    {
                        object value = key.GetValue("BackgroundType");
                        if (value is int)
                        {
                            return (int)value;
                        }
                    }
                }
            }
            catch
            {
            }

            return -1;
        }

        /// <summary>采样 1 秒，用托盘气泡显示本程序和 ffmpeg 的 CPU / 内存 / 帧率。</summary>
        private void ShowResourceUsage()
        {
            try
            {
                var self = Process.GetCurrentProcess();
                self.Refresh();
                TimeSpan selfCpu1 = self.TotalProcessorTime;
                long frames1 = _video != null ? _video.FramesPainted : 0;

                Process ffmpeg = null;
                TimeSpan ffmpegCpu1 = TimeSpan.Zero;
                if (_video != null && _video.FfmpegProcessId != 0)
                {
                    try
                    {
                        ffmpeg = Process.GetProcessById(_video.FfmpegProcessId);
                        ffmpeg.Refresh();
                        ffmpegCpu1 = ffmpeg.TotalProcessorTime;
                    }
                    catch
                    {
                        ffmpeg = null;
                    }
                }

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += delegate
                {
                    timer.Stop();
                    try
                    {
                        self.Refresh();
                        double cpuPct = (self.TotalProcessorTime - selfCpu1).TotalMilliseconds / 10.0;
                        long fps = (_video != null ? _video.FramesPainted : 0) - frames1;
                        double memMb = self.WorkingSet64 / 1048576.0;

                        string text = "本程序 CPU ≈ " + cpuPct.ToString("0.0") + "%（单核）\n"
                                    + "播放帧率 " + fps + " fps\n"
                                    + "本程序内存 " + memMb.ToString("0") + " MB";

                        if (ffmpeg != null)
                        {
                            ffmpeg.Refresh();
                            double ffPct = (ffmpeg.TotalProcessorTime - ffmpegCpu1).TotalMilliseconds / 10.0;
                            double ffMem = ffmpeg.WorkingSet64 / 1048576.0;
                            text += "\n解码器 CPU ≈ " + ffPct.ToString("0.0") + "%（单核）"
                                  + "\n解码器内存 " + ffMem.ToString("0") + " MB"
                                  + "\n合计内存 " + (memMb + ffMem).ToString("0") + " MB";
                        }

                        _tray.ShowBalloon("资源占用", text, 8000);
                        Log.Write("资源占用：" + text.Replace("\n", " | "));
                    }
                    catch (Exception ex)
                    {
                        Log.Write("读取资源占用失败：" + ex.Message);
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Log.Write("读取资源占用失败：" + ex.Message);
            }
        }

        private string ResolveVideo()
        {
            if (!string.IsNullOrEmpty(_settings.VideoPath) && File.Exists(_settings.VideoPath))
            {
                return _settings.VideoPath;
            }

            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] candidates = Directory.GetFiles(baseDir, "*.mp4");
                foreach (string file in candidates)
                {
                    if (string.Equals(Path.GetFileNameWithoutExtension(file), "窗台", StringComparison.OrdinalIgnoreCase))
                    {
                        return file;
                    }
                }

                if (candidates.Length > 0)
                {
                    return candidates[0];
                }

                string[] gifs = Directory.GetFiles(baseDir, "*.gif");
                if (gifs.Length > 0)
                {
                    return gifs[0];
                }

                string videoDir = Path.Combine(baseDir, "video");
                if (Directory.Exists(videoDir))
                {
                    string[] nested = Directory.GetFiles(videoDir, "*.mp4");
                    if (nested.Length > 0)
                    {
                        return nested[0];
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("搜索视频失败：" + ex.Message);
            }

            return null;
        }

        private void LoadVideo(string path, bool play)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || _video == null)
            {
                return;
            }

            _settings.VideoPath = path;
            _settings.Save();
            _paused = !play;
            _video.Load(path);
            if (!play)
            {
                _video.Pause();
            }

            UpdateTrayState();
        }

        private void OnTogglePlay()
        {
            if (_video == null)
            {
                return;
            }

            if (_paused)
            {
                _video.Resume();
                _paused = false;
            }
            else
            {
                _video.Pause();
                _paused = true;
            }

            UpdateTrayState();
        }

        private void OnToggleMute()
        {
            _settings.Muted = !_settings.Muted;
            if (_video != null)
            {
                _video.SetMuted(_settings.Muted);
            }

            _settings.Save();
            UpdateTrayState();
        }

        private void OnVolumeSelected(int volume)
        {
            _settings.Volume = Math.Max(0, Math.Min(100, volume));
            _settings.Muted = _settings.Volume == 0;

            if (_video != null)
            {
                _video.SetVolume(_settings.Volume / 100.0);
                _video.SetMuted(_settings.Muted);
            }

            _settings.Save();
            UpdateTrayState();
        }

        private void OnChooseVideo()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择视频",
                Filter = "视频 / 动图|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.gif|所有文件|*.*",
                CheckFileExists = true
            };

            try
            {
                if (File.Exists(_settings.VideoPath))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(_settings.VideoPath);
                }
            }
            catch
            {
            }

            if (dialog.ShowDialog() == true)
            {
                LoadVideo(dialog.FileName, true);
                _tray.ShowBalloon("动态桌面壁纸", "已切换视频：" + Path.GetFileName(dialog.FileName), 2500);
            }
        }

        private void OnReload()
        {
            Log.Write("手动重新加载壁纸");
            if (_host != null && !_host.IsDisposed)
            {
                _host.AttachToDesktop();
                _host.FitToPrimaryScreen();
            }

            if (_video != null && !string.IsNullOrEmpty(_video.CurrentPath))
            {
                _video.Load(_video.CurrentPath);
                if (_paused)
                {
                    _video.Pause();
                }
            }

            CheckDesktopBackground();
        }

        private void OnToggleAutoStart()
        {
            bool enable = !AppSettings.IsAutoStartEnabled();
            AppSettings.SetAutoStart(enable);
            UpdateTrayState();
            _tray.ShowBalloon("动态桌面壁纸", enable ? "已设置开机自动启动" : "已取消开机自动启动", 2000);
        }

        private void OnOpenLog()
        {
            try
            {
                Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
            }
            catch (Exception ex)
            {
                Log.Write("打开日志失败：" + ex.Message);
            }
        }

        private void ShowSettings()
        {
            if (_exiting || _settings == null)
            {
                return;
            }

            if (_settingsWindow != null)
            {
                _settingsWindow.Activate();
                return;
            }

            var window = new SettingsWindow(_settings.Clone());
            _settingsWindow = window;
            try
            {
                window.ShowDialog();
                if (window.Result != null)
                {
                    ApplySettings(window.Result);
                }
            }
            catch (Exception ex)
            {
                Log.Write("打开设置窗口失败：" + ex.Message);
            }
            finally
            {
                _settingsWindow = null;
            }
        }

        private void ApplySettings(AppSettings updated)
        {
            bool videoChanged = _video == null ||
                                !string.Equals(updated.VideoPath, _video.CurrentPath, StringComparison.OrdinalIgnoreCase);
            bool stretchChanged = AppSettings.NormalizeStretch(updated.Stretch) != AppSettings.NormalizeStretch(_settings.Stretch);

            // 设置窗口只带回视频/音量/画面/自启，原壁纸的记录要保留，退出时才能恢复。
            updated.OriginalWallpaper = _settings.OriginalWallpaper;
            updated.OriginalWallpaperStyle = _settings.OriginalWallpaperStyle;

            _settings = updated;
            _settings.Save();

            if (_video != null)
            {
                _video.SetVolume(_settings.Volume / 100.0);
                _video.SetMuted(_settings.Muted);
                if (stretchChanged)
                {
                    _video.SetStretch(_settings.Stretch);
                    if (_paused)
                    {
                        _video.Pause();
                    }
                }
            }

            if (videoChanged)
            {
                LoadVideo(_settings.VideoPath, true);
            }

            UpdateTrayState();
            Log.Write("设置已更新：Volume=" + _settings.Volume + " Muted=" + _settings.Muted + " Stretch=" + _settings.Stretch);
        }

        private void OnExitRequested()
        {
            if (_exiting)
            {
                return;
            }

            _exiting = true;
            Shutdown();
        }

        private void UpdateTrayState()
        {
            if (_tray == null)
            {
                return;
            }

            _tray.SetPlayState(_paused);
            _tray.SetMuteState(_settings.Muted);
            _tray.SetVolumeState(_settings.Volume, _settings.Muted);
            _tray.SetAutoStartState(AppSettings.IsAutoStartEnabled());
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Write("界面线程异常：" + e.Exception);
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;
            Log.Write("未处理异常：" + (exception != null ? exception.ToString() : "未知"));
        }
    }
}
