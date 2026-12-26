<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.8 "Rollback", deployment.md §6.5.1): quay về phiên bản trước, có hoặc không khôi phục CSDL.

.DESCRIPTION
  Hai cách (ADR-004 §4.8):
    A. Không khôi phục dữ liệu (mặc định): bản cũ chạy trên CSDL đã được bản mới migrate (migration chỉ bổ sung). Không mất dữ liệu.
       Chỉ dùng khi đã diễn tập trên bản sao CSDL rằng bản cũ chạy được trên lược đồ mới (TASK-033: accept/TASK-041 trên CSDL của 83cf76e).
    B. -RestoreBackup <bản sao predeploy>: khôi phục CSDL về thời điểm ngay trước triển khai rồi chạy bản cũ.
       DỮ LIỆU NHẬP SAU THỜI ĐIỂM TRIỂN KHAI BỊ MẤT. Cần -ConfirmDataLoss.

  Các bước: dừng ứng dụng → (B) MSA.Backup restore (từ chối khi ứng dụng còn chạy, đối chiếu .sha256, hoàn tác khi lỗi) →
  đổi junction current (và tools\MSA.Backup) về -ToVersion → khởi động → chờ /healthz = 200 → ghi deploy-log.txt.

  Lưu ý bản trước TASK-034 không có đăng nhập: rollback về đó mở ứng dụng cho mọi người trong mạng (deployment.md §6.5.1, §9).

.EXAMPLE
  .\Invoke-MsaRollback.ps1 -AppRoot D:\Apps\MSA -ToVersion 2026.12.20-1 -DatabasePath D:\MSAData\msa-analyzer.db -HealthUrl https://msa.nhamay.local/healthz
.EXAMPLE
  .\Invoke-MsaRollback.ps1 -AppRoot D:\Apps\MSA -ToVersion 2026.12.20-1 -DatabasePath D:\MSAData\msa-analyzer.db -HealthUrl https://msa.nhamay.local/healthz `
     -RestoreBackup E:\MSABackup\msa-analyzer_predeploy_20261227_100000.db -ConfirmDataLoss
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$AppRoot,
    [string]$ToVersion,
    [Parameter(Mandatory = $true)][string]$DatabasePath,
    [Parameter(Mandatory = $true)][string]$HealthUrl,
    [string]$RestoreBackup,
    [switch]$ConfirmDataLoss,
    [ValidateSet('IIS', 'Service', 'Custom', 'None')][string]$HostingMode = 'IIS',
    [string]$AppPoolName = 'MSA',
    [string]$ServiceName,
    # HostingMode Custom: lệnh PowerShell dừng/khởi động ứng dụng (ví dụ trình quản lý dịch vụ riêng của IT).
    [string]$StopCommand,
    [string]$StartCommand,
    [string]$CaCertFile,
    [string[]]$Resolve = @(),
    [int]$HealthTimeoutSeconds = 180,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
