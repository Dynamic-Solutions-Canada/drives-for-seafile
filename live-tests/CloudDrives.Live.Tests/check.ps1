# Runs in the test VM's desktop session: installs the packaged half, runs the checking half, uninstalls, and checks
# that Windows cleaned up. live-tests/run-windows.sh writes variables.ps1 beside it.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = 'C:\cloud-drives-test'
. "$root\variables.ps1"
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# What an earlier run in the same session left. Windows keeps downloaded files when a program is uninstalled, and the
# drives would then get a folder with another name.
if ($old = Get-AppxPackage CloudDrives.LiveTests) {
    Get-Process CloudDrives.Live.Tests -ErrorAction SilentlyContinue | Stop-Process -Force
    $old | Remove-AppxPackage
    # Windows cleans up a moment later, and stops halfway when the same drives come back meanwhile.
    Start-Sleep -Seconds 15
}
Remove-Item "$root\state.db*", "$root\on.txt", "$root\pairs.txt", "$root\host.log" -Recurse -Force -ErrorAction SilentlyContinue
Expand-Archive "$root\program.zip" "$root\program" -Force

Add-AppxPackage -Register "$root\program\AppxManifest.xml"
$package = Get-AppxPackage CloudDrives.LiveTests
$env:CLOUD_DRIVES_TEST_APP = "$($package.PackageFamilyName)!App"

# How ordinary folders are synced, with a pretend server and this computer's real disk. The parts have nothing to do with
# each other.
$parts = 4
$running = 1..$parts | ForEach-Object {
    $env:TEST_PART = "$_/$parts"
    Start-Process "$root\program\CloudDrives.Live.Tests.exe" disk -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root\disk$_.txt" -RedirectStandardError "$root\disk$_-errors.txt"
}
Remove-Item Env:TEST_PART
$running | ForEach-Object {
    # Without this, PowerShell forgets how it ended.
    $null = $_.Handle
    $_.WaitForExit()
}
1..$parts | ForEach-Object { Get-Content "$root\disk$_.txt", "$root\disk$_-errors.txt" -Encoding UTF8 } | Out-Host

& "$root\program\CloudDrives.Live.Tests.exe" check 2>&1 | Out-Host

if (Test-Path "$root\keep.txt") { return }

$package | Remove-AppxPackage
Start-Sleep -Seconds 4
$roots = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager' | Where-Object PSChildName -like 'DrivesForSeafile!*')
$onlineOnly = @(Get-ChildItem "$env:USERPROFILE\CloudDrivesTest" | Sort-Object Name | Select-Object -Last 1 | Get-ChildItem -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object { [int]$_.Attributes -band 0x400000 })
if ($roots.Count -eq 0 -and $onlineOnly.Count -eq 0) { 'PASS: uninstalling removes the drives and every file that was not downloaded' }
else { "FAIL: uninstalling left $($roots.Count) drives and $($onlineOnly.Count) files without contents" }
