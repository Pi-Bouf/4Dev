# Makes a login token and a desktop shortcut that starts the game with it: see "just sso-shortcut".
#   .\Tools\sso-shortcut.ps1 test                       logs in, then shows the servers and characters
#   .\Tools\sso-shortcut.ps1 test MyChar --days 30      logs in and enters the map with MyChar
# The shortcut holds the token: whoever copies it can log in. "just sso-revoke <account>" cancels it.
if ($args.Count -lt 1) { throw "usage: sso-shortcut.ps1 <account> [character] [--days N] [--channel N]" }
$ErrorActionPreference = "Stop"

$exe = Join-Path (Split-Path $PSScriptRoot) "Game\TClient.exe"
if (-not (Test-Path $exe)) { throw "$exe not found: build the client first (just local-build-client)." }

$token = docker exec araz-loginsvr dotnet TLogin.Server.dll sso create @args
if ($LASTEXITCODE -or -not $token) { throw "No token was made." }

$name = $args[0]
if ($args.Count -gt 1 -and -not "$($args[1])".StartsWith("--")) { $name += " - $($args[1])" }
$path = Join-Path ([Environment]::GetFolderPath("Desktop")) "4Story - $name.lnk"

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($path)
$shortcut.TargetPath = $exe
$shortcut.Arguments = "127.0.0.1 4816 $token"
$shortcut.WorkingDirectory = Split-Path $exe
$shortcut.Save()
Write-Host "Shortcut: $path"
