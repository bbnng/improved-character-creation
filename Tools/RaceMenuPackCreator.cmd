@echo off
setlocal
title RaceMenu Avalon - Mod Pack Creator
powershell -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0PackCreator.ps1"
if errorlevel 1 pause
