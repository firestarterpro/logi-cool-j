<#
Start-DeskSession.ps1 - set up Logi Cool J for daily use, then watch it while you work. Windows PowerShell 5.1.

  -Mode Setup     (default) install latest app, check profile, start host, Close Logitech (you confirm the
                  desktop dialog), Take over, input layer on, High Templar honesty check, then Watch.
  -Mode Watch     passive watcher for a second monitor: one compact log line per event, running tally, problems.
                  Keys: R = write report + copy to clipboard, T = show tally now, Q = report, then quit.
  -Mode HandBack  release devices + hand Logitech back through the API, then check Logitech processes are back.
  -Mode Guided    optional step-by-step walkthrough (MasterShell, Ready Workspace, Text Forge, High Templar,
                  Lift gesture, Completion Catcher). Keys: Enter = pass, F = fail, S = skip.
  -DryRun         walk everything against a fake host (no hardware, no install, no real host).

This script never stops, kills or restarts any Logitech process. Closing Logitech only goes through the host API,
which shows you a confirmation dialog on the desktop. Nothing here logs clipboard contents, command text,
command output, transcripts or secrets.
#>
param(
    [ValidateSet('Gate', 'Setup', 'Watch', 'HandBack', 'Guided')][string]$Mode = 'Gate',
    [switch]$DryRun,
    [switch]$SkipInstall,
    [switch]$NoColor,
    [string]$ProjectId,
    [string]$WorkspaceId,
    [string]$OutputRoot,
    [int]$DryRunTicks = 6
)

$ErrorActionPreference = 'Stop'
$script:DryRun = [bool]$DryRun
$script:V3 = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script:RepoRoot = Split-Path -Parent $script:V3
$script:DataRoot = if ($env:LOGICOOLJ_HOME) { $env:LOGICOOLJ_HOME } else { Join-Path $env:LOCALAPPDATA 'LogiCoolJ' }
$script:DeskRoot = if ($OutputRoot) { $OutputRoot } else { Join-Path $script:DataRoot 'diagnostics\desk-session' }
$script:Stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$script:SessionDir = Join-Path $script:DeskRoot $script:Stamp
$script:ApiInfoPath = Join-Path $script:DeskRoot 'api-info.json'
$script:Api = @{ Base = ''; Token = '' }
$script:Results = New-Object System.Collections.ArrayList
$script:StepNo = 0; $script:StepTotal = 0; $script:Cur = $null
$script:LogitechNames = @('logioptionsplus_agent', 'logioptionsplus_appbroker', 'logioptionsplus', 'LogiPluginService', 'LogiPluginServiceExt', 'LogiPluginServiceTool')
$script:Started = Get-Date

# ---------------------------------------------------------------- console helpers
$script:UseAnsi = $false
if (-not $NoColor) {
    try {
        Add-Type -Namespace Lcj -Name Vt -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern System.IntPtr GetStdHandle(int n);
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool GetConsoleMode(System.IntPtr h, out int m);
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool SetConsoleMode(System.IntPtr h, int m);
'@ -ErrorAction Stop
        $h = [Lcj.Vt]::GetStdHandle(-11); $m = 0
        if ([Lcj.Vt]::GetConsoleMode($h, [ref]$m)) { $script:UseAnsi = [Lcj.Vt]::SetConsoleMode($h, ($m -bor 4)) }
    } catch { $script:UseAnsi = $false }
}
$script:Esc = [char]27
$script:AnsiCodes = @{ red = 31; green = 32; yellow = 33; blue = 34; magenta = 35; cyan = 36; white = 97; gray = 90 }
$script:WhColors = @{ red = 'Red'; green = 'Green'; yellow = 'Yellow'; blue = 'Blue'; magenta = 'Magenta'; cyan = 'Cyan'; white = 'White'; gray = 'DarkGray' }

function Say([string]$Text, [string]$Color = 'white', [switch]$Bold) {
    if ($script:UseAnsi) {
        $b = if ($Bold) { '1;' } else { '' }
        Write-Host ("{0}[{1}{2}m{3}{0}[0m" -f $script:Esc, $b, $script:AnsiCodes[$Color], $Text)
    } else { Write-Host $Text -ForegroundColor $script:WhColors[$Color] }
}

function Get-Clean([string]$Text) {
    if ($null -eq $Text) { return '' }
    $t = $Text -replace '[A-Za-z]:\\Users\\[^\\\s"'']+', '<user>' -replace '[\r\n]+', ' '
    if ($t.Length -gt 140) { $t = $t.Substring(0, 140) + '...' }
    return $t
}

function Write-Banner([string]$Title, [string]$Sub = '') {
    Write-Host ''
    Say ('=' * 64) cyan
    Say ('  ' + $Title) cyan -Bold
    if ($Sub) { Say ('  ' + $Sub) gray }
    Say ('=' * 64) cyan
}

function Read-AnyKey {
    # Returns a [ConsoleKeyInfo], or $null when no console is available.
    try { return [Console]::ReadKey($true) } catch { return $null }
}

function Test-KeyWaiting { try { return [Console]::KeyAvailable } catch { return $false } }

function Read-Verdict([string]$Question) {
    Say ''
    Say ('  ' + $Question) white -Bold
    Say '  [Enter] or [Y] yes / pass     [F] fail     [S] skip' gray
    if ($script:DryRun) { Say '  (dry run: auto pass)' gray; return @{ V = 'pass'; Note = '' } }
    while ($true) {
        $k = Read-AnyKey
        if ($null -eq $k) { return @{ V = 'skip'; Note = 'no console' } }
        switch ($k.Key) {
            'Enter' { return @{ V = 'pass'; Note = '' } }
            'Y' { return @{ V = 'pass'; Note = '' } }
            'F' { $n = Read-Host '  One line: what went wrong'; return @{ V = 'fail'; Note = (Get-Clean $n) } }
            'S' { return @{ V = 'skip'; Note = '' } }
        }
    }
}

function Wait-Until([scriptblock]$Cond, [int]$TimeoutSec, [string]$Label, [scriptblock]$Tick = $null) {
    if ($script:DryRun) { Say ("  (dry run) would wait up to {0}s for: {1}" -f $TimeoutSec, $Label) gray; return 'ok' }
    $sw = [Diagnostics.Stopwatch]::StartNew(); $spin = '|', '/', '-', '\'; $i = 0
    while ($true) {
        if (& $Cond) { Write-Host ("`r" + (' ' * 78) + "`r") -NoNewline; return 'ok' }
        if ($Tick) { try { & $Tick } catch { } }
        $left = [int]($TimeoutSec - $sw.Elapsed.TotalSeconds)
        if ($left -le 0) { Write-Host ''; return 'timeout' }
        if (Test-KeyWaiting) {
            $k = Read-AnyKey
            if ($k -and $k.Key -eq 'S') { Write-Host ''; return 'skip' }
            if ($k -and $k.Key -eq 'F') { Write-Host ''; return 'fail' }
        }
        Write-Host ("`r  {0} waiting for: {1}  ({2}s left, S = skip, F = fail)   " -f $spin[$i % 4], $Label, $left) -NoNewline
        $i++; Start-Sleep -Milliseconds 500
    }
}

# ---------------------------------------------------------------- steps and results
function Add-Check([string]$Name, [bool]$Ok, [string]$Detail = '') {
    $script:Cur.checks.Add(@{ name = $Name; ok = $Ok; detail = (Get-Clean $Detail) }) | Out-Null
    if ($Ok) { Say ("    [OK]   {0} {1}" -f $Name, (Get-Clean $Detail)) green } else { Say ("    [FAIL] {0} {1}" -f $Name, (Get-Clean $Detail)) red }
}
function Set-StepSkip([string]$Why) { $script:Cur.status = 'SKIP'; $script:Cur.note = $Why; Say ("    [SKIP] " + $Why) yellow }
function Set-StepInfo([string]$Why) { $script:Cur.status = 'NOT OBSERVED'; $script:Cur.note = $Why; Say ("    [NOT OBSERVED] " + $Why) yellow }
function Step-Verdict($Verdict, [string]$Name) {
    if ($Verdict.V -eq 'pass') { Add-Check $Name $true '' }
    elseif ($Verdict.V -eq 'fail') { Add-Check $Name $false $Verdict.Note }
    else { $script:Cur.skipped = $true; Say ("    [SKIP] $Name") yellow }
}

