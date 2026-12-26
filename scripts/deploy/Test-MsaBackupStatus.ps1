<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.6–4.7, backup-restore.md §3–4): kiểm bản sao lưu mới nhất. Dùng cho tác vụ Backup-Verify và công cụ giám sát.

.DESCRIPTION
  1. Đọc <BackupDir>\backup-log.txt: dòng OK mới nhất, số dòng LOI/CẢNH BÁO trong -LookbackHours gần nhất.
  2. Bản OK mới nhất không cũ hơn -MaxAgeHours (trong ca: 4; tác vụ sáng: 24).
  3. Tệp còn tồn tại; SHA-256 khớp tệp .sha256 và cột SHA-256 trong nhật ký.
  4. MSA.Backup verify --file <bản sao> → mã 0 (integrity_check=ok, foreign_key_check=0).
  Mã thoát: 0 đạt; 1 có lỗi. -EventLogSource: ghi Event Log Application (Error 3301 khi lỗi, Information 3300 khi đạt).
  Chỉ đọc bản sao; không sửa CSDL. Chạy bằng tài khoản sao lưu (cần quyền đọc thư mục sao lưu).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [Parameter(Mandatory = $true)][string]$BackupToolPath,
    [double]$MaxAgeHours = 24,
    [double]$LookbackHours = 24,
    [string]$EventLogSource,
    [switch]$SkipVerify,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
if ($LogFile) { Start-MsaLog -Path $LogFile }
$problems = New-Object System.Collections.Generic.List[string]
$summary = ''
try {
    $journal = Join-Path $BackupDir 'backup-log.txt'
    if (-not (Test-Path -LiteralPath $journal)) { throw "Không thấy $journal" }
    $rows = @(Get-Content -LiteralPath $journal -Encoding UTF8 | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object {
            $c = $_ -split "`t"
            if ($c.Count -ge 11) {
                [pscustomobject]@{ Time = [DateTimeOffset]::Parse($c[0], [Globalization.CultureInfo]::InvariantCulture); Status = $c[1]; Kind = $c[2]; File = $c[3]; Size = $c[4]; Sha = $c[5]; Integrity = $c[6]; Fk = $c[7]; Migration = $c[8]; Counts = $c[9]; Ms = $c[10]; Note = $(if ($c.Count -ge 12) { $c[11] } else { '' }) }
            }
        })
    $since = [DateTimeOffset]::Now.AddHours(-$LookbackHours)
    $recentBad = @($rows | Where-Object { $_.Time -ge $since -and ($_.Status -ne 'OK' -or $_.Note -match 'CẢNH BÁO') })
    foreach ($b in $recentBad) { $problems.Add(("Nhật ký {0:yyyy-MM-dd HH:mm} {1} {2} {3}: {4}" -f $b.Time, $b.Status, $b.Kind, $b.File, $b.Note)) }
    $ok = @($rows | Where-Object { $_.Status -eq 'OK' } | Sort-Object Time)
    if (-not $ok.Count) { throw 'backup-log.txt chưa có bản sao OK nào' }
    $last = $ok[-1]
    $age = ([DateTimeOffset]::Now - $last.Time).TotalHours
    $summary = ("Bản OK mới nhất: {0} ({1}, {2:yyyy-MM-dd HH:mm:ss zzz}, {3:N1} giờ trước, {4} B, migration {5}, {6})" -f $last.File, $last.Kind, $last.Time, $age, $last.Size, $last.Migration, $last.Counts)
    Write-MsaLog -Level INFO -Message $summary
    if ($age -gt $MaxAgeHours) { $problems.Add(("Bản OK mới nhất cũ {0:N1} giờ > {1} giờ (RPO, ADR-004 §4.7)" -f $age, $MaxAgeHours)) }
    $file = Join-Path $BackupDir $last.File
    if (-not (Test-Path -LiteralPath $file)) { throw "Bản sao trong nhật ký không còn: $file" }
    $sha = Get-MsaSha256 $file
    if ($sha -ne $last.Sha.ToUpperInvariant()) { $problems.Add("SHA-256 tệp $sha khác nhật ký $($last.Sha)") }
    $shaFile = "$file.sha256"
    if (-not (Test-Path -LiteralPath $shaFile)) { $problems.Add("Thiếu $shaFile (restore sẽ từ chối)") }
    elseif ((Read-MsaSha256File $shaFile) -ne $sha) { $problems.Add("SHA-256 tệp khác $shaFile") }
    if (-not $SkipVerify) {
        $r = Invoke-MsaBackupTool -ToolPath $BackupToolPath -ArgumentList @('verify', '--file', $file)
        if ($r.ExitCode -ne 0) { $problems.Add("MSA.Backup verify mã $($r.ExitCode)") }
    }
} catch { $problems.Add($_.Exception.Message) }

$ok = $problems.Count -eq 0
if ($ok) { Write-MsaLog -Level PASS -Message "Sao lưu đạt. $summary" } else { foreach ($p in $problems) { Write-MsaLog -Level FAIL -Message $p } }
if ($EventLogSource) {
    try {
        $msg = if ($ok) { "MSA: sao lưu đạt. $summary" } else { "MSA: kiểm sao lưu KHÔNG ĐẠT ($BackupDir). " + ($problems -join ' | ') }
        Write-EventLog -LogName Application -Source $EventLogSource -EventId $(if ($ok) { 3300 } else { 3301 }) -EntryType $(if ($ok) { 'Information' } else { 'Error' }) -Message $msg
    } catch { Write-MsaLog -Level WARN -Message "Không ghi được Event Log nguồn '$EventLogSource': $($_.Exception.Message) (đăng ký nguồn bằng Install-MsaIisServer.ps1)" }
}
if ($ok) { exit 0 } else { exit 1 }
