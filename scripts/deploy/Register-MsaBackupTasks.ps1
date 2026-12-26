<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.7, backup-restore.md §3–3.1): tạo/cập nhật tác vụ Task Scheduler sao lưu CSDL bằng MSA.Backup và tác vụ kiểm bản sao.

.DESCRIPTION
  Tác vụ (thư mục -TaskPath, mặc định \MSA\), chạy dưới tài khoản dịch vụ sao lưu riêng ("Run whether user is logged on or not"),
  không chạy chồng (IgnoreNew), dừng nếu quá 1 giờ, chạy bù khi lỡ lịch:

    Backup-Intraday   10:00, 14:00, 18:00, 22:00   backup --kind intraday  --keep <IntradayKeepDays>   (mặc định 7 ngày)
    Backup-Daily      23:30                         backup --kind daily --checkpoint --keep <DailyKeep>  (14 bản)
    Backup-Weekly     23:45 Chủ nhật                backup --kind weekly  --keep <WeeklyKeep>          (8 bản)
    Backup-Monthly    23:50 ngày 1                  backup --kind monthly --keep <MonthlyKeep>         (12 bản)
    Backup-Verify     06:30                         Test-MsaBackupStatus.ps1: bản OK mới nhất không quá -MaxAgeHours, verify lại,
                                                    SHA-256 khớp .sha256 và backup-log.txt; lỗi → Event Log (MSA.Monitor) + mã ≠ 0

  Đăng ký bằng XML (Register-ScheduledTask -Xml) để có trigger hằng tháng. Chạy lại được: tác vụ có sẵn bị thay bằng định nghĩa mới.
  -ExportXmlPath: chỉ ghi tệp XML từng tác vụ (và kiểm XML bằng Task Scheduler COM, không đăng ký). -Unregister: gỡ các tác vụ.

  Tài khoản cần: quyền "Log on as a batch job"; Modify trên thư mục CSDL và thư mục sao lưu (deployment.md §7.3). Không cần quyền cao.

