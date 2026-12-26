@echo off
title Twinfile Web
powershell -NoProfile -File "%~dp0web.ps1" %*
if errorlevel 1 pause
