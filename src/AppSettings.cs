using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace DesktopVideoWallpaper
{
    internal sealed class AppSettings
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "DesktopVideoWallpaper";

        public string VideoPath = "";
        public int Volume = 60;
        public bool Muted = true;
        public string Stretch = "UniformToFill";

        /// <summary>临时切换成纯色背景前，用户原来的壁纸路径（退出时恢复）。</summary>
        public string OriginalWallpaper = "";

        /// <summary>原来的壁纸填充方式（注册表 WallpaperStyle）。</summary>
        public string OriginalWallpaperStyle = "";

        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini"); }
        }

        public static AppSettings Load()
        {
            var settings = new AppSettings();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    foreach (string rawLine in File.ReadAllLines(ConfigPath, Encoding.UTF8))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";"))
                        {
                            continue;
                        }

                        int split = line.IndexOf('=');
                        if (split <= 0)
                        {
                            continue;
                        }

                        string key = line.Substring(0, split).Trim();
                        string value = line.Substring(split + 1).Trim();

                        switch (key.ToLowerInvariant())
                        {
                            case "videopath":
                                settings.VideoPath = value;
                                break;
                            case "volume":
                                int volume;
                                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out volume))
                                {
                                    settings.Volume = Math.Max(0, Math.Min(100, volume));
                                }
                                break;
                            case "muted":
                                settings.Muted = value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                                break;
                            case "stretch":
                                settings.Stretch = NormalizeStretch(value);
                                break;
                            case "originalwallpaper":
                                settings.OriginalWallpaper = value;
                                break;
                            case "originalwallpaperstyle":
                                settings.OriginalWallpaperStyle = value;
                                break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("读取配置失败：" + ex.Message);
            }

            return settings;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# 动态桌面壁纸配置文件");
                sb.AppendLine("VideoPath=" + VideoPath);
                sb.AppendLine("Volume=" + Volume.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("Muted=" + (Muted ? "1" : "0"));
                sb.AppendLine("Stretch=" + NormalizeStretch(Stretch));
                sb.AppendLine("OriginalWallpaper=" + OriginalWallpaper);
                sb.AppendLine("OriginalWallpaperStyle=" + OriginalWallpaperStyle);
                File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Write("保存配置失败：" + ex.Message);
            }
        }

        public AppSettings Clone()
        {
            return new AppSettings
            {
                VideoPath = VideoPath,
                Volume = Volume,
                Muted = Muted,
                Stretch = Stretch,
                OriginalWallpaper = OriginalWallpaper,
                OriginalWallpaperStyle = OriginalWallpaperStyle
            };
        }

        public static string NormalizeStretch(string value)        {
            if (string.Equals(value, "Uniform", StringComparison.OrdinalIgnoreCase))
            {
                return "Uniform";
            }

            if (string.Equals(value, "Fill", StringComparison.OrdinalIgnoreCase))
            {
                return "Fill";
            }

            return "UniformToFill";
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }

                    var value = key.GetValue(RunValueName) as string;
                    return !string.IsNullOrEmpty(value);
                }
            }
            catch (Exception ex)
            {
                Log.Write("读取开机启动设置失败：" + ex.Message);
                return false;
            }
        }

        public static void SetAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        return;
                    }

                    if (enabled)
                    {
                        key.SetValue(RunValueName, "\"" + ExePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("写入开机启动设置失败：" + ex.Message);
            }
        }

        public static string ExePath
        {
            get
            {
                try
                {
                    var assembly = Assembly.GetEntryAssembly();
                    if (assembly != null && !string.IsNullOrEmpty(assembly.Location))
                    {
                        return assembly.Location;
                    }
                }
                catch
                {
                    // 忽略，使用后备方案
                }

                return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            }
        }
    }
}