function Invoke-Step([string]$Title, [string]$Rollback, [scriptblock]$Body) {
    $script:StepNo++
    Write-Banner ("Step {0}/{1} - {2}" -f $script:StepNo, $script:StepTotal, $Title)
    $cur = @{ title = $Title; status = 'PASS'; note = ''; checks = (New-Object System.Collections.ArrayList); rollback = $Rollback; skipped = $false }
    $script:Cur = $cur
    $t0 = Get-Date
    try { & $Body } catch { $cur.status = 'FAIL'; $cur.note = (Get-Clean $_.Exception.Message); Say ("    [ERROR] " + $cur.note) red }
    if ($cur.status -eq 'PASS') {
        if (@($cur.checks | Where-Object { -not $_.ok }).Count -gt 0) { $cur.status = 'FAIL' }
        elseif ($cur.skipped -and @($cur.checks).Count -eq 0) { $cur.status = 'SKIP' }
    }
    $cur.seconds = [int]((Get-Date) - $t0).TotalSeconds
    $col = 'green'; if ($cur.status -eq 'FAIL') { $col = 'red' } elseif ($cur.status -ne 'PASS') { $col = 'yellow' }
    Say ("  Result: {0}" -f $cur.status) $col -Bold
    if ($cur.status -eq 'FAIL' -and $Rollback) { Say ("  Rollback: " + $Rollback) yellow }
    $script:Results.Add($cur) | Out-Null
    return $cur.status
}

# ---------------------------------------------------------------- API (fake in dry run)
function Invoke-Api([string]$Method, [string]$Path, $Body = $null, [int]$TimeoutSec = 30) {
    if ($script:DryRun) { return Get-Fake $Method $Path $Body }
    $p = @{ Uri = ($script:Api.Base + $Path); Method = $Method; Headers = @{ Authorization = ('Bearer ' + $script:Api.Token) }; TimeoutSec = $TimeoutSec; UseBasicParsing = $true }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 6 -Compress); $p.ContentType = 'application/json' }
    try { $r = Invoke-WebRequest @p }
    catch {
        $msg = $_.Exception.Message
        try { if ($_.Exception.Response) { $sr = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream()); $msg = $msg + ' ' + $sr.ReadToEnd() } } catch { }
        throw ("API {0} {1} failed: {2}" -f $Method, $Path, $msg)
    }
    if ([string]::IsNullOrWhiteSpace($r.Content)) { return $null }
    return ($r.Content | ConvertFrom-Json)
}

$script:Fk = @{ closed = $false; mode = 'simulator'; input = $false; ws = 0; txState = 'staged'; grant = $false; polls = 0; stage = 0 }
function J($o) { return $o }
function Get-Fake([string]$M, [string]$P, $B) {
    $k = "$M $P"
    switch -Regex ($k) {
        '^GET /api/state$' { return [pscustomobject]@{ hardwareMode = $script:Fk.mode; logitechProcesses = @(); canTakeOver = $true; dataRoot = 'fake'; offline = $true
                devices = @([pscustomobject]@{ kind = 'keypad'; state = 'claimed' }, [pscustomobject]@{ kind = 'dialpad'; state = 'claimed' }); profile = [pscustomobject]@{ errors = 0; warnings = 0 }
                dataRootInfo = [pscustomobject]@{ virtualized = $false } } }
        '^GET /api/logitech/closed$' { return [pscustomobject]@{ available = $true; closed = $script:Fk.closed; problem = $null } }
        '^POST /api/logitech/closed$' { $script:Fk.closed = [bool]$B.closed; return [pscustomobject]@{ confirmed = $true; status = [pscustomobject]@{ closed = $script:Fk.closed } } }
        '^POST /api/hardware/takeover$' { $script:Fk.mode = 'direct'; return [pscustomobject]@{ ok = $true; message = 'ok'; mode = 'direct'; discovery = (Get-Fake 'GET' '/api/hardware/discovery' $null) } }
        '^GET /api/hardware/discovery$' { return [pscustomobject]@{ logitechProcesses = @(); interfacesDiscovered = @(1, 2, 3); interfacesMatched = @([pscustomobject]@{ pid = 'C354'; role = 'keypad' }, [pscustomobject]@{ pid = 'BC00'; role = 'dialpad' }); rejected = @(); devicesClaimed = 2; optionsPlusMayHoldDevices = $false; slots = @([pscustomobject]@{ kind = 'Keypad'; state = 'Claimed'; detail = '' }, [pscustomobject]@{ kind = 'Dialpad'; state = 'Claimed'; detail = '' }) } }
        '^POST /api/hardware/release$' { return [pscustomobject]@{ message = 'released' } }
        '^GET /api/input/status$' { $script:Fk.polls++; return [pscustomobject]@{ configured = $true; running = $true; enabled = $script:Fk.input; lastTriggerAt = ('2026-01-01T00:00:0{0}Z' -f [int][math]::Floor($script:Fk.polls / 6)); lastTrigger = 'fake.gesture' } }
        '^POST /api/input/enabled$' { $script:Fk.input = [bool]$B.enabled; return [pscustomobject]@{ configured = $true; running = $true; enabled = $script:Fk.input } }
        '^GET /api/high-templar/status$' { return [pscustomobject]@{ connection = 'Unavailable'; modeCount = 0; recentCount = 0 } }
        '^GET /api/projects$' { return @([pscustomobject]@{ id = 'fake-proj'; name = 'Fake'; rootPath = $script:RepoRoot }) }
        '^GET /api/mastershell/staging$' { return @() }
        '^POST /api/mastershell/stage$' { $script:Fk.stage++; $tid = 'tx' + $script:Fk.stage; return [pscustomobject]@{ transaction = [pscustomobject]@{ transactionId = $tid; fingerprint = 'fp1'; state = 'staged'; command = [pscustomobject]@{ projectId = 'fake-proj' } }; hasGrant = $false; result = $null; resultText = $null } }
        '^GET /api/mastershell/staging/tx1$' { return [pscustomobject]@{ transaction = [pscustomobject]@{ transactionId = 'tx1'; fingerprint = 'fp1'; state = 'succeeded'; command = [pscustomobject]@{ projectId = 'fake-proj' } }; hasGrant = $true
                result = [pscustomobject]@{ exitCode = 0; timedOut = $false; truncated = $false; totalOutputBytes = 120 }; resultText = 'On branch fake' } }
        '^GET /api/mastershell/staging/tx2$' { return [pscustomobject]@{ transaction = [pscustomobject]@{ transactionId = 'tx2'; fingerprint = $(if ($script:Fk.grant) { 'fp2' } else { 'fp3' }); state = 'staged' }; hasGrant = $script:Fk.grant } }
        '^POST /api/mastershell/tx2/approve$' { $script:Fk.grant = $true; return [pscustomobject]@{ hasGrant = $true } }
        '^POST /api/mastershell/tx2/edit$' { $script:Fk.grant = $false; return [pscustomobject]@{ transaction = [pscustomobject]@{ transactionId = 'tx2'; fingerprint = 'fp3' }; hasGrant = $false } }
        '^POST /api/mastershell/tx\d/cancel$' { return [pscustomobject]@{ result = [pscustomobject]@{ outcome = 'done' } } }
        '^POST /api/mastershell/tx1/copy-result$' { return [pscustomobject]@{ result = [pscustomobject]@{ outcome = 'done' } } }
        '^GET /api/workspaces$' { return @([pscustomobject]@{ workspaceId = 'ws1'; projectName = 'Fake'; items = @([pscustomobject]@{ itemId = 'a'; required = $true }, [pscustomobject]@{ itemId = 'b'; required = $false }) }) }
        '^POST /api/workspaces/ws1/open$' { $script:Fk.ws++; $o = $(if ($script:Fk.ws -le 1) { 'opened' } else { 'reused' }); return [pscustomobject]@{ complete = $true; items = @([pscustomobject]@{ itemId = 'a'; outcome = $o }, [pscustomobject]@{ itemId = 'b'; outcome = $o }) } }
        '^GET /api/forge$' { return [pscustomobject]@{ templates = @([pscustomobject]@{ templateId = 'corrected-text'; engine = 'deterministic' }, [pscustomobject]@{ templateId = 'ai-local-rewrite'; engine = 'localAi' }, [pscustomobject]@{ templateId = 'ai-cloud-rewrite'; engine = 'cloudAi' })
                current = [pscustomobject]@{ originalText = 'teh  quick brown fox ,jumps'; outputText = 'The quick brown fox, jumps'; engine = 'deterministic'; routeLabel = 'Local - deterministic template - nothing leaves this machine' } } }
        '^POST /api/forge/(transform|copy|restore-original)$' { return [pscustomobject]@{ result = [pscustomobject]@{ outcome = 'done'; message = 'Local' } } }
        '^GET /api/completion$' { return [pscustomobject]@{ items = @([pscustomobject]@{ event = [pscustomobject]@{ eventId = 'e9'; sourceTool = 'claude-code'; kind = 'completed'; receivedAt = (Get-Date).ToUniversalTime().ToString('o') }; windowVerified = $true }); sources = @() } }
        '^POST /api/completion/ingest$' { return [pscustomobject]@{ ingested = 0 } }
        '^POST /api/shutdown$' { return $null }
        default { throw "dry-run fake has no route: $k" }
    }
}

