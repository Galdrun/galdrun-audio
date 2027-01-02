# Starts the Galdrun core and server from this folder, both in this console. Configs go
# to config\, the server's data to data\, logs to logs\; missing configs are created
# with defaults. Ctrl+C stops the server, which saves its playback state, and then
# the core. Run it through start.cmd.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
foreach ($dir in 'config', 'data', 'logs') { New-Item -ItemType Directory -Force (Join-Path $here $dir) | Out-Null }
$coreConfig = Join-Path $here 'config\core.json'
$serverConfig = Join-Path $here 'config\server.json'
$serverExe = Join-Path $here 'server\galdrun-server.exe'
$coreExe = Join-Path $here 'core\galdrun-core.exe'
if (-not (Test-Path $coreConfig)) { Copy-Item (Join-Path $here 'core\server.example.json') $coreConfig }
if (-not (Test-Path $serverConfig)) {
    Set-Content -Path $serverConfig -Encoding ascii -Value @'
{
  "dataDirectory": "../data",
  "logging": { "file": "../logs/server.log" },
  "api": { "bind": "0.0.0.0" },
  "gui": { "bind": "0.0.0.0", "logs": [ { "name": "core", "path": "../logs/core.log" } ] }
}
'@
}

# Ctrl+C reaches every process in a console. A process that ignores it passes that on
# to the processes it starts, so the core is started ignoring it and only the server
# (and nothing else) gets it; this script ignores it as well and stops the core after.
Add-Type -Namespace Galdrun -Name Console -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
'@
[Galdrun.Console]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
$core = Start-Process -FilePath $coreExe -NoNewWindow -PassThru `
    -ArgumentList '--config', "`"$coreConfig`"", '--log-file', "`"$(Join-Path $here 'logs\core.log')`""
[Galdrun.Console]::SetConsoleCtrlHandler([IntPtr]::Zero, $false) | Out-Null
try {
    # The server connects to the core's control port right away.
    Start-Sleep -Milliseconds 500
    $server = Start-Process -FilePath $serverExe -NoNewWindow -PassThru `
        -ArgumentList '--config', "`"$serverConfig`""
    [Galdrun.Console]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
    Write-Host 'Web interface: http://127.0.0.1:4723/ - Ctrl+C stops the server and the core.'
    # A server update starts both programs again as new processes (same console),
    # so they are followed by their paths, not by the PIDs started here.
    $server.WaitForExit()
    while ($running = @(Get-Process galdrun-server -ErrorAction SilentlyContinue | Where-Object Path -eq $serverExe)) {
        $running[0].WaitForExit()
    }
}
finally {
    # The core keeps nothing the server has not already saved.
    Get-Process galdrun-core -ErrorAction SilentlyContinue | Where-Object Path -eq $coreExe | Stop-Process -Force
}
