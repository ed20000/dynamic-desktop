using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;

namespace DesktopVideoWallpaper
{
    /// <summary>
    /// 用 ffmpeg 把视频解成 BGRA 原始帧；解码线程只负责换缓冲并触发重绘，
    /// 真正的绘制发生在窗口的 WM_PAINT 里（分层窗口只有这样才会被合成显示）。
    /// 声音交给 WPF MediaPlayer（只出声，不出画面）。
    /// </summary>
    internal sealed class FfmpegVideoPlayer : IDisposable
    {
        private readonly WallpaperHost _host;
        private readonly object _frameLock = new object();

        private Process _process;
        private Thread _thread;
        private volatile bool _running;
        private volatile bool _paused;

        private byte[] _frontBytes;
        private byte[] _backBytes;
        private GCHandle _frontHandle;
        private GCHandle _backHandle;
        private bool _hasFrame;
        private int _frameWidth;
        private int _frameHeight;

        private int _width;
        private int _height;
        private string _path;
        private string _stretch = "UniformToFill";
        private double _volume = 0.6;
        private bool _muted = true;
        private MediaPlayer _audio;

        private bool _useHwAccel = true;
        private long _framesPainted;

        public FfmpegVideoPlayer(WallpaperHost host)
        {
            _host = host;
        }

        public string CurrentPath
        {
            get { return _path; }
        }

        public bool IsPaused
        {
            get { return _paused; }
        }

        /// <summary>解码线程是否还在跑。ffmpeg 退出或解码失败后为 false。</summary>
        public bool IsDecoding
        {
            get
            {
                Thread thread = _thread;
                return _running && thread != null && thread.IsAlive;
            }
        }

        public long FramesPainted
        {
            get { return Interlocked.Read(ref _framesPainted); }
        }

        public bool UsingHwAccel
        {
            get { return _useHwAccel; }
        }

        public int FfmpegProcessId
        {
            get
            {
                try
                {
                    return _process != null && !_process.HasExited ? _process.Id : 0;
                }
                catch
                {
                    return 0;
                }
            }
        }

        /// <summary>硬件解码不可用时，关掉 hwaccel 重新开始。</summary>
        public void RestartWithoutHwAccel()
        {
            if (!_useHwAccel)
            {
                return;
            }

            _useHwAccel = false;
            string path = _path;
            Log.Write("硬件解码未出帧，改用软件解码重试");
            Stop();
            _path = path;
            Start();
        }

        public void Load(string path)
        {
            Stop();
            _path = path;
            Start();
        }

        public void SetStretch(string stretch)
        {
            string normalized = AppSettings.NormalizeStretch(stretch);
            if (normalized == _stretch)
            {
                return;
            }

            _stretch = normalized;
            string path = _path;
            if (!string.IsNullOrEmpty(path))
            {
                Stop();
                _path = path;
                Start();
            }
        }

        public void SetVolume(double volume)
        {
            _volume = Math.Max(0.0, Math.Min(1.0, volume));
            ApplyAudio();
        }

        public void SetMuted(bool muted)
        {
            _muted = muted;
            ApplyAudio();
        }

        public void Pause()
        {
            _paused = true;
            try
            {
                if (_audio != null)
                {
                    _audio.Pause();
                }
            }
            catch
            {
            }
        }

        public void Resume()
        {
            _paused = false;
            try
            {
                if (_audio != null)
                {
                    _audio.Play();
                }
            }
            catch
            {
            }
        }

        /// <summary>在窗口的 WM_PAINT 里调用，把最新一帧画上去。</summary>
        public void DrawFrame(IntPtr hdc)
        {
            if (hdc == IntPtr.Zero)
            {
                return;
            }

            lock (_frameLock)
            {
                if (!_hasFrame || _frontBytes == null || !_frontHandle.IsAllocated)
                {
                    return;
                }

                var info = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                        biWidth = _frameWidth,
                        biHeight = -_frameHeight,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0,
                        biSizeImage = (uint)(_frameWidth * _frameHeight * 4)
                    }
                };

