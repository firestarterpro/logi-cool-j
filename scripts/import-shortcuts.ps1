# Windows PowerShell 5.1. Turns an app's shortcut list (text file) into keypad YAML via Dark Swarm.
# Writes v2\imports\<app>.yaml for review; never overwrites v2\keys.yaml.
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$ShortcutFile)
& {
  $repo = Split-Path -Parent $PSScriptRoot
  $ds = 'C:\Templar Archives\Cybernetics Core\dark-swarm\scripts\ds.ps1'
  $yaml = & $ds logi $App (Resolve-Path $ShortcutFile).Path | Out-String
  $dir = Join-Path $repo 'v2\imports'; New-Item -ItemType Directory -Force $dir | Out-Null
  $file = Join-Path $dir (($App -replace '[^\w-]', '-').ToLower() + '.yaml')
  Set-Content -Path $file -Value $yaml -Encoding UTF8
  $msg = "Saved $file"; $msg | Set-Clipboard; $msg; $yaml
}
