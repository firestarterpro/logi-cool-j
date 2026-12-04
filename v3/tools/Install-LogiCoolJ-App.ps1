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
param([switch]$NoLaunch)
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

        $root = Join-Path $env:LOCALAPPDATA 'LogiCoolJ'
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
        $r = & dotnet publish $proj -c Release -o $new -nologo -v q 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($r | Select-Object -Last 8 | Out-String)" }
        $exeNew = Join-Path $new 'LogiCoolJ.Host.exe'
        if (-not (Test-Path -LiteralPath $exeNew)) { throw "Publish produced no exe at $exeNew" }
        if (-not (Test-Path -LiteralPath (Join-Path $new 'dashboard\index.html'))) { throw 'Published app has no dashboard\index.html.' }

        if (Test-Path -LiteralPath $app) {
            $kept = 'app.previous-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
            Rename-Item -LiteralPath $app -NewName $kept
            $out.Add("Previous app kept as $kept.")
        }
        Rename-Item -LiteralPath $new -NewName 'app'
        $exe = Join-Path $app 'LogiCoolJ.Host.exe'
        $out.Add("App installed: $exe")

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