$started = Get-Date
$current = Join-Path $AppRoot 'current'
$releases = Join-Path $AppRoot 'releases'
$now = Get-MsaJunctionTarget $current
if (-not $ToVersion) {
    # Mặc định: phiên bản "Previous" của lần deploy thành công gần nhất trỏ tới bản đang chạy.
    $log = Join-Path $AppRoot 'deploy-log.txt'
    if (Test-Path -LiteralPath $log) {
        $rows = @(Import-Csv -LiteralPath $log -Delimiter "`t" -Encoding UTF8 | Where-Object { $_.Action -eq 'deploy' -and $_.Result -eq 'OK' -and $now -and $_.Version -eq (Split-Path -Leaf $now) })
        if ($rows.Count) { $ToVersion = $rows[-1].Previous }
    }
    if (-not $ToVersion) { throw 'Không xác định được phiên bản trước; truyền -ToVersion.' }
}
if (-not $LogFile) { $LogFile = Join-Path $AppRoot ("deploy-logs\rollback-{0}-{1:yyyyMMdd_HHmmss}.log" -f $ToVersion, (Get-Date)) }
Start-MsaLog -Path $LogFile
$target = Join-Path $releases $ToVersion
if (-not (Test-Path -LiteralPath (Join-Path $target 'MSA.Analyzer.Web.dll'))) { throw "Không thấy phiên bản $target" }
$entry = [ordered]@{ Action = $(if ($RestoreBackup) { 'rollback+restore' } else { 'rollback' }); Result = 'FAIL'; Version = $ToVersion; Previous = $(if ($now) { Split-Path -Leaf $now } else { '' }) }
Write-MsaLog -Level STEP -Message ("Rollback {0} -> {1} ({2})" -f $entry.Previous, $ToVersion, $entry.Action)
if ($RestoreBackup) {
    if (-not $ConfirmDataLoss) { throw 'Khôi phục bản sao làm mất dữ liệu nhập sau thời điểm sao lưu. Thêm -ConfirmDataLoss nếu đã quyết định (ghi biên bản).' }
    if (-not (Test-Path -LiteralPath $RestoreBackup)) { throw "Không thấy bản sao $RestoreBackup" }
    $entry.BackupFile = $RestoreBackup; $entry.BackupSha256 = Get-MsaSha256 $RestoreBackup
}
$toolTarget = Join-Path $AppRoot "tools\MSA.Backup-$ToVersion"
$toolLink = Join-Path $AppRoot 'tools\MSA.Backup'
try {
    if ($PSCmdlet.ShouldProcess($current, "Dừng ứng dụng, trỏ về $target")) {
        Stop-MsaApplication -HostingMode $HostingMode -SitePath $current -AppPoolName $AppPoolName -ServiceName $ServiceName -Command $StopCommand
        if ($RestoreBackup) {
            # Dùng công cụ sao lưu đang có (bản mới nhất có các bản sửa restore). Công cụ tự từ chối nếu ứng dụng còn chạy.
            $tool = Join-Path $toolLink 'MSA.Backup.exe'
            if (-not (Test-Path -LiteralPath $tool)) { $tool = Join-Path $toolTarget 'MSA.Backup.exe' }
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = Invoke-MsaBackupTool -ToolPath $tool -ArgumentList @('restore', '--backup', $RestoreBackup, '--database', $DatabasePath)
            if ($r.ExitCode -ne 0) { throw "MSA.Backup restore mã $($r.ExitCode). Đọc thông báo (Đã hoàn tác / HOÀN TÁC CHƯA TRỌN) trước khi khởi động (backup-restore.md §5)." }
            Write-MsaLog -Level PASS -Message "Khôi phục xong trong $($sw.ElapsedMilliseconds) ms"
        }
        # F-033-01 / BUG-067: cách né tạm (gói chỉ Read & Execute cho App Pool). Bỏ được khi DEV-FIX-067 đã vào main và mọi bản còn giữ để
        # rollback đều có bản sửa (xem Deploy-MsaRelease.ps1, deployment.md §7.3).
        New-Item -ItemType Directory -Force -Path (Join-Path $target 'App_Data') | Out-Null
        Set-MsaJunction -Path $current -Target $target
        if (Test-Path -LiteralPath $toolTarget) { Set-MsaJunction -Path $toolLink -Target $toolTarget }
        Write-MsaLog -Level PASS -Message "current -> $target"
    }
    if ($PSCmdlet.ShouldProcess($HealthUrl, 'Khởi động và kiểm /healthz')) {
        Start-MsaApplication -HostingMode $HostingMode -SitePath $current -AppPoolName $AppPoolName -ServiceName $ServiceName -Command $StartCommand
        if ($HostingMode -eq 'IIS' -and $now -and (Test-Path -LiteralPath (Join-Path $now 'app_offline.htm'))) { Remove-Item -LiteralPath (Join-Path $now 'app_offline.htm') -Force }
        if (-not (Wait-MsaHttpStatus -Url $HealthUrl -ExpectedStatus 200 -TimeoutSeconds $HealthTimeoutSeconds -CaCertFile $CaCertFile -Resolve $Resolve)) { throw '/healthz không về 200 sau rollback' }
        $inst = [IO.Path]::ChangeExtension($DatabasePath, '.instance')
        if (-not (Test-Path -LiteralPath $inst) -or (Get-Item -LiteralPath $inst).LastWriteTime -lt $started) { throw "Không thấy $inst được ghi sau khi khởi động: ứng dụng có thể không dùng CSDL $DatabasePath." }
        if (@(Get-ChildItem -LiteralPath (Join-Path $target 'App_Data') -File -ErrorAction SilentlyContinue).Count) { throw "Thư mục $target\App_Data có tệp: ứng dụng đang dùng CSDL mặc định trong gói." }
        Write-MsaLog -Level PASS -Message "Ứng dụng dùng đúng CSDL ($inst vừa được ghi)"
        Write-MsaLog -Level PASS -Message "$HealthUrl = 200"
    }
    $entry.Result = 'OK'
} catch {
    Write-MsaLog -Level FAIL -Message $_.Exception.Message
    $entry.Note = $_.Exception.Message
    throw
} finally {
    $entry.DurationSeconds = [int]((Get-Date) - $started).TotalSeconds
    if (-not $WhatIfPreference) { Add-MsaDeployLog -AppRoot $AppRoot -Entry $entry }
}
Write-MsaLog -Level STEP -Message ("Rollback xong trong {0} s. Kiểm chức năng (backup-restore.md §5 bước 6) và ghi biên bản." -f $entry.DurationSeconds)
