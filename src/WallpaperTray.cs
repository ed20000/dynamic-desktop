using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DesktopVideoWallpaper
{
    /// <summary>
    /// 托盘图标与右键菜单。
    /// </summary>
    internal sealed class WallpaperTray : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _playItem;
        private readonly ToolStripMenuItem _muteItem;
        private readonly ToolStripMenuItem _volumeItem;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly List<ToolStripMenuItem> _volumeChoices = new List<ToolStripMenuItem>();
        private bool _disposed;

        public event Action TogglePlayRequested;
        public event Action ToggleMuteRequested;
        public event Action<int> VolumeSelected;
        public event Action ChooseVideoRequested;
        public event Action SettingsRequested;
        public event Action ReloadRequested;
        public event Action OpenLogRequested;
        public event Action ResourceUsageRequested;
        public event Action CaptureRequested;
        public event Action ExitRequested;

        public WallpaperTray()
        {
            _playItem = new ToolStripMenuItem("暂停");
            _playItem.Click += delegate { Raise(TogglePlayRequested); };

            _muteItem = new ToolStripMenuItem("静音");
            _muteItem.Click += delegate { Raise(ToggleMuteRequested); };

            _volumeItem = new ToolStripMenuItem("音量");
            foreach (int percent in new[] { 0, 25, 50, 75, 100 })
            {
                int value = percent;
                var choice = new ToolStripMenuItem(percent + "%");
                choice.Click += delegate { RaiseVolume(value); };
                _volumeChoices.Add(choice);
                _volumeItem.DropDownItems.Add(choice);
            }

            _autoStartItem = new ToolStripMenuItem("开机自动启动");
            _autoStartItem.Click += delegate { Raise(AutoStartToggleRequested); };

            var chooseItem = new ToolStripMenuItem("更换视频…");
            chooseItem.Click += delegate { Raise(ChooseVideoRequested); };

            var settingsItem = new ToolStripMenuItem("设置…");
            settingsItem.Click += delegate { Raise(SettingsRequested); };

            var reloadItem = new ToolStripMenuItem("重新加载壁纸");
            reloadItem.Click += delegate { Raise(ReloadRequested); };

            var resourceItem = new ToolStripMenuItem("资源占用…");
            resourceItem.Click += delegate { Raise(ResourceUsageRequested); };

            var logItem = new ToolStripMenuItem("打开日志");
            logItem.Click += delegate { Raise(OpenLogRequested); };

            var captureItem = new ToolStripMenuItem("保存桌面截图（排查用）");
            captureItem.Click += delegate { Raise(CaptureRequested); };

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Raise(ExitRequested); };

            var menu = new ContextMenuStrip();
            menu.Items.Add(_playItem);
            menu.Items.Add(_muteItem);
            menu.Items.Add(_volumeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(chooseItem);
            menu.Items.Add(settingsItem);
            menu.Items.Add(reloadItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(resourceItem);
            menu.Items.Add(logItem);
            menu.Items.Add(captureItem);
            menu.Items.Add(exitItem);

            _icon = new NotifyIcon
            {
                Text = "动态桌面壁纸",
                Visible = true,
                ContextMenuStrip = menu,
                Icon = LoadIcon()
            };
            _icon.DoubleClick += delegate { Raise(SettingsRequested); };
        }

        /// <summary>切换开机自启时由外部处理，处理完再调用 SetAutoStartState 回写勾选状态。</summary>
        public event Action AutoStartToggleRequested;

        public void SetPlayState(bool paused)
        {
            _playItem.Text = paused ? "播放" : "暂停";
        }

        public void SetMuteState(bool muted)
        {
            _muteItem.Checked = muted;
            _muteItem.Text = muted ? "取消静音" : "静音";
        }

        public void SetVolumeState(int volume, bool muted)
        {
            _volumeItem.Text = muted ? "音量（已静音）" : "音量（" + volume + "%）";
            foreach (var item in _volumeChoices)
            {
                int percent;
                item.Checked = int.TryParse(item.Text.TrimEnd('%'), out percent) && percent == volume;
            }
        }

        public void SetAutoStartState(bool enabled)
        {
            _autoStartItem.Checked = enabled;
        }

        public void ShowBalloon(string title, string text, int milliseconds)
        {
            try
            {
                _icon.BalloonTipTitle = title;
                _icon.BalloonTipText = text;
                _icon.ShowBalloonTip(milliseconds);
            }
            catch
            {
                // 托盘气泡不可用时忽略
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _icon.Visible = false;
                _icon.Dispose();
            }
            catch
            {
            }
        }

        private static Icon LoadIcon()
        {
            try
            {
                string exe = AppSettings.ExePath;
                Icon icon = Icon.ExtractAssociatedIcon(exe);
                if (icon != null)
                {
                    return icon;
                }
            }
            catch (Exception ex)
            {
                Log.Write("读取程序图标失败：" + ex.Message);
            }

            return (Icon)SystemIcons.Application.Clone();
        }

        private static void Raise(Action handler)
        {
            if (handler != null)
            {
                handler();
            }
        }

        private void RaiseVolume(int volume)
        {
            var handler = VolumeSelected;
            if (handler != null)
            {
                handler(volume);
            }
        }
    }
}