                NativeMethods.StretchDIBits(
                    hdc,
                    0,
                    0,
                    _frameWidth,
                    _frameHeight,
                    0,
                    0,
                    _frameWidth,
                    _frameHeight,
                    _frontHandle.AddrOfPinnedObject(),
                    ref info,
                    NativeMethods.DIB_RGB_COLORS,
                    NativeMethods.SRCCOPY);
            }
        }

        public void Stop()
        {
            _running = false;
            _paused = false;

            try
            {
                if (_process != null && !_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch
            {
            }

            try
            {
                if (_thread != null)
                {
                    _thread.Join(1500);
                }
            }
            catch
            {
            }

            _thread = null;

            try
            {
                if (_process != null)
                {
                    _process.Dispose();
                }
            }
            catch
            {
            }

            _process = null;

            try
            {
                if (_audio != null)
                {
                    _audio.Close();
                }
            }
            catch
            {
            }

            _audio = null;

            lock (_frameLock)
            {
                _hasFrame = false;
                if (_frontHandle.IsAllocated)
                {
                    _frontHandle.Free();
                }

                if (_backHandle.IsAllocated)
                {
                    _backHandle.Free();
                }

                _frontBytes = null;
                _backBytes = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void ApplyAudio()
        {
            try
            {
                if (_audio != null)
                {
                    _audio.Volume = _volume;
                    _audio.IsMuted = _muted || _volume <= 0.0001;
                }
            }
            catch (Exception ex)
            {
                Log.Write("设置音量失败：" + ex.Message);
            }
        }

        private void Start()
        {
            if (string.IsNullOrEmpty(_path) || !File.Exists(_path))
            {
                return;
            }

            string ffmpeg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (!File.Exists(ffmpeg))
            {
                Log.Write("找不到 ffmpeg.exe：" + ffmpeg);
                return;
            }

            System.Drawing.Rectangle screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            _width = screen.Width;
            _height = screen.Height;
            if (_width <= 0 || _height <= 0)
            {
                Log.Write("屏幕尺寸异常，无法播放");
                return;
            }

            _frameWidth = _width;
            _frameHeight = _height;

            lock (_frameLock)
            {
                int bytes = _width * _height * 4;
                _frontBytes = new byte[bytes];
                _backBytes = new byte[bytes];
                _frontHandle = GCHandle.Alloc(_frontBytes, GCHandleType.Pinned);
                _backHandle = GCHandle.Alloc(_backBytes, GCHandleType.Pinned);
                _hasFrame = false;
            }

            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = BuildArguments(_path, _width, _height, _stretch, _useHwAccel && !IsAnimatedImage(_path)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            try
            {
                _process = Process.Start(info);
                if (_process == null)
                {
                    Log.Write("ffmpeg 启动失败");
                    return;
                }

                try
                {
                    _process.PriorityClass = ProcessPriorityClass.BelowNormal;
                }
                catch
                {
                }

                _process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        Log.Write("ffmpeg: " + e.Data);
                    }
                };
                _process.BeginErrorReadLine();
                Log.Write("ffmpeg 已启动：" + _width + "x" + _height + " " + _stretch + (_useHwAccel ? " 硬件解码" : " 软件解码"));
            }
            catch (Exception ex)
            {
                Log.Write("启动 ffmpeg 失败：" + ex.Message);
                return;
            }

            _running = true;
            _framesPainted = 0;
            _thread = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "WallpaperRender"
            };
            _thread.Start();

            StartAudio();
        }

        private static bool IsAnimatedImage(string path)
        {
            return path != null && path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
        }

        private void StartAudio()
        {
            try
            {
                if (IsAnimatedImage(_path))
                {
                    // GIF 没有音轨，不需要创建音频播放器
                    return;
                }

                _audio = new MediaPlayer();
                _audio.Open(new Uri(_path, UriKind.Absolute));
                _audio.Volume = _volume;
                _audio.IsMuted = _muted || _volume <= 0.0001;
                _audio.MediaEnded += delegate
                {
                    try
                    {
                        _audio.Position = TimeSpan.Zero;
                        if (!_paused)
                        {
                            _audio.Play();
                        }
                    }
                    catch
                    {
                    }
                };

                if (!_paused)
                {
                    _audio.Play();
                }
            }
            catch (Exception ex)
            {
                Log.Write("音频初始化失败：" + ex.Message);
                _audio = null;
            }
        }

        private void RenderLoop()
        {
            try
            {
                Stream stdout = _process.StandardOutput.BaseStream;

                while (_running)
                {
                    if (_paused)
                    {
                        Thread.Sleep(30);
                        continue;
                    }

                    if (!ReadExact(stdout, _backBytes, 0, _backBytes.Length))
                    {
                        Log.Write("渲染线程：读取帧失败，已绘制 " + Interlocked.Read(ref _framesPainted) + " 帧");
                        break;
                    }


                    lock (_frameLock)
                    {
                        byte[] bytes = _frontBytes;
                        _frontBytes = _backBytes;
                        _backBytes = bytes;

                        GCHandle handle = _frontHandle;
                        _frontHandle = _backHandle;
                        _backHandle = handle;

                        _frameWidth = _width;
                        _frameHeight = _height;
                        _hasFrame = true;
                    }

                    NativeMethods.InvalidateRect(_host.Handle, IntPtr.Zero, false);
                    Interlocked.Increment(ref _framesPainted);
                }

                Log.Write("渲染线程结束");
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    Log.Write("渲染线程异常：" + ex.Message);
                }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read;
                try
                {
                    read = stream.Read(buffer, offset + total, count - total);
                }
                catch
                {
                    return false;
                }

                if (read <= 0)
                {
                    return false;
                }

                total += read;
            }

            return true;
        }

        private static string BuildArguments(string path, int width, int height, string stretch, bool hwAccel)
        {
            string filter;
            switch (AppSettings.NormalizeStretch(stretch))
            {
                case "Uniform":
                    filter = "scale=" + width + ":" + height + ":force_original_aspect_ratio=decrease," +
                             "pad=" + width + ":" + height + ":(ow-iw)/2:(oh-ih)/2";
                    break;
                case "Fill":
                    filter = "scale=" + width + ":" + height;
                    break;
                default:
                    filter = "scale=" + width + ":" + height + ":force_original_aspect_ratio=increase," +
                             "crop=" + width + ":" + height;
                    break;
            }

            if (path != null && path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                // 有些 GIF 每帧延时为 0，加个上限避免解码跑飞、CPU 飙高
                filter += ",fps=20";
            }

            string prefix = hwAccel ? "-hwaccel d3d11va " : "";
            return "-hide_banner -loglevel error -nostdin " + prefix + "-re -stream_loop -1 -i \"" + path + "\"" +
                   " -an -vf \"" + filter + "\" -pix_fmt bgra -f rawvideo pipe:1";
        }
    }
}
