@echo off
rem Builds LienePrint.exe and dist\LienePrint-Setup.exe with the C# compiler built into Windows (.NET Framework 4).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set REFS=-r:System.Web.Extensions.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll

"%CSC%" -nologo -target:winexe -platform:x64 -optimize -win32icon:app.ico -out:LienePrint.exe %REFS% Device.cs Layout.cs CanvasView.cs Ui.cs TextLabel.cs Project.cs MainForm.cs Program.cs || goto :fail
if not exist dist mkdir dist
"%CSC%" -nologo -target:winexe -optimize -win32icon:app.ico -resource:LienePrint.exe,payload.exe -out:dist\LienePrint-Setup.exe -r:System.Drawing.dll -r:System.Windows.Forms.dll Setup.cs Ui.cs || goto :fail
echo Built LienePrint.exe and dist\LienePrint-Setup.exe
exit /b 0
:fail
echo BUILD FAILED
exit /b 1