.EXAMPLE
  .\Register-MsaBackupTasks.ps1 -Account 'NHAMAY\svc-msa-backup' -BackupToolPath D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe `
      -DatabasePath D:\MSAData\msa-analyzer.db -BackupDir E:\MSABackup -VerifyScriptPath D:\Apps\MSA\ops\Test-MsaBackupStatus.ps1
.EXAMPLE
  .\Register-MsaBackupTasks.ps1 @cfgBackup -ExportXmlPath C:\Temp\msa-tasks     # xem trước XML, không đăng ký
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$Account,
    [pscredential]$Credential,
    [Parameter(Mandatory = $true)][string]$BackupToolPath,
    [Parameter(Mandatory = $true)][string]$DatabasePath,
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$VerifyScriptPath,
    [string]$TaskPath = '\MSA\',
    [string[]]$IntradayTimes = @('10:00', '14:00', '18:00', '22:00'),
    [string]$DailyTime = '23:30',
    [string]$WeeklyTime = '23:45',
    [ValidateSet('Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday')][string]$WeeklyDay = 'Sunday',
    [string]$MonthlyTime = '23:50',
    [string]$VerifyTime = '06:30',
    [int]$IntradayKeepDays = 7,
    [int]$DailyKeep = 14,
    [int]$WeeklyKeep = 8,
    [int]$MonthlyKeep = 12,
    [int]$MaxAgeHours = 24,
    [string]$ExportXmlPath,
    [switch]$Unregister,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
if (-not $LogFile) { $LogFile = Join-Path ([IO.Path]::GetTempPath()) ("msa-backup-tasks-{0:yyyyMMdd_HHmmss}.log" -f (Get-Date)) }
Start-MsaLog -Path $LogFile
if (-not $TaskPath.EndsWith('\')) { $TaskPath += '\' }
$names = 'Backup-Intraday', 'Backup-Daily', 'Backup-Weekly', 'Backup-Monthly', 'Backup-Verify'

if ($Unregister) {
    foreach ($n in $names) {
        $t = Get-ScheduledTask -TaskPath $TaskPath -TaskName $n -ErrorAction SilentlyContinue
        if ($t -and $PSCmdlet.ShouldProcess("$TaskPath$n", 'Gỡ tác vụ')) { Unregister-ScheduledTask -TaskPath $TaskPath -TaskName $n -Confirm:$false; Write-MsaLog -Level INFO -Message "Đã gỡ $TaskPath$n" }
    }
    return
}

function Esc([string]$s) { [Security.SecurityElement]::Escape($s) }
function Boundary([string]$hhmm) {
    if ($hhmm -notmatch '^([01]\d|2[0-3]):[0-5]\d$') { throw "Giờ không hợp lệ: $hhmm (dạng HH:mm)" }
    (Get-Date).Date.ToString('yyyy-MM-dd') + 'T' + $hhmm + ':00'
}
function TaskXml([string]$Description, [string[]]$Triggers, [string]$Command, [string]$Arguments, [string]$WorkDir) {
    @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Author>MSA Statistical Analyzer (TASK-033)</Author><Description>$(Esc $Description)</Description></RegistrationInfo>
  <Triggers>
$($Triggers -join "`r`n")
  </Triggers>
  <Principals><Principal id="Author"><UserId>$(Esc $Account)</UserId><LogonType>Password</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>$(Esc $Command)</Command><Arguments>$(Esc $Arguments)</Arguments><WorkingDirectory>$(Esc $WorkDir)</WorkingDirectory></Exec></Actions>
</Task>
"@
}
$daily = { param($t) "    <CalendarTrigger><StartBoundary>$(Boundary $t)</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>" }
$weekly = { param($t) "    <CalendarTrigger><StartBoundary>$(Boundary $t)</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><$WeeklyDay /></DaysOfWeek></ScheduleByWeek></CalendarTrigger>" }
$monthly = { param($t) "    <CalendarTrigger><StartBoundary>$(Boundary $t)</StartBoundary><Enabled>true</Enabled><ScheduleByMonth><DaysOfMonth><Day>1</Day></DaysOfMonth><Months><January /><February /><March /><April /><May /><June /><July /><August /><September /><October /><November /><December /></Months></ScheduleByMonth></CalendarTrigger>" }

$q = { param([string]$s) ConvertTo-MsaArgumentString @($s) }
$toolDir = Split-Path -Parent $BackupToolPath
$common = "--database $(& $q $DatabasePath) --target $(& $q $BackupDir)"
$defs = [ordered]@{
    'Backup-Intraday' = TaskXml "Sao lưu trong ca (RPO ≤ 4 giờ, ADR-004 §4.7)" @($IntradayTimes | ForEach-Object { & $daily $_ }) $BackupToolPath "backup $common --kind intraday --keep $IntradayKeepDays" $toolDir
    'Backup-Daily'    = TaskXml "Sao lưu đêm + checkpoint WAL (ADR-003 §4.2)" @(& $daily $DailyTime) $BackupToolPath "backup $common --kind daily --checkpoint --keep $DailyKeep" $toolDir
    'Backup-Weekly'   = TaskXml "Sao lưu hằng tuần" @(& $weekly $WeeklyTime) $BackupToolPath "backup $common --kind weekly --keep $WeeklyKeep" $toolDir
    'Backup-Monthly'  = TaskXml "Sao lưu hằng tháng" @(& $monthly $MonthlyTime) $BackupToolPath "backup $common --kind monthly --keep $MonthlyKeep" $toolDir
}
if ($VerifyScriptPath) {
    $psArgs = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File $(& $q $VerifyScriptPath) -BackupDir $(& $q $BackupDir) -BackupToolPath $(& $q $BackupToolPath) -MaxAgeHours $MaxAgeHours -EventLogSource MSA.Monitor"
    $defs['Backup-Verify'] = TaskXml "Kiểm bản sao mới nhất (tuổi, verify, SHA-256)" @(& $daily $VerifyTime) (Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe') $psArgs (Split-Path -Parent $VerifyScriptPath)
} else { Write-MsaLog -Level WARN -Message 'Không có -VerifyScriptPath: không tạo tác vụ Backup-Verify.' }

# Kiểm XML bằng Task Scheduler COM (không đăng ký).
$svc = New-Object -ComObject Schedule.Service
$svc.Connect()
foreach ($n in $defs.Keys) {
    $def = $svc.NewTask(0)
    try { $def.XmlText = $defs[$n]; Write-MsaLog -Level PASS -Message "XML hợp lệ: $TaskPath$n" }
    catch { Write-MsaLog -Level FAIL -Message "XML không hợp lệ cho ${n}: $($_.Exception.Message)"; throw }
}

if ($ExportXmlPath) {
    New-Item -ItemType Directory -Force -Path $ExportXmlPath | Out-Null
    foreach ($n in $defs.Keys) {
        $f = Join-Path $ExportXmlPath "$n.xml"
        [IO.File]::WriteAllText($f, $defs[$n], [Text.Encoding]::Unicode)
        Write-MsaLog -Level INFO -Message "Đã ghi $f"
    }
    Write-MsaLog -Level STEP -Message 'ExportXmlPath: chỉ ghi XML, không đăng ký tác vụ.'
    return
}

foreach ($p in @($BackupToolPath, $DatabasePath)) { if (-not (Test-Path -LiteralPath $p)) { Write-MsaLog -Level WARN -Message "Chưa thấy $p (tác vụ sẽ lỗi cho tới khi có)" } }
if (-not $Credential -and -not $WhatIfPreference) { $Credential = Get-Credential -UserName $Account -Message "Mật khẩu tài khoản sao lưu $Account" }
foreach ($n in $defs.Keys) {
    if ($PSCmdlet.ShouldProcess("$TaskPath$n", "Đăng ký tác vụ dưới $Account")) {
        Register-ScheduledTask -TaskPath $TaskPath -TaskName $n -Xml $defs[$n] -User $Credential.UserName -Password $Credential.GetNetworkCredential().Password -Force | Out-Null
        $t = Get-ScheduledTask -TaskPath $TaskPath -TaskName $n
        Write-MsaLog -Level PASS -Message ("Đã đăng ký {0}{1}: {2} trigger, người chạy {3}" -f $TaskPath, $n, @($t.Triggers).Count, $t.Principal.UserId)
    }
}
Write-MsaLog -Level STEP -Message "Chạy thử: Start-ScheduledTask -TaskPath '$TaskPath' -TaskName Backup-Intraday; Get-ScheduledTaskInfo ... | Select LastRunTime, LastTaskResult (0 = đạt)."
