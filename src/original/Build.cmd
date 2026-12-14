@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
 echo Missing .NET Framework compiler.
 popd
 exit /b 1
)
set "META=%SystemRoot%\System32\WinMetadata"
"%CSC%" /nologo /codepage:65001 /optimize+ /target:winexe /platform:anycpu /out:WuwaChest.exe ^
 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:Microsoft.CSharp.dll ^
 /reference:System.Runtime.dll /reference:System.Runtime.InteropServices.WindowsRuntime.dll /reference:System.Runtime.WindowsRuntime.dll ^
 /reference:"%META%\Windows.Foundation.winmd" /reference:"%META%\Windows.Graphics.winmd" ^
 /reference:"%META%\Windows.Storage.winmd" /reference:"%META%\Windows.System.winmd" ^
 Program.cs ChestVision.cs TappoWindow.cs Watcher.cs StartupShortcut.cs VisualMode.cs WindowFrame.cs ^
 PetData.cs RewardCatalog.cs HiddenSession.cs SessionPanel.cs RewardQuality.cs
if errorlevel 1 (
 echo Build failed. Close WuwaChest before rebuilding.
 popd
 exit /b 1
)
echo WuwaChest.exe is ready.
popd
exit /b 0
