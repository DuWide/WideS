# Публикация агента «1С-мост» в один exe (self-contained, win-x64). Результат: Bridge\publish\WideS.BridgeAgent.exe
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'WideS.BridgeAgent\WideS.BridgeAgent.csproj'
$out = Join-Path $PSScriptRoot 'publish'
dotnet publish $proj -c Release -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-ChildItem $out -Filter *.exe | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