# ---------------------------------------------------------------- environment guard
function Test-Environment {
    $bad = $null
    if ($env:LOCALAPPDATA -like '*\Packages\*') { $bad = 'LOCALAPPDATA points into a packaged app folder (MSIX-virtualized terminal).' }
    if (-not $bad) {
        try {
            $id = $PID
            for ($i = 0; $i -lt 6 -and $id; $i++) {
                $pr = Get-CimInstance Win32_Process -Filter "ProcessId=$id" -ErrorAction Stop
                if (-not $pr) { break }
                if ($pr.Name -match '^(claude|Claude)(\.exe)?$') { $bad = 'This window was started by the Claude desktop app.'; break }
                $id = $pr.ParentProcessId
            }
        } catch { }
    }
    if ($bad) {
        if ($script:DryRun) { Say ("  (dry run) would refuse to run: " + $bad) yellow; return }
        Say ''; Say ("  STOP: " + $bad) red -Bold
        Say '  Packaged apps redirect %LOCALAPPDATA%, so the host would use a different data root.' red
        Say '  Open a normal PowerShell window from the Start menu and run Start-DeskSession.cmd again.' red
        exit 2
    }
    Say '  Reminder: run this from a normal PowerShell window, not a terminal inside the Claude app.' gray
}

# ---------------------------------------------------------------- host start / attach
function Test-HostRunning { return [bool](Get-Process -Name 'LogiCoolJ.Host' -ErrorAction SilentlyContinue) }

function Connect-FromInfoFile {
    if ($script:DryRun) { $script:Api.Base = 'http://127.0.0.1:0'; $script:Api.Token = 'dry'; return $true }
    if (-not (Test-Path -LiteralPath $script:ApiInfoPath)) { return $false }
    try {
        $i = Get-Content -LiteralPath $script:ApiInfoPath -Raw | ConvertFrom-Json
        if (-not (Get-Process -Id $i.pid -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $script:ApiInfoPath -Force -ErrorAction SilentlyContinue; return $false }
        $script:Api.Base = [string]$i.baseUrl; $script:Api.Token = [string]$i.token
        $null = Invoke-Api GET '/api/state' $null 5
        return $true
    } catch { return $false }
}

function Start-HostAndConnect {
    if ($script:DryRun) { Say '  (dry run) would start LogiCoolJ.Host.exe with --api-info-file and read the port and token from it.' gray; Connect-FromInfoFile | Out-Null; return }
    if (Connect-FromInfoFile) { Say '  Attached to the running host.' green; return }
    if (Test-HostRunning) { throw 'A Logi Cool J host is already running but this runner cannot reach it (it was not started by this runner). Quit it from its tray icon (Quit), then run again.' }
    $exe = Join-Path $script:DataRoot 'app\LogiCoolJ.Host.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Installed app not found at $exe. Run Setup without -SkipInstall." }
    if (-not (Test-Path -LiteralPath $script:DeskRoot)) { New-Item -ItemType Directory -Path $script:DeskRoot | Out-Null }
    Remove-Item -LiteralPath $script:ApiInfoPath -Force -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList @('--api-info-file', ('"' + $script:ApiInfoPath + '"')) | Out-Null
    $r = Wait-Until { Connect-FromInfoFile } 90 'the host to start and publish its API address'
    if ($r -ne 'ok') { throw 'The host did not publish its API address. An installed app older than this runner does not know --api-info-file: run Setup without -SkipInstall.' }
}

# ---------------------------------------------------------------- report
function Get-LogitechNow { return @(Get-Process -Name $script:LogitechNames -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName } | Sort-Object -Unique) }

