#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
Registers the Windows event log for Super security events, changes its settings or removes it.

.DESCRIPTION
Run this script once on each robot machine. It creates the event log SuperActivities with the
source M.Super.Siem. Run it again to change the size or what happens when the log is full.
Local users can add events. Only administrators and members of Event Log Readers can read them.

.PARAMETER MaximumSizeMB
Size of the full log in megabytes, from 1 to 4095.

.PARAMETER WhenFull
Overwrite replaces the oldest events. Archive saves the full log as a file beside it and then
continues with an empty log. Windows never deletes these files.

.PARAMETER Uninstall
Remove the event log with all of its events.

.PARAMETER Force
Remove the event log without a question.

.EXAMPLE
.\Register-SuperEventLog.ps1 -MaximumSizeMB 128

.EXAMPLE
.\Register-SuperEventLog.ps1 -Uninstall

.LINK
https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md
#>
[CmdletBinding(DefaultParameterSetName = 'Register')]
param(
    [Parameter(ParameterSetName = 'Register')]
    [ValidateRange(1, 4095)]
    [int] $MaximumSizeMB = 64,

    [Parameter(ParameterSetName = 'Register')]
    [ValidateSet('Overwrite', 'Archive')]
    [string] $WhenFull = 'Overwrite',

    [Parameter(ParameterSetName = 'Uninstall', Mandatory = $true)]
    [switch] $Uninstall,

    [Parameter(ParameterSetName = 'Uninstall')]
    [switch] $Force
)

$ErrorActionPreference = 'Stop'

$log = 'SuperActivities'
$source = 'M.Super.Siem'
$key = "HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\$log"

if ($Uninstall) {
    if (-not (Test-Path -LiteralPath $key)) {
        Write-Host "The event log $log is not registered."
        return
    }
    if (-not $Force -and -not $PSCmdlet.ShouldContinue("Remove the event log $log with all of its events?", 'Uninstall')) {
        return
    }
    [System.Diagnostics.EventLog]::Delete($log)
    Write-Host "Removed the event log $log."
    return
}

# This file belongs to .NET Framework. For every event ID it shows the first text of the event.
$messages = '%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll'
if (-not (Test-Path -LiteralPath ([Environment]::ExpandEnvironmentVariables($messages)))) {
    throw "$messages is missing. Turn on .NET Framework 4 in Windows and run this script again."
}

if (-not (Test-Path -LiteralPath "$key\$source")) {
    # This stops with an error if the source belongs to another log.
    [System.Diagnostics.EventLog]::CreateEventSource($source, $log)
}
Set-ItemProperty -LiteralPath "$key\$source" -Name EventMessageFile -Value $messages -Type ExpandString

# Windows creates the log with its first event. It can need a moment to accept a new source.
$attempt = 0
while (-not $(try { Get-WinEvent -LogName $log -MaxEvents 1 } catch { $null })) {
    $attempt++
    if ($attempt -gt 60) {
        throw "Windows accepted no event in the log $log within a minute. Restart the computer and run this script again."
    }
    try {
        [System.Diagnostics.EventLog]::WriteEntry($source, 'An administrator registered this event log.', 'Information', 1)
    }
    catch {
        Write-Verbose $_
    }
    Start-Sleep -Seconds 1
}

$settings = Get-WinEvent -ListLog $log
$settings.MaximumSizeInBytes = [long] $MaximumSizeMB * 1MB
$settings.LogMode = if ($WhenFull -eq 'Archive') { 'AutoBackup' } else { 'Circular' }
# Windows lets every local user read a new log. These rights keep the names of users and processes
# from them: SYSTEM and administrators have full access, interactive, service and batch logons can
# only write, and Event Log Readers can only read.
$settings.SecurityDescriptor = 'O:BAG:SYD:(A;;0xf0007;;;SY)(A;;0x7;;;BA)' +
    '(A;;0x2;;;IU)(A;;0x2;;;SU)(A;;0x2;;;S-1-5-3)(A;;0x2;;;S-1-5-33)(A;;0x1;;;S-1-5-32-573)'
$settings.SaveChanges()

Write-Host "The event log $log is ready. Maximum size: $MaximumSizeMB MB. When full: $WhenFull."
