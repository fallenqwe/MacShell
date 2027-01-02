$root = Split-Path (Split-Path $PSScriptRoot)
$s = @(Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName) + "$PSScriptRoot\cold.cs"
& "$root\build.ps1" -Out "$root\build\cold" -Sources $s -Target '/target:exe', '/main:MacShell.Cold'
if (Test-Path "$root\build\cold\MacShell.exe") { & "$root\build\cold\MacShell.exe" }
