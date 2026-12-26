using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopVideoWallpaper
{
    /// <summary>
    /// 用代码搭建的设置窗口：选视频、音量/静音、画面填充方式、开机自启。
    /// </summary>
    internal sealed class SettingsWindow : Window
    {
        private static readonly string[] StretchKeys = { "UniformToFill", "Uniform", "Fill" };
        private static readonly string[] StretchTexts = { "填充（裁剪边缘，推荐）", "适应（保留黑边）", "拉伸（铺满全屏）" };

        private readonly TextBox _pathBox;
        private readonly Slider _volumeSlider;
        private readonly TextBlock _volumeLabel;
        private readonly CheckBox _muteBox;
        private readonly ComboBox _stretchBox;
        private readonly CheckBox _autoStartBox;
        private readonly TextBlock _errorText;

        public SettingsWindow(AppSettings settings)
        {
            Title = "动态桌面壁纸 · 设置";
            Width = 580;
            Height = 470;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xFB));
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 13;
            Topmost = true;
            ShowInTaskbar = true;

            var root = new StackPanel { Margin = new Thickness(24, 18, 24, 16) };

            root.Children.Add(new TextBlock
            {
                Text = "动态桌面壁纸",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0x28, 0x33))
            });
            root.Children.Add(new TextBlock
            {
                Text = "把任意视频铺在桌面图标后面，窗口和游戏照常显示。",
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 14),
                Foreground = new SolidColorBrush(Color.FromRgb(0x76, 0x7E, 0x8C))
            });

            root.Children.Add(SectionLabel("视频文件"));

            var pathRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 6, 0, 0) };
            var browseButton = MakeButton("浏览…");
            browseButton.Margin = new Thickness(8, 0, 0, 0);
            browseButton.Click += OnBrowseClick;
            DockPanel.SetDock(browseButton, Dock.Right);
            _pathBox = new TextBox
            {
                Text = settings.VideoPath,
                Padding = new Thickness(8, 6, 8, 6),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            pathRow.Children.Add(browseButton);
            pathRow.Children.Add(_pathBox);
            root.Children.Add(pathRow);
            root.Children.Add(Hint("支持 MP4 / M4V / MOV / WMV / AVI / MKV，以及动图 GIF。"));

            root.Children.Add(SectionLabel("声音"));

            var soundRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
            _muteBox = new CheckBox
            {
                Content = "静音",
                IsChecked = settings.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 76
            };
            DockPanel.SetDock(_muteBox, Dock.Left);
            _volumeLabel = new TextBlock
            {
                Text = settings.Volume + "%",
                Width = 52,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x51, 0x5E))
            };
            DockPanel.SetDock(_volumeLabel, Dock.Right);
            _volumeSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = settings.Volume,
                TickFrequency = 5,
                IsSnapToTickEnabled = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0)
            };
            _volumeSlider.ValueChanged += delegate
            {
                _volumeLabel.Text = ((int)Math.Round(_volumeSlider.Value)) + "%";
            };
            _muteBox.Checked += delegate { _volumeSlider.IsEnabled = _muteBox.IsChecked != true; };
            _muteBox.Unchecked += delegate { _volumeSlider.IsEnabled = _muteBox.IsChecked != true; };
            _volumeSlider.IsEnabled = settings.Muted != true;
            soundRow.Children.Add(_muteBox);
            soundRow.Children.Add(_volumeLabel);
            soundRow.Children.Add(_volumeSlider);
            root.Children.Add(soundRow);

            root.Children.Add(SectionLabel("画面"));

            _stretchBox = new ComboBox { Margin = new Thickness(0, 4, 0, 0), Height = 30 };
            foreach (string text in StretchTexts)
            {
                _stretchBox.Items.Add(text);
            }

            _stretchBox.SelectedIndex = IndexOfStretch(settings.Stretch);
            root.Children.Add(_stretchBox);

            root.Children.Add(SectionLabel("启动"));

            _autoStartBox = new CheckBox
            {
                Content = "开机自动启动（登录 Windows 后自动显示视频壁纸）",
                IsChecked = AppSettings.IsAutoStartEnabled(),
                Margin = new Thickness(0, 2, 0, 0)
            };
            root.Children.Add(_autoStartBox);

            _errorText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)),
                FontSize = 12,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            root.Children.Add(_errorText);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var cancelButton = MakeButton("取消");
            cancelButton.Click += delegate { DialogResult = false; };
            var saveButton = MakeButton("保存");
            saveButton.IsDefault = true;
            saveButton.Background = new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xF6));
            saveButton.Foreground = Brushes.White;
            saveButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xF6));
            saveButton.Click += OnSaveClick;
            buttons.Children.Add(cancelButton);
            buttons.Children.Add(saveButton);
            root.Children.Add(buttons);

            root.Children.Add(new TextBlock
            {
                Text = "提示：关闭这个窗口不会停止壁纸，退出请右键任务栏托盘图标。",
                FontSize = 11,
                Margin = new Thickness(0, 12, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA1, 0xAE))
            });

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = root
            };
        }

        public AppSettings Result { get; private set; }

        private static TextBlock SectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 14, 0, 0),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x3A, 0x46))
            };
        }

        private static TextBlock Hint(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA1, 0xAE))
            };
        }

        private static Button MakeButton(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(18, 7, 18, 7),
                Margin = new Thickness(8, 0, 0, 0),
                MinWidth = 84
            };
        }

        private static int IndexOfStretch(string key)
        {
            for (int i = 0; i < StretchKeys.Length; i++)
            {
                if (string.Equals(StretchKeys[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return 0;
        }

        private void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择视频",
                Filter = "视频 / 动图|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.gif|所有文件|*.*",
                CheckFileExists = true
            };

            try
            {
                string current = _pathBox.Text.Trim();
                if (File.Exists(current))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(current);
                }
            }
            catch
            {
            }

            if (dialog.ShowDialog(this) == true)
            {
                _pathBox.Text = dialog.FileName;
                _errorText.Text = string.Empty;
            }
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            string path = (_pathBox.Text ?? string.Empty).Trim().Trim('"');
            if (path.Length == 0 || !File.Exists(path))
            {
                _errorText.Text = "找不到这个视频文件，请点“浏览…”重新选择。";
                return;
            }

            int index = _stretchBox.SelectedIndex;
            if (index < 0 || index >= StretchKeys.Length)
            {
                index = 0;
            }

            Result = new AppSettings
            {
                VideoPath = path,
                Volume = (int)Math.Round(_volumeSlider.Value),
                Muted = _muteBox.IsChecked == true,
                Stretch = StretchKeys[index]
            };

            AppSettings.SetAutoStart(_autoStartBox.IsChecked == true);
            DialogResult = true;
        }
    }
}
