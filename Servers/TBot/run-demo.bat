@echo off
rem The database password comes from the .env file at the root of the repo.
for /f "usebackq tokens=1,* delims==" %%a in ("%~dp0..\..\.env") do if "%%a"=="SA_PASSWORD" set "SA_PASSWORD=%%b"
title TBot - live demo
echo Starting TBot (docker .NET login + C++ map, crypto on, newbie-zone spawn)...
echo.
"%~dp0bin\Debug\net10.0\TBot.exe" ^
  --Bot:Account=%1 ^
  --Bot:Password=Botpass123 ^
  --Bot:CreateAccount=true ^
  "--Bot:GlobalConnectionString=Server=localhost,11433;Database=TGlobal_gsp;User ID=sa;Password=%SA_PASSWORD%;TrustServerCertificate=True;Encrypt=False" ^
  --Bot:CharName=%2 ^
  --Bot:CharSlot=0 ^
  --Bot:Class=3 --Bot:Race=0 --Bot:Country=4 --Bot:Sex=0 --Bot:Hair=4 --Bot:Face=5 ^
  --Bot:Channel=1 ^
  --Bot:NoCrypt=false --Bot:MapNoCrypt=false ^
  --Bot:MoveRadius=30 --Bot:MoveDurationSec=60
echo.
echo === Bot finished (disconnected). Press any key to close this window. ===
pause >nul
