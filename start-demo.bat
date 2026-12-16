@echo off
cd /d "%~dp0"
title AIShop server
dotnet run --launch-profile https
