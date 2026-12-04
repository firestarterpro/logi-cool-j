<#
Install-LogiCoolJ-App.ps1 - build and install the Logi Cool J v1 desktop app with a Start Menu shortcut.
Windows PowerShell 5.1. Run from a normal PowerShell window (not from inside a packaged app such as the Claude
desktop app, whose %LOCALAPPDATA% / %APPDATA% writes are redirected into its private package folder).

  powershell -NoProfile -ExecutionPolicy Bypass -File .\v3\tools\Install-LogiCoolJ-App.ps1

What it does (never deletes anything):
  1. Builds the Dashboard (npm ci only if node_modules is missing, then npm run build).
  2. Publishes LogiCoolJ.Host (Release) into %LOCALAPPDATA%\LogiCoolJ\app.new, then swaps it in as \app
     (an existing \app folder is renamed to app.previous-<timestamp>, not deleted).
  3. Creates the Start Menu shortcut "Logi Cool J".
  4. Starts the app (tray icon + Dashboard window) unless -NoLaunch.
It does not touch %LOCALAPPDATA%\LogiCoolJ\profile, \bin (hook relay), \inbox or any other data folder.
#>
param([switch]$NoLaunch, [switch]$NoShortcut, [string]$TargetRoot = (Join-Path $env:LOCALAPPDATA 'LogiCoolJ'))
$RepoV3 = Split-Path -Parent $PSScriptRoot
& {
    $ErrorActionPreference = 'Stop'
    $out = New-Object System.Collections.Generic.List[string]
    try {
        if ($env:LOCALAPPDATA -like '*\Packages\*') { throw 'This window is virtualized (packaged app). Open a normal PowerShell window and run again.' }
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 8 SDK (dotnet) not found on PATH.' }
        if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { throw 'Node.js (npm) not found on PATH.' }
        $running = Get-Process -Name 'LogiCoolJ.Host' -ErrorAction SilentlyContinue
        if ($running) { throw 'Logi Cool J is running. Quit it from its tray icon (Quit), then run this again.' }

        $root = $TargetRoot
        $logDir = Join-Path $root 'logs'
        if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
        $log = Join-Path $logDir ('install-app-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
        $out.Add("Log: $log")
        $app = Join-Path $root 'app'
        $new = Join-Path $root 'app.new'
        if (Test-Path -LiteralPath $new) { Rename-Item -LiteralPath $new -NewName ("app.new.stale-" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }

        $dash = Join-Path $RepoV3 'apps\dashboard'
        Push-Location $dash
        try {
            if (-not (Test-Path -LiteralPath (Join-Path $dash 'node_modules'))) {
                $r = & npm ci 2>&1; if ($LASTEXITCODE -ne 0) { throw "npm ci failed: $($r | Select-Object -Last 5 | Out-String)" }
            }
            $r = & npm run build 2>&1; if ($LASTEXITCODE -ne 0) { throw "Dashboard build failed: $($r | Select-Object -Last 5 | Out-String)" }
        } finally { Pop-Location }
        $out.Add('Dashboard built.')

        $proj = Join-Path $RepoV3 'apps\host\LogiCoolJ.Host\LogiCoolJ.Host.csproj'
        $dotnet = (Get-Command dotnet).Source
        "dotnet: $dotnet" | Out-File -FilePath $log -Encoding utf8
        (& $dotnet --version 2>&1) | Out-File -FilePath $log -Append -Encoding utf8
        $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        $r = & $dotnet publish "$proj" -c Release -o "$new" -nologo -v minimal --disable-build-servers -nodeReuse:false 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
        $ErrorActionPreference = $prev
        $r | Out-File -FilePath $log -Append -Encoding utf8
        "exit code: $code" | Out-File -FilePath $log -Append -Encoding utf8
        if ($code -ne 0) { throw "Publish failed (exit $code). Last lines:`r`n$($r | Select-Object -Last 12 | Out-String)" }
        $exeNew = Join-Path $new 'LogiCoolJ.Host.exe'
        if (-not (Test-Path -LiteralPath $exeNew)) {
            $found = @(Get-ChildItem -LiteralPath $new -Recurse -Filter 'LogiCoolJ.Host*' -ErrorAction SilentlyContinue | ForEach-Object FullName)
            $listing = @(Get-ChildItem -LiteralPath $new -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', '
            throw "Publish produced no exe at $exeNew. Found: $($found -join '; '). Folder contains: $listing. Publish output tail:`r`n$($r | Select-Object -Last 12 | Out-String)"
        }
        if (-not (Test-Path -LiteralPath (Join-Path $new 'dashboard\index.html'))) { throw 'Published app has no dashboard\index.html.' }

        if (Test-Path -LiteralPath $app) {
            $kept = 'app.previous-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
            Rename-Item -LiteralPath $app -NewName $kept
            $out.Add("Previous app kept as $kept.")
        }
        Rename-Item -LiteralPath $new -NewName 'app'
        $exe = Join-Path $app 'LogiCoolJ.Host.exe'
        $out.Add("App installed: $exe")

        if (-not $NoShortcut) {
        $programs = [Environment]::GetFolderPath('Programs')
        $lnk = Join-Path $programs 'Logi Cool J.lnk'
        $shell = New-Object -ComObject WScript.Shell
        $sc = $shell.CreateShortcut($lnk)
        $sc.TargetPath = $exe
        $sc.WorkingDirectory = $app
        $sc.IconLocation = "$exe,0"
        $sc.Description = 'Logi Cool J v1 - Keypad/Dialpad runtime and Dashboard'
        $sc.Save()
        $out.Add("Start Menu shortcut: $lnk")
        }

        if (-not $NoLaunch) { Start-Process -FilePath $exe -WorkingDirectory $app; $out.Add('Started Logi Cool J (look for the tray icon and the Dashboard window).') }
        $out.Add('Result: SUCCESS')
    } catch {
        $out.Add("Result: FAILED - $($_.Exception.Message)")
    }
    $text = $out -join "`r`n"
    Write-Output $text
    Set-Clipboard -Value $text
    Write-Output '(Summary copied to the clipboard.)'
}
