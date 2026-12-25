# Copies the programs from release\ to program\ here, keeps the database in data\ here, and adds a Start menu entry.
# Run build.ps1 first and close Backlog. Never touches data\. Run again after moving the folder.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$to = Join-Path $root 'program'
if (Get-Process Backlog, bl -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$to\*" }) { throw 'Backlog is still open. Close it first.' }
if (Test-Path "$root\release\Backlog.exe") {
    if (Test-Path $to) { Remove-Item $to -Recurse -Force }
    New-Item -ItemType Directory $to | Out-Null
    Copy-Item "$root\release\Backlog.exe", "$root\release\bl.exe" $to
    Set-Content "$to\portable" 'Backlog keeps its database in ..\data because this file is here.'
}
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Backlog.lnk'
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = "$to\Backlog.exe"
$s.WorkingDirectory = $to
$s.Description = 'Backlog'
$s.Save()
"Installed in $to, Start menu entry: $link"
