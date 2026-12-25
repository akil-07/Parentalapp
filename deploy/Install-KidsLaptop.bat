@echo off
title Guardian Family Control - Installer
echo Launching installer as Administrator...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Install-KidsLaptop.ps1\"'"