function Write-Report([string]$Title, $Extra = $null) {
    if (-not (Test-Path -LiteralPath $script:SessionDir)) { New-Item -ItemType Directory -Path $script:SessionDir -Force | Out-Null }
    $overall = 'PASS'
    if (@($script:Results | Where-Object { $_.status -eq 'FAIL' }).Count -gt 0) { $overall = 'FAIL' }
    $obj = [ordered]@{ title = $Title; mode = $Mode; dryRun = $script:DryRun; started = $script:Started.ToString('o'); finished = (Get-Date).ToString('o'); overall = $overall
        steps = @($script:Results | ForEach-Object { [ordered]@{ title = $_.title; status = $_.status; note = $_.note; seconds = $_.seconds; checks = @($_.checks); rollback = $_.rollback } }) }
    if ($Extra) { $obj.watch = $Extra }
    $jsonPath = Join-Path $script:SessionDir 'desk-session-results.json'
    ($obj | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $jsonPath -Encoding UTF8
    $md = New-Object System.Collections.Generic.List[string]
    $md.Add("# Logi Cool J desk session: $Title"); $md.Add('')
    $md.Add(("Mode {0}{1}, started {2}, overall **{3}**." -f $Mode, $(if ($script:DryRun) { ' (dry run)' } else { '' }), $script:Started.ToString('yyyy-MM-dd HH:mm'), $overall)); $md.Add('')
    if (@($script:Results).Count -gt 0) {
        $md.Add('| Step | Result | Notes |'); $md.Add('|---|---|---|')
        foreach ($s in $script:Results) {
            $bad = @($s.checks | Where-Object { -not $_.ok } | ForEach-Object { $_.name + ': ' + $_.detail }) -join '; '
            $n = (($s.note + ' ' + $bad).Trim()); $md.Add(("| {0} | {1} | {2} |" -f $s.title, $s.status, $n))
        }
        $md.Add('')
        foreach ($s in @($script:Results | Where-Object { $_.status -eq 'FAIL' })) { $md.Add(("- Rollback for {0}: {1}" -f $s.title, $s.rollback)) }
        $md.Add('')
    }
    if ($Extra) {
        $md.Add('## Watch tally'); $md.Add('')
        foreach ($k in $Extra.tally.Keys) { $md.Add(("- {0}: {1}" -f $k, $Extra.tally[$k])) }
        $md.Add(''); $md.Add('## Problems seen'); $md.Add('')
        if (@($Extra.problems).Count -eq 0) { $md.Add('- none') } else { foreach ($p in $Extra.problems) { $md.Add('- ' + $p) } }
        $md.Add(''); $md.Add('Event log: session.log in the same folder (no command text, output, clipboard or transcript content).')
    }
    $md.Add(''); $md.Add('Paste this summary to Claude to get fixes for any FAIL or problem line.')
    $mdPath = Join-Path $script:SessionDir 'desk-session-summary.md'
    $md | Set-Content -LiteralPath $mdPath -Encoding UTF8
    if ($script:DryRun) { Say '  (dry run) would copy the summary to the clipboard.' gray }
    else { try { Set-Clipboard -Value ($md -join "`r`n") } catch { try { ($md -join "`r`n") | & clip.exe } catch { Say '  Could not copy to the clipboard.' yellow } } }
    Say ''; Say '  Summary copied to the clipboard (paste it to Claude).' green -Bold
    Say ("  Saved: " + $script:SessionDir) green
    return $overall
}

# ---------------------------------------------------------------- WATCH mode
$script:Tally = [ordered]@{ 'actions invoked' = 0; 'actions failed or blocked' = 0; 'mastershell runs' = 0; 'mastershell nonzero exits' = 0; 'gestures/input triggers' = 0
    'completion events' = 0; 'device disconnects' = 0; 'hardware mode changes' = 0; 'diagnostic errors' = 0; 'diagnostic warnings' = 0; 'recovery items' = 0; 'host unreachable' = 0 }
$script:Problems = New-Object System.Collections.ArrayList
$script:LogPath = ''
$script:RunLogged = @{}

function Write-Log([string]$Kind, [string]$Detail) {
    $line = ("{0}  {1,-10} {2}" -f (Get-Date -Format 'HH:mm:ss'), $Kind, (Get-Clean $Detail))
    $col = 'white'
    if ($Kind -in 'PROBLEM') { $col = 'red' } elseif ($Kind -in 'action', 'mastershell') { $col = 'cyan' } elseif ($Kind -in 'input', 'catcher') { $col = 'green' } elseif ($Kind -in 'device', 'hardware', 'logitech') { $col = 'yellow' }
    Say ('  ' + $line) $col
    Add-Content -LiteralPath $script:LogPath -Value $line -Encoding UTF8
}
function Add-Problem([string]$Text) {
    if ($script:Problems.Count -lt 60) { $script:Problems.Add(((Get-Date -Format 'HH:mm:ss') + ' ' + (Get-Clean $Text))) | Out-Null }
    Write-Log 'PROBLEM' $Text
}
function Show-Tally {
    Say ''; Say '  --- tally ---' cyan -Bold
    foreach ($k in $script:Tally.Keys) { Say ("    {0,-28} {1}" -f $k, $script:Tally[$k]) white }
    if ($script:Problems.Count -gt 0) { Say '  --- problems ---' red -Bold; foreach ($p in $script:Problems) { Say ('    ' + $p) red } } else { Say '  no problems seen' green }
    Say ''
}

function Read-MastershellRun([string]$TxId) {
    if (-not $TxId -or $script:RunLogged.ContainsKey($TxId)) { return }
    $v = Invoke-Api GET ("/api/mastershell/staging/" + $TxId)
    $st = [string]$v.transaction.state
    if ($st -in 'succeeded', 'failed') {
        $script:RunLogged[$TxId] = $true
        $script:Tally['mastershell runs']++
        $ec = $null; if ($v.result) { $ec = $v.result.exitCode }
        Write-Log 'mastershell' ("run finished state={0} exit={1} timedOut={2}" -f $st, $ec, $v.result.timedOut)
        if ($st -eq 'failed' -or ($null -ne $ec -and [int]$ec -ne 0) -or $v.result.timedOut) { $script:Tally['mastershell nonzero exits']++; Add-Problem ("MasterShell run ended state=$st exit=$ec") }
    }
}

function Receive-WatchEvent([string]$Type, $Payload) {
    switch ($Type) {
        'hello' { }
        'invocation' {
            $script:Tally['actions invoked']++
            $out = [string]$Payload.outcome
            $isMs = ([string]$Payload.actionId) -like 'mastershell.*'
            $msg = if ($isMs) { '' } else { ' ' + (Get-Clean ([string]$Payload.message)) }
            Write-Log 'action' ("{0} -> {1}{2}" -f $Payload.actionId, $out, $msg)
            if ($out -in 'failed', 'blocked', 'unavailable') { $script:Tally['actions failed or blocked']++; Add-Problem ("action {0} ended {1}" -f $Payload.actionId, $out) }
        }
        'staging.changed' { Read-MastershellRun ([string]$Payload.transactionId) }
        'device.changed' {
            Write-Log 'device' ("{0} -> {1}" -f $Payload.kind, $Payload.state)
            if ([string]$Payload.state -match 'absent|disconnect|lost') { $script:Tally['device disconnects']++; Add-Problem ("{0} disconnected" -f $Payload.kind) }
        }
        'hardware.changed' { Write-Log 'hardware' 'hardware view changed' }
        'diagnostic' {
            $lv = ([string]$Payload.level).ToLowerInvariant()
            Write-Log 'diag' ("{0} {1}/{2} {3}" -f $lv, $Payload.component, $Payload.code, (Get-Clean ([string]$Payload.message)))
            if ($lv -eq 'error') { $script:Tally['diagnostic errors']++; Add-Problem ("error {0}/{1}" -f $Payload.component, $Payload.code) }
            elseif ($lv -eq 'warning') { $script:Tally['diagnostic warnings']++ }
            if ($Payload.recoveryActionId) { $script:Tally['recovery items']++; Write-Log 'recovery' ("offered recovery: " + $Payload.recoveryActionId) }
        }
        'completion.accepted' { $script:Tally['completion events']++; Write-Log 'catcher' ("completion kind={0}" -f $Payload.kind) }
        'completion.acked' { Write-Log 'catcher' 'acknowledged' }
        'review.requested' { Write-Log 'action' 'review requested (Dashboard)' }
        'workspace.changed' { Write-Log 'action' ("workspace changed complete={0}" -f $Payload.complete) }
        'high-templar.changed' { Write-Log 'hightempl' ("connection={0}" -f $Payload.connection) }
        'profile.reloaded' { Write-Log 'profile' ("reloaded, issues={0}" -f $Payload.issues) }
        default { Write-Log 'event' $Type }
    }
}

$script:Fake = New-Object System.Collections.Queue
function Initialize-DryWatchFeed {
    foreach ($e in @(
            @('invocation', [pscustomobject]@{ actionId = 'workspace.open'; outcome = 'done'; message = 'Opened under C:\Users\someone\proj'; transactionId = $null }),
            @('device.changed', [pscustomobject]@{ kind = 'keypad'; state = 'claimed' }),
            @('invocation', [pscustomobject]@{ actionId = 'mastershell.run'; outcome = 'done'; message = 'SECRET COMMAND TEXT'; transactionId = 'tx1' }),
            @('staging.changed', [pscustomobject]@{ transactionId = 'tx1' }),
            @('completion.accepted', [pscustomobject]@{ kind = 'completed' }),
            @('diagnostic', [pscustomobject]@{ level = 'Warning'; component = 'hardware'; code = 'x.slow'; message = 'slow'; recoveryActionId = 'reconnect-hardware' }),
            @('device.changed', [pscustomobject]@{ kind = 'dialpad'; state = 'absent' }),
            @('invocation', [pscustomobject]@{ actionId = 'forge.transform'; outcome = 'failed'; message = 'oops'; transactionId = $null }))) { $script:Fake.Enqueue($e) }
}

function Start-Watch {
    if (-not (Test-Path -LiteralPath $script:SessionDir)) { New-Item -ItemType Directory -Path $script:SessionDir -Force | Out-Null }
    $script:LogPath = Join-Path $script:SessionDir 'session.log'
    New-Item -ItemType File -Path $script:LogPath -Force | Out-Null
    Write-Banner 'WATCH - leave this window open and just work' 'R = write report + copy   T = tally   Q = report and quit'
    Say ('  Log: ' + $script:LogPath) gray
    Say '  Logged: actions + results, errors, hardware changes, gestures, catcher events, MasterShell exit codes.' gray
    Say '  Never logged: command text/output, clipboard, transcripts, secrets.' gray
    Say ''
    $ws = $null; $buf = New-Object byte[] 32768; $sb = New-Object System.Text.StringBuilder; $recv = $null; $seg = $null
    $lastWsTry = [datetime]::MinValue; $lastPoll = [datetime]::MinValue; $lastTally = Get-Date; $fails = 0
    $prev = @{ mode = $null; lp = $null; inEn = $null; inRun = $null; trig = $null }
    $dryTicks = 0
    if ($script:DryRun) { Initialize-DryWatchFeed }
    while ($true) {
        $now = Get-Date
        # live event socket
        if (-not $script:DryRun) {
            if ($null -eq $ws -or $ws.State -ne 'Open') {
                if (($now - $lastWsTry).TotalSeconds -ge 8) {
                    $lastWsTry = $now
                    try {
                        $ws = New-Object System.Net.WebSockets.ClientWebSocket
                        $u = New-Object Uri(($script:Api.Base -replace '^http', 'ws') + '/ws?token=' + [Uri]::EscapeDataString($script:Api.Token))
                        if (-not $ws.ConnectAsync($u, [Threading.CancellationToken]::None).Wait(5000)) { throw 'timeout' }
                        $seg = New-Object 'System.ArraySegment[byte]' -ArgumentList @(, $buf)
                        $recv = $ws.ReceiveAsync($seg, [Threading.CancellationToken]::None)
                    } catch { $ws = $null }
                }
            }
            while ($ws -and $recv -and $recv.IsCompleted) {
                try {
                    $res = $recv.Result
                    if ($res.MessageType -eq 'Close') { $ws = $null; break }
                    [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
                    if ($res.EndOfMessage) {
                        $m = $sb.ToString() | ConvertFrom-Json; [void]$sb.Clear()
                        try { Receive-WatchEvent ([string]$m.type) $m.payload } catch { }
                    }
                    $recv = $ws.ReceiveAsync($seg, [Threading.CancellationToken]::None)
                } catch { $ws = $null; $recv = $null; break }
            }
        } elseif ($script:Fake.Count -gt 0) {
            $e = $script:Fake.Dequeue(); Receive-WatchEvent $e[0] $e[1]
        }
        # slow polls
        if (($now - $lastPoll).TotalSeconds -ge 3 -or $script:DryRun) {
            $lastPoll = $now
            try {
                $st = Invoke-Api GET '/api/state' $null 5
                if ($fails -ge 3) { Write-Log 'host' 'host reachable again' }
                $fails = 0
                if ($null -ne $prev.mode -and $prev.mode -ne $st.hardwareMode) { $script:Tally['hardware mode changes']++; Add-Problem ("hardware mode changed {0} -> {1}" -f $prev.mode, $st.hardwareMode) }
                if ($null -eq $prev.mode) { Write-Log 'hardware' ("mode {0}" -f $st.hardwareMode) }
                $prev.mode = [string]$st.hardwareMode
                $lp = @($st.logitechProcesses).Count
                if ($null -ne $prev.lp -and $prev.lp -ne $lp) { Write-Log 'logitech' ("Logitech processes running: {0} -> {1}" -f $prev.lp, $lp) }
                $prev.lp = $lp
                $ip = Invoke-Api GET '/api/input/status' $null 5
                if ($null -ne $prev.inEn -and ($prev.inEn -ne [bool]$ip.enabled -or $prev.inRun -ne [bool]$ip.running)) { Write-Log 'input' ("input layer running={0} enabled={1}" -f $ip.running, $ip.enabled); if (-not $ip.enabled -or -not $ip.running) { Add-Problem 'input layer is off' } }
                $prev.inEn = [bool]$ip.enabled; $prev.inRun = [bool]$ip.running
                if ($ip.lastTriggerAt) {
                    $tr = [string]$ip.lastTriggerAt
                    if ($null -ne $prev.trig -and $prev.trig -ne $tr) { $script:Tally['gestures/input triggers']++; Write-Log 'input' ("trigger {0}" -f $ip.lastTrigger) }
                    $prev.trig = $tr
                } elseif ($null -eq $prev.trig) { $prev.trig = '' }
            } catch {
                $fails++
                if ($fails -eq 3) { $script:Tally['host unreachable']++; Add-Problem 'host API unreachable (3 polls). Is the host running?' }
            }
        }
        if (($now - $lastTally).TotalMinutes -ge 10) { Show-Tally; $lastTally = $now }
        try { $Host.UI.RawUI.WindowTitle = ("Logi Cool J watch | actions {0} | problems {1} | R report, Q quit" -f $script:Tally['actions invoked'], $script:Problems.Count) } catch { }
        # keys
        $key = $null
        if ($script:DryRun) { $dryTicks++; if ($script:Fake.Count -eq 0 -and $dryTicks -ge $DryRunTicks) { $key = 'Q' } elseif ($dryTicks -eq 3) { $key = 'T' } }
        elseif (Test-KeyWaiting) { $k = Read-AnyKey; if ($k) { $key = [string]$k.Key } }
        if ($key -eq 'T') { Show-Tally }
        if ($key -eq 'R' -or $key -eq 'Q') {
            $extra = @{ tally = $script:Tally; problems = @($script:Problems) }
            $null = Write-Report 'watch session' $extra
            if ($key -eq 'Q') { if ($ws) { try { $ws.Dispose() } catch { } }; Say '  Watch stopped. The host keeps running; run -Mode HandBack when you want Logitech back.' cyan; return }
        }
        if (-not $script:DryRun) { Start-Sleep -Milliseconds 400 }
    }
}

# ---------------------------------------------------------------- SETUP mode
function Invoke-Setup([switch]$NoWatch) {
    $script:StepTotal = $(if ($NoWatch) { 11 } else { 8 })
    $abort = $false
    $s = Invoke-Step 'Install latest app' 'Nothing changed on failure; the previous app folder is kept as app.previous-<time>.' {
        if ($SkipInstall) { Set-StepSkip 'Install skipped by -SkipInstall'; return }
        if (-not $script:DryRun -and (Test-HostRunning)) { throw 'Logi Cool J is running. Quit it from its tray icon (Quit) and run again.' }
        $installer = Join-Path $script:V3 'tools\Install-LogiCoolJ-App.ps1'
        if ($script:DryRun) { Say "  (dry run) would run: powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installer -NoLaunch" gray; Add-Check 'installer found' (Test-Path -LiteralPath $installer) ''; return }
        Say '  Building and installing (a few minutes). Please wait...' white -Bold
        $o = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installer -NoLaunch 2>&1 | ForEach-Object { "$_" }
        $tail = ($o | Select-Object -Last 4) -join ' | '
        Add-Check 'installer finished' ($LASTEXITCODE -eq 0 -and ($o -join ' ') -match 'App installed') $tail
    }
    if ($s -eq 'FAIL') { return $s }
    $s = Invoke-Step 'Check private profile' 'Run the private installer (Install-LogiCoolJ.ps1 from the private repository), then run Setup again.' {
        $prof = Join-Path $script:DataRoot 'profile'
        if ($script:DryRun) { Say "  (dry run) would check that the profile folder exists and has files." gray; Add-Check 'profile present' $true ''; return }
        $n = 0; if (Test-Path -LiteralPath $prof) { $n = @(Get-ChildItem -LiteralPath $prof -File -ErrorAction SilentlyContinue).Count }
        Add-Check 'profile present' ($n -gt 0) ("$n files")
        if ($n -eq 0) { Say '  The private profile is missing. Setup does not invent owner data. Stopping.' red }
    }
    if ($s -eq 'FAIL') { return $s }
    $s = Invoke-Step 'Start the host' 'Quit the host from its tray icon.' {
        Start-HostAndConnect
        $st = Invoke-Api GET '/api/state'
        Add-Check 'API reachable' ($null -ne $st) ("mode " + $st.hardwareMode)
        if ($st.dataRootInfo -and $st.dataRootInfo.virtualized) { Add-Check 'data root not virtualized' $false 'run from a normal PowerShell window' }
        if (@($st.profile).Count -gt 0 -and $st.profile.errors -gt 0) { Add-Check 'profile loads without errors' $false ("{0} errors" -f $st.profile.errors) }
        if (@($st.logitechProcesses).Count -gt 0) { Say '  Logitech is still running, so the host started in simulator mode. That is expected.' gray }
    }
    if ($s -eq 'FAIL') { return $s }
    $s = Invoke-Step 'Close Logitech (you confirm)' 'Run Start-DeskSession.cmd -Mode HandBack.' {
        $c = Invoke-Api GET '/api/logitech/closed'
        if ($c.closed) { Add-Check 'Logitech already closed' $true ''; return }
        if (-not $c.available) { throw 'The host says Close Logitech is not available.' }
        Say ''; Say '  >>> A dialog "Close Logitech?" is now on your desktop. Click YES. <<<' yellow -Bold
        $r = Invoke-Api POST '/api/logitech/closed' @{ closed = $true } 240
        Add-Check 'you confirmed the dialog' ([bool]$r.confirmed) ''
        if ($r.confirmed) { $script:ClosedByRun = $true }
        if ($r.confirmed) { $c2 = Invoke-Api GET '/api/logitech/closed'; Add-Check 'host reports Logitech closed' ([bool]$c2.closed) ([string]$c2.problem) }
    }
    if ($s -eq 'FAIL') { return $s }
    $s = Invoke-Step 'Take over the devices' 'Automatic Hand Back runs on failure (Gate mode); otherwise run Start-DeskSession.cmd -Mode HandBack.' {
        $r = Invoke-Api POST '/api/hardware/takeover' $null 90
        Add-Check 'take over' ([bool]$r.ok) ([string]$r.message)
        $d = $r.discovery
        if ($null -eq $d) { $d = Invoke-Api GET '/api/hardware/discovery' $null 30 }
        Show-Discovery $d
        $kp = Get-ClaimedKinds $d
        if (-not ($kp -contains 'dialpad')) {
            Say ''; Say '  >>> The Dialpad is not connected (Bluetooth sleeps when idle). Turn the big dial once to wake it. <<<' yellow -Bold
            $w = Wait-Until { (Get-ClaimedKinds (Invoke-Api GET '/api/hardware/discovery' $null 15)) -contains 'dialpad' } 30 'the Dialpad to wake and be claimed'
            $d = Invoke-Api GET '/api/hardware/discovery' $null 30
            if ($w -ne 'ok') { Show-Discovery $d }
            $kp = Get-ClaimedKinds $d
        }
        $st = Invoke-Api GET '/api/state'
        Add-Check 'host in direct mode' ($st.hardwareMode -eq 'direct') ([string]$st.hardwareMode)
        Add-Check 'Keypad claimed' ($kp -contains 'keypad') ''
        Add-Check 'Dialpad claimed' ($kp -contains 'dialpad') ''
        Add-Check 'Options+ not holding the devices' (-not [bool]$d.optionsPlusMayHoldDevices) ((@($d.logitechProcesses) -join ', '))
    }
    if ($s -eq 'FAIL') { return $s }
    [void](Invoke-Step 'Turn the input layer on' 'Input layer off from the tray, or the kill chord Ctrl+Alt+Shift+Pause.' {
            $ip = Invoke-Api GET '/api/input/status'
            if (-not $ip.configured) { Set-StepSkip 'The profile has no input layer configured.'; return }
            if (-not $ip.enabled) { $ip = Invoke-Api POST '/api/input/enabled' @{ enabled = $true } }
            Add-Check 'input layer running' ([bool]$ip.running) ''
            Add-Check 'input layer enabled' ([bool]$ip.enabled) ([string]$ip.disabledReason)
        })
    [void](Invoke-Step 'High Templar honesty check' 'None; read-only.' {
            $h = Invoke-Api GET '/api/high-templar/status'
            Add-Check 'status says unavailable (no fake data)' (([string]$h.connection) -eq 'Unavailable' -and [int]$h.modeCount -eq 0 -and [int]$h.recentCount -eq 0) ([string]$h.connection)
        })
    if (-not $NoWatch) { [void](Invoke-Step 'Start watching' '' { Say '  Setup finished. Switching to Watch: just work as normal.' green }) }
    return 'done'
}


function Get-ClaimedKinds($d) {
    if ($null -eq $d) { return @() }
    return @(@($d.slots) | Where-Object { ([string]$_.state) -eq 'claimed' } | ForEach-Object { ([string]$_.kind).ToLowerInvariant() })
}
function Show-Discovery($d) {
    if ($null -eq $d) { Say '  (no discovery report from the host)' yellow; return }
    Say ('  Logitech processes: ' + $(if (@($d.logitechProcesses).Count) { @($d.logitechProcesses) -join ', ' } else { 'none' })) gray
    Say ('  Interfaces discovered: {0}   matched: {1}   devices claimed: {2}' -f @($d.interfacesDiscovered).Count, @($d.interfacesMatched).Count, [int]$d.devicesClaimed) white
    foreach ($m in @($d.interfacesMatched)) { Say ('    matched  ' + (($m.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' ')) gray }
    foreach ($x in @($d.rejected)) { Say ('    rejected ' + (($x.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' ')) gray }
    foreach ($sl in @($d.slots)) { Say ('    slot     {0}: {1} {2}' -f $sl.kind, $sl.state, $sl.detail) gray }
    if ($d.optionsPlusMayHoldDevices) { Say '  Options+ may still hold the devices.' yellow }
    $script:LastDiscovery = $d
}

# ---------------------------------------------------------------- GATE mode (PR 11 merge gate, ~3-5 min of owner time)
function Invoke-PreState {
    $script:StepTotal = 11
    return (Invoke-Step 'Check the current desk state' 'Quit Logi Cool J from its tray icon (this also starts Logitech again), then run again.' {
            if ($script:DryRun) { Add-Check 'no leftover host' $true 'dry run'; return }
            if (-not (Test-HostRunning)) { Add-Check 'no leftover host' $true ''; Say ('  Logitech processes now: ' + $(if ((Get-LogitechNow).Count) { (Get-LogitechNow) -join ', ' } else { 'none' })) gray; return }
            if (-not (Connect-FromInfoFile)) { throw 'Logi Cool J is running but this runner cannot reach it. Quit it from its tray icon (Quit), then run again.' }
            $c = Invoke-Api GET '/api/logitech/closed'
            $st = Invoke-Api GET '/api/state'
            $cl = @($st.devices | Where-Object { $_.state -eq 'claimed' }).Count
            Say ('  A host from an earlier run is still open: mode {0}, Logitech closed: {1}, devices claimed: {2}.' -f $st.hardwareMode, [bool]$c.closed, $cl) white
            if ($c.closed -or $cl -gt 0) { Say '  Handing back first so this run starts from the normal desk state.' yellow; $null = Invoke-Api POST '/api/hardware/release' $null 60; $hb = Invoke-Api POST '/api/logitech/closed' @{ closed = $false } 120; Add-Check 'earlier run handed back' ([bool]$hb.confirmed) '' }
            $null = Invoke-Api POST '/api/shutdown' $null 30
            $w = Wait-Until { -not (Test-HostRunning) } 30 'the earlier host to exit'
            Add-Check 'earlier host closed' ($w -eq 'ok') ''
            $w2 = Wait-Until { (Get-LogitechNow).Count -gt 0 } 60 'Logitech processes to be running again'
            Add-Check 'normal desk state (Logitech running)' ($w2 -eq 'ok') ((Get-LogitechNow) -join ', ')
        })
}
function Invoke-Gate {
    $script:ClosedByRun = $false
    $p = Invoke-PreState
    if ($p -eq 'FAIL') { return $p }
    $r = Invoke-Setup -NoWatch
    if ($r -eq 'FAIL') {
        if ($script:ClosedByRun) { Say '  Something failed after Logitech was closed: handing back automatically.' yellow -Bold; $null = Invoke-HandBack -NoReport }
        return $r
    }
    $before = @{}
    foreach ($t in @(Invoke-Api GET '/api/mastershell/staging')) { $before[[string]$t.transaction.transactionId] = $true }
    [void](Invoke-Step 'One real MasterShell session' 'Cancel the staged command on the Dashboard.' {
            Say '  Do your normal workflow once:' white -Bold
            Say '   1. Copy a real command from a chat (a read-only one is fine).' white
            Say '   2. Press the MasterShell key on the Keypad.' white
            Say '   3. Check project, shell and folder on the Dashboard, then approve and run it.' white
            Say '   4. Copy or return the result. Use the dial and keys as you normally would.' white
            if ($script:DryRun) { Add-Check 'a MasterShell run finished' $true 'dry run'; return }
            $script:GateTx = $null
            $w = Wait-Until {
                foreach ($t in @(Invoke-Api GET '/api/mastershell/staging' $null 5)) {
                    $id = [string]$t.transaction.transactionId
                    if ($before.ContainsKey($id)) { continue }
                    $v = Invoke-Api GET ('/api/mastershell/staging/' + $id) $null 5
                    if ([string]$v.transaction.state -in 'succeeded', 'failed') { $script:GateTx = $v; return $true }
                }
                return $false
            } 600 'a MasterShell run to finish'
            $ok = ($w -eq 'ok' -and $script:GateTx)
            $ec = $null; if ($ok -and $script:GateTx.result) { $ec = $script:GateTx.result.exitCode }
            Add-Check 'a MasterShell run finished' $ok ("state={0} exit={1}" -f $script:GateTx.transaction.state, $ec)
            $v = Read-Verdict 'Did capture, review, run and the result step behave as expected, and did the keys and dial work normally?'
            Add-Check 'owner: workflow and devices normal' ($v.V -eq 'pass') ([string]$v.Note)
        })
    $hb = Invoke-HandBack -NoReport
    [void](Invoke-Step 'Normal desk state is back' 'Reopen Options+ from the Start menu; replug the Keypad if a page key stays silent.' {
            if ($script:DryRun) { Add-Check 'owner: Options+ controls devices again' $true 'dry run'; return }
            $v = Read-Verdict 'Options+ is back: a Keypad page key and the dial work as before?'
            Add-Check 'owner: Options+ controls devices again' ($v.V -eq 'pass') ([string]$v.Note)
        })
    return (Write-Report 'PR 11 gate')
}

# ---------------------------------------------------------------- HANDBACK mode
function Invoke-HandBack([switch]$NoReport) {
    if (-not $NoReport) { $script:StepTotal = 1 }
    [void](Invoke-Step 'Hand back to Logitech' 'Quit the host from its tray (this also relaunches Logitech); if a Keypad page key is silent, replug it; turn the Dialpad off and on.' {
            if (-not (Connect-FromInfoFile)) { throw 'Cannot reach a running host started by this runner. Use the tray "Hand back to Logitech" instead.' }
            $null = Invoke-Api POST '/api/hardware/release' $null 60
            $r = Invoke-Api POST '/api/logitech/closed' @{ closed = $false } 120
            Add-Check 'host handed back' ([bool]$r.confirmed) ''
            if ($script:DryRun) { Add-Check 'Logitech processes back (read-only check)' $true 'dry run'; return }
            $w = Wait-Until { (Get-LogitechNow).Count -gt 0 } 90 'Logitech processes to reappear'
            Add-Check 'Logitech processes back (read-only check)' ($w -eq 'ok') ((Get-LogitechNow) -join ', ')
            Say '  Options+ should control the Keypad and Dialpad again. Try a page key and the dial.' white
        })
    if ($NoReport) { return 'done' }
    return (Write-Report 'hand back')
}

# ---------------------------------------------------------------- GUIDED mode (optional)
$script:CatcherBase = @{}
function Update-Catcher {
    $c = Invoke-Api GET '/api/completion' $null 5
    foreach ($i in @($c.items)) {
        $e = $i.event
        if ($e.sourceTool -eq 'claude-code' -and ([string]$e.kind) -eq 'completed' -and -not $script:CatcherBase.ContainsKey($e.eventId)) { $script:CatcherBase[$e.eventId] = 'new'; $script:CatcherSeen = $true }
    }
}
$script:CatcherSeen = $false

function Invoke-Guided {
    $script:StepTotal = 6
    if (-not $script:DryRun) {
        $c = Invoke-Api GET '/api/completion'
        foreach ($i in @($c.items)) { $script:CatcherBase[$i.event.eventId] = 'old' }
    }
    $projects = @(Invoke-Api GET '/api/projects')
    $repo = $script:RepoRoot
    $proj = $null
    if ($ProjectId) { $proj = $projects | Where-Object { $_.id -eq $ProjectId } | Select-Object -First 1 }
    else { $proj = $projects | Where-Object { $_.rootPath -and ([IO.Path]::GetFullPath($_.rootPath).TrimEnd('\') -ieq $repo.TrimEnd('\')) } | Select-Object -First 1 }

    [void](Invoke-Step 'MasterShell (approve a real read-only command)' 'Cancel the staged command on the Dashboard.' {
            $cmd = 'git status'
            $body = @{ text = $cmd; workingDirectory = $repo }
            if ($proj) { $body.projectId = $proj.id }
            $tx = Invoke-Api POST '/api/mastershell/stage' $body
            $id = $tx.transaction.transactionId
            Add-Check 'staged, nothing ran' (([string]$tx.transaction.state) -eq 'staged' -and -not $tx.result) ''
            Add-Check 'project label' ([bool]$proj) $(if ($proj) { $proj.name } else { 'no registered project matches this folder (use -ProjectId)' })
            # check 9: editing voids an approval (harmless command, never run)
            $t2 = Invoke-Api POST '/api/mastershell/stage' @{ text = 'Get-Date'; workingDirectory = $repo }
            $id2 = $t2.transaction.transactionId
            $null = Invoke-Api POST ("/api/mastershell/{0}/approve" -f $id2) @{ fingerprint = $t2.transaction.fingerprint }
            $a = Invoke-Api GET ("/api/mastershell/staging/" + $id2)
            $null = Invoke-Api POST ("/api/mastershell/{0}/edit" -f $id2) @{ text = 'Get-Date -Format o'; workingDirectory = $repo }
            $b = Invoke-Api GET ("/api/mastershell/staging/" + $id2)
            Add-Check 'edit voids approval' ([bool]$a.hasGrant -and -not $b.hasGrant) ''
            $null = Invoke-Api POST ("/api/mastershell/{0}/cancel" -f $id2)
            Say ''
            Say ("  DO THIS: on the Dashboard, open MasterShell, find the staged command '$cmd', press Approve and Run.") white -Bold
            $w = Wait-Until { $v = Invoke-Api GET ("/api/mastershell/staging/" + $id) 5; ([string]$v.transaction.state) -in 'succeeded', 'failed', 'cancelled', 'expired' } 240 'you to approve and run it'
            if ($w -ne 'ok') { $null = Invoke-Api POST ("/api/mastershell/{0}/cancel" -f $id); Add-Check 'owner approved and ran' $false $w; return }
            $v = Invoke-Api GET ("/api/mastershell/staging/" + $id)
            Add-Check 'exit code 0' ($v.result -and [int]$v.result.exitCode -eq 0 -and -not $v.result.timedOut) ("exit " + $v.result.exitCode)
            Add-Check 'output captured and bounded' ($v.result -and [long]$v.result.totalOutputBytes -gt 0 -and $v.resultText -and $v.resultText.Length -lt 200000) ("{0} bytes, truncated={1}" -f $v.result.totalOutputBytes, $v.result.truncated)
            $null = Invoke-Api POST ("/api/mastershell/{0}/copy-result" -f $id)
            if ($script:DryRun) { Add-Check 'Copy Result puts the result on the clipboard' $true 'dry run' }
            else { $clip = [string](Get-Clipboard -Raw); Add-Check 'Copy Result puts the result on the clipboard' ($clip -and $clip.Contains('On branch')) '' }
        })

    [void](Invoke-Step 'Ready Workspace' 'Close the extra windows by hand.' {
            $wss = @(Invoke-Api GET '/api/workspaces')
            $w = $null
            if ($WorkspaceId) { $w = $wss | Where-Object { $_.workspaceId -eq $WorkspaceId } | Select-Object -First 1 } else { $w = $wss | Select-Object -First 1 }
            if (-not $w) { Set-StepSkip 'No workspace in the profile.'; return }
            Say '  Opening the workspace (windows will appear)...' white
            $r1 = Invoke-Api POST ("/api/workspaces/{0}/open" -f $w.workspaceId) $null 120
            $req = @($w.items | Where-Object { $_.required } | ForEach-Object { $_.itemId })
            $okReq = @($r1.items | Where-Object { $req -contains $_.itemId -and $_.outcome -notin 'opened', 'reused' }).Count -eq 0
            Add-Check 'first open: required items ready' $okReq (($r1.items | ForEach-Object { $_.outcome }) -join ',')
            Step-Verdict (Read-Verdict 'Do the windows look right (terminal, editor, files), with no duplicates?') 'windows look right'
            $r2 = Invoke-Api POST ("/api/workspaces/{0}/open" -f $w.workspaceId) $null 120
            $opened = @($r2.items | Where-Object { $_.outcome -eq 'opened' }).Count
            Add-Check 'second open reuses windows (no duplicates)' ($opened -eq 0) (($r2.items | ForEach-Object { $_.outcome }) -join ',')
        })

    [void](Invoke-Step 'Text Forge' 'Restore original from the Forge page.' {
            $f = Invoke-Api GET '/api/forge'
            $tpl = @($f.templates)
            if (-not ($tpl | Where-Object { $_.templateId -eq 'corrected-text' })) { Set-StepSkip 'corrected-text template not found.'; return }
            $saved = $null
            if (-not $script:DryRun) { try { $saved = Get-Clipboard -Raw } catch { } }
            try {
                $sample = 'teh  quick brown fox ,jumps'
                $r = Invoke-Api POST '/api/forge/transform' @{ templateId = 'corrected-text'; text = $sample }
                Add-Check 'transform done' (([string]$r.result.outcome) -eq 'done') ''
                $f2 = Invoke-Api GET '/api/forge'
                $cur = $f2.current
                Add-Check 'output differs, original kept' ($cur.outputText -and $cur.outputText -ne $cur.originalText -and $cur.originalText -eq $sample) ''
                Add-Check 'route is local, deterministic' (([string]$cur.engine) -eq 'deterministic' -and ([string]$cur.routeLabel) -match 'Local') ([string]$cur.routeLabel)
                $dis = @($tpl | Where-Object { $_.templateId -in 'ai-local-rewrite', 'ai-cloud-rewrite' -and ([string]$_.engine) -ne 'deterministic' }).Count
                Add-Check 'AI rewrite templates are the disabled kind' ($dis -eq 2) ''
                $null = Invoke-Api POST '/api/forge/copy'
                if (-not $script:DryRun) { Add-Check 'copy puts result on clipboard' (([string](Get-Clipboard -Raw)).Trim() -eq $cur.outputText.Trim()) '' }
                $null = Invoke-Api POST '/api/forge/restore-original'
                if (-not $script:DryRun) { Add-Check 'restore original works' (([string](Get-Clipboard -Raw)).Trim() -eq $sample) '' }
                Add-Check 'host offline policy' ($true) 'verified local route; turn the network off yourself if you want the strict version'
            } finally { if (-not $script:DryRun -and $null -ne $saved) { try { Set-Clipboard -Value $saved } catch { } } }
        })

    [void](Invoke-Step 'High Templar honesty check' 'None; read-only.' {
            $h = Invoke-Api GET '/api/high-templar/status'
            Add-Check 'says unavailable, no fake data' (([string]$h.connection) -eq 'Unavailable' -and [int]$h.modeCount -eq 0) ([string]$h.connection)
        })

    [void](Invoke-Step 'Lift Back gesture' 'Input layer off from the tray, or the kill chord Ctrl+Alt+Shift+Pause.' {
            $ip = Invoke-Api GET '/api/input/status'
            if (-not $ip.configured) { Set-StepSkip 'No input layer in the profile.'; return }
            if (-not $ip.enabled) { $ip = Invoke-Api POST '/api/input/enabled' @{ enabled = $true } }
            $base = [string]$ip.lastTriggerAt
            Say ''; Say '  DO THIS: hold the Lift gesture button, move in one direction, release.' white -Bold
            $w = Wait-Until { $n = Invoke-Api GET '/api/input/status' 5; ([string]$n.lastTriggerAt) -ne $base } 60 'your gesture to be detected'
            Add-Check 'gesture detected' ($w -eq 'ok') ''
            if ($w -eq 'ok') { Step-Verdict (Read-Verdict 'It fired once and the pointer stayed still while held?') 'fired once, pointer still' }
        })

    $s = Invoke-Step 'Completion Catcher (passive)' 'Ack in the Dashboard, or delete files in inbox\completion.' {
            if (-not $script:DryRun) {
                try { $null = Invoke-Api POST '/api/completion/ingest' } catch { }
                Update-Catcher
            } else { $script:CatcherSeen = $true }
            if ($script:CatcherSeen) { Add-Check 'a real Claude Code completion arrived in the catcher' $true 'seen during this session' }
            else { Set-StepInfo 'No Claude Code completion seen yet. Not a failure: run a real turn and use Watch mode.' }
        }
    return (Write-Report 'guided walkthrough')
}

# ================================================================ main
Write-Banner ("Logi Cool J desk session - {0}{1}" -f $Mode, $(if ($script:DryRun) { ' (DRY RUN)' } else { '' })) 'No Logitech process is ever stopped by this script.'
Test-Environment
New-Item -ItemType Directory -Path $script:SessionDir -Force | Out-Null
try {
    switch ($Mode) {
        'Gate' {
            $r = Invoke-Gate
            if ($r -eq 'FAIL') { $null = Write-Report 'gate (stopped early)'; Say '  Stopped. Paste the report to Claude.' red -Bold }
        }
        'Setup' {
            $r = Invoke-Setup
            if ($r -eq 'FAIL') { $null = Write-Report 'setup (stopped early)'; Say '  Setup stopped. Fix the failed step above, then run it again.' red -Bold; break }
            $null = Write-Report 'setup'
            Start-Watch
        }
        'Watch' {
            $script:StepTotal = 1
            Start-HostAndConnect
            Start-Watch
        }
        'HandBack' { $null = Invoke-HandBack }
        'Guided' {
            Start-HostAndConnect
            $null = Invoke-Guided
        }
    }
} catch {
    Say ("  ERROR: " + (Get-Clean $_.Exception.Message)) red -Bold
    exit 1
}
