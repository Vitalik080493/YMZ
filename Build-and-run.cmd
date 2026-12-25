@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework 4.x compiler not found. Use Visual Studio or the .NET SDK.
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:StoreShelf.exe /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xml.dll /reference:System.Xml.Linq.dll /reference:System.IO.Compression.dll /resource:Seed.xml,StoreShelf.Seed.xml Program.cs MapEditor.cs Theme.cs Inventory.cs
if errorlevel 1 (
  echo Build failed. See the messages above.
  pause
  exit /b 1
)
start "" "%~dp0StoreShelf.exe"
popd
