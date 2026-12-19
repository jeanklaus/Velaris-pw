@echo off
rem Compila o launcher do Velaris (precisa do SDK .NET neste PC; o jogador nao precisa de nada).
rem Resultado: bin\Release\net48\Velaris.exe
cd /d "%~dp0"
if not exist ChavePublica.cs (
  echo Falta ChavePublica.cs. Rode antes: python ..\publicar\publicar.py chaves --ini "CAMINHO\publicar.ini"
  exit /b 1
)
dotnet build -c Release -nologo -v q
if errorlevel 1 exit /b 1
echo.
echo Compilado: %~dp0bin\Release\net48\Velaris.exe
