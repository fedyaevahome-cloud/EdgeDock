@echo off
setlocal
echo Building EdgeDock (Release)...
dotnet publish -c Release -r win-x64 --self-contained false -o ".\publish"
if %errorlevel% equ 0 (
    echo.
    echo Done! Executable: publish\EdgeDock.exe
) else (
    echo.
    echo Build failed. Make sure .NET 8 SDK is installed.
)
pause
