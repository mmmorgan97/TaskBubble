# Builds the self-test and runs its independent parts at the same time. Usage: test.ps1 -Out <scratch folder>
param([Parameter(Mandatory)][string]$Out)
New-Item -ItemType Directory -Force $Out | Out-Null
$exe = Join-Path $Out 'selftest.exe'
& "$PSScriptRoot\build.ps1" -Test -TestOut $exe
if ($LASTEXITCODE -ne 0) { exit 1 }
$parts = 'logic', 'cycle', 'cat', 'home', 'windows', 'onefile', 'talking', 'film', 'desk', 'thirty', 'icon', 'sink', 'english', 'hours', 'steps', 'swarm', 'corner', 'tricks', 'senses', 'extras', 'throw', 'watch', 'ownfiles', 'geometry', 'cards', 'looks'
$runs = foreach ($p in $parts) { Start-Process $exe -ArgumentList $p, "`"$Out\$p`"" -PassThru }
$end = (Get-Date).AddSeconds(55)
foreach ($r in $runs) { if (-not $r.WaitForExit([Math]::Max(1, ($end - (Get-Date)).TotalMilliseconds))) { $r.Kill(); "TIMEOUT pid $($r.Id)" } }
foreach ($p in $parts) { "== $p"; Get-Content "$Out\$p\result.txt" -Encoding UTF8 }
