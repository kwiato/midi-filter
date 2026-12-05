# Builds midi-filter.exe with the C# compiler that ships with Windows (.NET Framework 4)
# and assembles the package in ..\dist\midi-filter (+ zip).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here
$dist = Join-Path $root 'dist\midi-filter'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

New-Item -ItemType Directory -Force $dist | Out-Null
& $csc /nologo /optimize+ /platform:anycpu /target:winexe /codepage:65001 `
  /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  /out:"$dist\midi-filter.exe" "$here\midi-filter.cs" "$here\Engine.cs" "$here\Program.cs" "$here\Gui.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed ($LASTEXITCODE)" }

Copy-Item "$root\midi-map.json" "$dist\midi-map.json" -Force
Copy-Item "$here\start.bat" "$dist\start.bat" -Force
Copy-Item "$here\start-konsola.bat" "$dist\start-konsola.bat" -Force
Remove-Item (Join-Path $dist 'lista-portow.bat') -ErrorAction SilentlyContinue
Copy-Item "$here\INSTRUKCJA.txt" "$dist\INSTRUKCJA.txt" -Force

$zip = Join-Path $root 'dist\midi-filter.zip'
if (Test-Path $zip) { Remove-Item $zip -Confirm:$false }
Compress-Archive -Path "$dist\midi-filter.exe", "$dist\midi-map.json", "$dist\start.bat", "$dist\start-konsola.bat", "$dist\INSTRUKCJA.txt" -DestinationPath $zip
Get-ChildItem $dist, $zip | Select-Object Name, Length
