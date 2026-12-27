@echo off
title Twinfile Web
powershell -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0web.ps1" %*
if errorlevel 1 pause
