@echo off
cd /d "%~dp0server\Lumina.Server"
dotnet run --urls "http://0.0.0.0:8096"
