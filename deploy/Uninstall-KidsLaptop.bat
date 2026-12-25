@echo off
title Guardian Family Control - Uninstaller
echo Launching uninstaller as Administrator...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Uninstall-KidsLaptop.ps1\"'"
