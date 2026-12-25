# Builds release\Backlog.exe (one file, no .NET needed, bl.exe inside), a zip with both programs, the readme and licences, and SHA256SUMS.txt.
#   powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$out = Join-Path $PSScriptRoot 'release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet run --project tests
if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
$one = '-c', 'Release', '-r', 'win-x64', '--self-contained', '--nologo', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none'
dotnet publish cli @one -o "$out\cli" -p:PublishTrimmed=true
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
dotnet publish app @one -o "$out\bin" "-p:CommandLineExe=$out\cli\bl.exe"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
Move-Item "$out\bin\Backlog.exe", "$out\cli\bl.exe" $out
$rest = Get-ChildItem "$out\bin", "$out\cli" -Recurse -File | Where-Object Extension -notin '.xml', '.pdb'
if ($rest) { throw "not in the exe: $($rest.Name -join ', ')" }
Remove-Item "$out\bin", "$out\cli" -Recurse -Force

$version = (Get-Item "$out\Backlog.exe").VersionInfo.ProductVersion -replace '\+.*$', ''
$zip = "$out\Backlog-$version-win-x64.zip"
Compress-Archive "$out\Backlog.exe", "$out\bl.exe", README.md, LICENSE, THIRD-PARTY-NOTICES.txt -DestinationPath $zip
$sums = Get-Item "$out\Backlog.exe", $zip | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_).Hash.ToLowerInvariant(), $_.Name }
[IO.File]::WriteAllText("$out\SHA256SUMS.txt", ($sums -join "`n") + "`n")
"Backlog $version, $([math]::Round((Get-Item "$out\Backlog.exe").Length / 1MB)) MB, of which bl.exe $([math]::Round((Get-Item "$out\bl.exe").Length / 1MB)) MB"
$sums
