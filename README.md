# 动态桌面壁纸（Dynamic Desktop Wallpaper）

把任意视频设成 Windows 桌面动态壁纸的程序。画面显示在桌面图标后面，图标、窗口、任务栏照常使用，不挡操作、不抢焦点、不进 Alt+Tab。

- 语言 / 运行环境：C#，.NET Framework 4.8（Windows 10/11 自带）
- 解码：外置 `ffmpeg.exe`（解码视频），GDI 直接绘制到桌面壁纸层
- 不联网、不写系统目录、不需要管理员权限

## 下载与快速开始

到 [Releases](https://github.com/ed20000/dynamic-desktop/releases) 页面下载：

| Release 附件 | 说明 |
| --- | --- |
| `dynamic-desktop-v1.2.8.zip` | 完整发布包（标签：动态桌面壁纸-v1.2.8.zip）：exe + ffmpeg.exe + 使用说明 + 源码，解压即可运行 |
| `ffmpeg.exe` | 单独下载解码器（程序运行必需，和 exe 放同一目录；106 MB 超过 git 单文件限制，故放 Release） |
| `chuangtai.mp4`（窗台.mp4）、`chuangtai-mirror.mp4`（窗台_镜像.mp4） | 两个示例 / 测试视频，可选用 |

（GitHub 附件名不支持中文，所以附件名用英文，中文名称写在标签里。）

运行步骤：

1. 解压后确认 `动态桌面壁纸.exe` 和 `ffmpeg.exe` 在同一个文件夹。
2. 双击 `动态桌面壁纸.exe`，托盘出现蓝色播放图标，桌面开始循环播放。
3. 右键托盘图标：更换视频、音量 / 静音、画面填充方式、开机自动启动、设置等。
4. 完全退出：右键托盘 → 退出。

## 功能

- 支持 mp4 / m4v / mov / wmv / avi / mkv 等视频以及 GIF 动图
- 托盘控制：播放/暂停、静音、音量、更换视频、重新加载壁纸、开机启动、日志、桌面截图诊断
- 画面模式：填充 / 适应 / 拉伸
- 硬件解码（可用时自动开启，失败退回软解），锁屏/远程断开自动暂停，进程优先级低于正常，资源占用低
- Win10 / Win11 桌面层级自检与自动修复；自动处理「纯色 / 图片 / 幻灯片 / Windows 聚焦」背景类型差异

## 目录结构

```
动态桌面壁纸.exe      主程序（单文件 exe）
使用说明.txt          详细使用说明与常见问题
关闭Windows聚焦.reg   关闭 Windows 聚焦背景（可选，无需管理员）
src/                  全部 C# 源码、app.manifest、icon.ico、build.bat、编译说明
```

## 从源码编译

双击 `src/build.bat` 即可。它调用 Windows 自带的
`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，不需要安装 Visual Studio 或 .NET SDK。
编译产物输出到上级目录 `../动态桌面壁纸.exe`。
（编译前请先退出正在运行的程序。）

## 实现要点

1. 壁纸窗口是 `WS_EX_LAYERED` 分层窗口，挂载到 `Progman` 下，并插在桌面图标层（`SHELLDLL_DefView`）正下方；Win10 走经典 WorkerW 分支。
2. 画面在窗口自己的 `WM_PAINT` 里用 GDI 绘制（分层窗口只有 `WM_PAINT` 里的内容才会被合成显示）。
3. `ffmpeg` 以 `-re` 实时解码，输出 BGRA 原始帧，解码线程换帧缓冲，双缓冲绘制。

详细注意事项见 `src/编译说明.txt` 和 `使用说明.txt`。
