@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo 找不到 .NET Framework 编译器：%CSC%
  echo 请确认系统已启用 .NET Framework 4.8。
  pause
  exit /b 1
)

"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /debug- ^
  /out:"..\动态桌面壁纸.exe" ^
  /win32icon:icon.ico /win32manifest:app.manifest ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll ^
  *.cs

if errorlevel 1 (
  echo.
  echo 编译失败，请把上面的错误信息发给我。
) else (
  echo.
  echo 编译成功：..\动态桌面壁纸.exe
)
pause
