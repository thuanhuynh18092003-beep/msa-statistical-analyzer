<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.6, monitoring.md): kiểm sức khỏe cơ bản cho tới khi IT nối công cụ giám sát (PO-T6). Chỉ đọc, không sửa gì.

.DESCRIPTION
  Mỗi mục in PASS/WARN/FAIL; mã thoát 0 khi không có FAIL, 1 khi có FAIL (WARN không đổi mã thoát trừ khi -WarnAsError).
    M-01  GET <BaseUrl>/healthz = 200 "Healthy" (qua đúng tên DNS; -CaCertFile/-Resolve để kiểm không cần đổi kho chứng chỉ/hosts).
    M-02  Hạn chứng chỉ máy chủ đọc từ bắt tay TLS: FAIL khi hết hạn, WARN khi còn < -CertWarnDays (30).
    M-03  Dung lượng trống ổ chứa CSDL, log, sao lưu: WARN < -DiskFreeWarnPercent (20%).
    M-04  Kích thước <CSDL>-wal: WARN > -WalWarnMB (500 MB; ADR-003 §4.2).
    M-05  Bản sao OK mới nhất trong backup-log.txt không cũ hơn -BackupMaxAgeHours (4 giờ trong ca).
    M-06  Event Log Application trong -EventLookbackMinutes: số sự kiện Error/Warning từ "IIS AspNetCore Module V2", ".NET Runtime"
          (logger EventLog của ứng dụng), "MSA.Monitor" (3301). WARN nếu có Error.
    M-07  (tùy chọn) Tệp log ứng dụng hôm nay (msa-yyyyMMdd.log và các tệp xoay theo cỡ msa-yyyyMMdd_NNN.log) có dòng
          "Phát hiện nhiều tiến trình cùng dùng CSDL" / "database is locked" → WARN. Đọc ở chế độ chia sẻ (FileShare ReadWrite, Delete)
          vì ứng dụng đang giữ tệp mở để ghi (DEV-FIX-069, BUG-069).
  Mỗi mục chạy riêng: lỗi đọc tệp/Event Log của một mục thành WARN của mục đó (M-01 lỗi thành FAIL), script luôn chạy tới dòng "Tổng",
  luôn ghi Event Log khi có FAIL và luôn trả mã thoát 0/1 như trên.
  -EventLogSource MSA.Monitor: khi có FAIL ghi Event Log Error 3310 (để công cụ giám sát của IT bắt).

.EXAMPLE
  .\Test-MsaHealth.ps1 -BaseUrl https://msa.nhamay.local -DatabasePath D:\MSAData\msa-analyzer.db -LogDir D:\MSALogs -BackupDir E:\MSABackup -EventLogSource MSA.Monitor
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BaseUrl,
    [string]$CaCertFile,
    [string[]]$Resolve = @(),
    [string]$DatabasePath,
    [string]$LogDir,
    [string]$BackupDir,
    [int]$CertWarnDays = 30,
    [int]$DiskFreeWarnPercent = 20,
    [int]$WalWarnMB = 500,
    [double]$BackupMaxAgeHours = 4,
    [int]$EventLookbackMinutes = 60,
    [string]$EventLogSource,
    [switch]$WarnAsError,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
if ($LogFile) { Start-MsaLog -Path $LogFile }
$res = New-Object System.Collections.Generic.List[object]
function Add-Result([string]$Id, [string]$Level, [string]$Detail) { $res.Add([pscustomobject]@{ Id = $Id; Level = $Level; Detail = $Detail }); Write-MsaLog -Level $Level -Message "$Id $Detail" }
# BUG-069: [IO.File]::ReadAllText mở tệp với FileShare.Read nên lỗi IOException khi ứng dụng (Serilog) đang giữ log mở để ghi.
# Mở chia sẻ ReadWrite + Delete: không chặn ứng dụng ghi, xoay hoặc xóa tệp; chỉ đọc.
function Read-MsaSharedText([string]$Path) {
    $fs = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try { $sr = New-Object IO.StreamReader($fs, (New-Object Text.UTF8Encoding($false)), $true); try { $sr.ReadToEnd() } finally { $sr.Dispose() } }
    finally { $fs.Dispose() }
}
# Mỗi mục chạy trong khối riêng: ngoại lệ không lường trước thành kết quả $OnError của mục đó, không dừng script (BUG-069 mục 2).
function Invoke-Check([string]$Id, [string]$OnError, [scriptblock]$Body) {
    try { & $Body } catch { Add-Result $Id $OnError ("Lỗi khi kiểm: {0}: {1}" -f $_.Exception.GetType().Name, $_.Exception.Message) }
}
$BaseUrl = $BaseUrl.TrimEnd('/')
$uri = [Uri]$BaseUrl
$curl = Join-Path $env:windir 'System32\curl.exe'

# M-01 (lỗi không lường trước của chính bước kiểm = FAIL: không chứng minh được ứng dụng sống)
Invoke-Check 'M-01' 'FAIL' {
    $a = @('-sS', '--max-time', '15', '-o', '-', '-w', "`n%{http_code}")
    if ($CaCertFile) { $a += @('--cacert', $CaCertFile) }
    foreach ($x in $Resolve) { $a += @('--resolve', $x) }
    # PS 5.1: với ErrorActionPreference=Stop, stderr của lệnh ngoài qua 2>&1 thành lỗi dừng script; tạm dùng Continue cho curl.
    $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = ((& $curl @a "$BaseUrl/healthz" 2>&1) | ForEach-Object { "$_" }) -join "`n" } finally { $ErrorActionPreference = $eap }
    $code = ($out -split "`n")[-1]; $body = (($out -split "`n") | Select-Object -SkipLast 1) -join ''
    if ($code -eq '200' -and $body -match 'Healthy') { Add-Result 'M-01' 'PASS' "/healthz 200 $body" } else { Add-Result 'M-01' 'FAIL' "/healthz trả '$code' '$body'" }
}

# M-02
Invoke-Check 'M-02' 'FAIL' {
    if ($uri.Scheme -eq 'https') {
        try {
            $ip = $uri.Host
            foreach ($x in $Resolve) { $p = $x -split ':'; if ($p[0] -eq $uri.Host) { $ip = $p[-1] } }
            $tcp = New-Object Net.Sockets.TcpClient($ip, $uri.Port)
            $ssl = New-Object Net.Security.SslStream($tcp.GetStream(), $false, ({ $true } -as [Net.Security.RemoteCertificateValidationCallback]))
            $ssl.AuthenticateAsClient($uri.Host)
            $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2($ssl.RemoteCertificate)
            $ssl.Dispose(); $tcp.Dispose()
            $days = [int]($cert.NotAfter - (Get-Date)).TotalDays
            $lvl = if ($days -lt 0) { 'FAIL' } elseif ($days -lt $CertWarnDays) { 'WARN' } else { 'PASS' }
            Add-Result 'M-02' $lvl ("Chứng chỉ {0} hết hạn {1:yyyy-MM-dd} (còn {2} ngày), thumbprint {3}" -f $cert.Subject, $cert.NotAfter, $days, $cert.Thumbprint)
        } catch { Add-Result 'M-02' 'FAIL' "Không đọc được chứng chỉ TLS: $($_.Exception.Message)" }
    } else { Add-Result 'M-02' 'WARN' "BaseUrl không dùng https ($BaseUrl)" }
}

# M-03
$seen = @{}
foreach ($p in @($DatabasePath, $LogDir, $BackupDir) | Where-Object { $_ }) {
    Invoke-Check 'M-03' 'WARN' {
        $root = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($p))
        if (-not $seen.ContainsKey($root)) {
            $seen[$root] = 1
            try {
                $d = New-Object IO.DriveInfo($root)
                $pct = [Math]::Round(100.0 * $d.AvailableFreeSpace / $d.TotalSize, 1)
                Add-Result 'M-03' $(if ($pct -lt $DiskFreeWarnPercent) { 'WARN' } else { 'PASS' }) ("Ổ {0}: trống {1}% ({2:N1} GB / {3:N1} GB)" -f $root, $pct, ($d.AvailableFreeSpace / 1GB), ($d.TotalSize / 1GB))
            } catch { Add-Result 'M-03' 'WARN' "Không đọc được dung lượng $root" }
        }
    }
}

# M-04
if ($DatabasePath) {
    Invoke-Check 'M-04' 'WARN' {
        $wal = "$DatabasePath-wal"
        if (Test-Path -LiteralPath $wal) {
            $mb = [Math]::Round((Get-Item -LiteralPath $wal).Length / 1MB, 1)
            Add-Result 'M-04' $(if ($mb -gt $WalWarnMB) { 'WARN' } else { 'PASS' }) "Kích thước -wal $mb MB (ngưỡng $WalWarnMB MB)"
        } else { Add-Result 'M-04' 'PASS' 'Không có tệp -wal (đã checkpoint hoặc ứng dụng dừng)' }
    }
}

# M-05
if ($BackupDir) {
    Invoke-Check 'M-05' 'WARN' {
        $journal = Join-Path $BackupDir 'backup-log.txt'
        if (Test-Path -LiteralPath $journal) {
            # Đọc chia sẻ: tác vụ sao lưu có thể đang ghi nhật ký đúng lúc này.
            $last = (Read-MsaSharedText $journal) -split "`r?`n" | Where-Object { $_ -and -not $_.StartsWith('#') -and ($_ -split "`t")[1] -eq 'OK' } | Select-Object -Last 1
            if ($last) {
                $t = [DateTimeOffset]::Parse(($last -split "`t")[0], [Globalization.CultureInfo]::InvariantCulture)
                $h = ([DateTimeOffset]::Now - $t).TotalHours
                Add-Result 'M-05' $(if ($h -gt $BackupMaxAgeHours) { 'WARN' } else { 'PASS' }) ("Bản sao OK mới nhất {0:N1} giờ trước ({1})" -f $h, ($last -split "`t")[3])
            } else { Add-Result 'M-05' 'FAIL' 'Nhật ký sao lưu chưa có bản OK' }
        } else { Add-Result 'M-05' 'WARN' "Không đọc được $journal (tài khoản chạy kiểm cần quyền đọc thư mục sao lưu)" }
    }
}

# M-06
Invoke-Check 'M-06' 'WARN' {
    $since = (Get-Date).AddMinutes(-$EventLookbackMinutes)
    $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = @('IIS AspNetCore Module V2', '.NET Runtime', 'MSA.Monitor'); Level = @(2, 3); StartTime = $since } -ErrorAction SilentlyContinue)
    # .NET Runtime ghi sự kiện của mọi ứng dụng .NET trên máy. Sự kiện 1026 (ngoại lệ không xử lý) có dòng "Application: <exe>": chỉ tính
    # w3wp.exe / MSA.*. Sự kiện 1000 (logger EventLog của ASP.NET Core) không ghi tên tiến trình nên vẫn tính hết: máy chủ nên chỉ chạy MSA
    # (diễn tập TASK-033 trên máy dùng chung thấy hàng trăm sự kiện 1000 của tiến trình test khác).
    $ev = @($ev | Where-Object { -not ($_.ProviderName -eq '.NET Runtime' -and $_.Id -eq 1026) -or $_.Message -match '^Application: (w3wp|MSA\.[A-Za-z.]+)\.exe' })
    $err = @($ev | Where-Object { $_.Level -eq 2 })
    Add-Result 'M-06' $(if ($err.Count) { 'WARN' } else { 'PASS' }) ("Event Log {0} phút: {1} Error, {2} Warning (IIS AspNetCore Module V2, .NET Runtime, MSA.Monitor)" -f $EventLookbackMinutes, $err.Count, ($ev.Count - $err.Count))
    foreach ($e in ($err | Select-Object -First 3)) { Write-MsaLog -Level INFO -Message ("  {0:yyyy-MM-dd HH:mm:ss} {1} {2}: {3}" -f $e.TimeCreated, $e.ProviderName, $e.Id, (($e.Message -split "`r?`n")[0])) }
}

# M-07
if ($LogDir) {
    Invoke-Check 'M-07' 'WARN' {
        $stamp = '{0:yyyyMMdd}' -f (Get-Date)
        # Serilog xoay theo ngày và theo cỡ (FileSizeLimitBytes, rollOnFileSizeLimit): msa-yyyyMMdd.log, msa-yyyyMMdd_001.log, …
        $files = @(Get-ChildItem -LiteralPath $LogDir -File -Filter "msa-$stamp*.log" -ErrorAction Stop | Where-Object { $_.Name -match "^msa-$stamp(_\d+)?\.log$" } | Sort-Object Name)
        if ($files.Count -eq 0) {
            Add-Result 'M-07' 'WARN' ("Chưa có {0} (tài khoản chạy kiểm cần quyền đọc thư mục log, hoặc ứng dụng chưa ghi log hôm nay)" -f (Join-Path $LogDir "msa-$stamp.log"))
        } else {
            $multi = 0; $locked = 0; $gate = 0; $unread = @()
            foreach ($f in $files) {
                try {
                    $txt = Read-MsaSharedText $f.FullName
                    $multi += ([regex]::Matches($txt, 'Phát hiện nhiều tiến trình cùng dùng CSDL')).Count
                    $locked += ([regex]::Matches($txt, 'database is locked')).Count
                    $gate += ([regex]::Matches($txt, 'Hết thời gian chờ cổng ghi')).Count
                    $txt = $null
                } catch { $unread += ("{0} ({1})" -f $f.Name, $_.Exception.Message) }
            }
            $detail = "Log hôm nay ({0} tệp): 'nhiều tiến trình' {1}, 'database is locked' {2}, 'hết thời gian chờ cổng ghi' {3}" -f $files.Count, $multi, $locked, $gate
            if ($unread.Count) { Add-Result 'M-07' 'WARN' ("{0}; không đọc được: {1}" -f $detail, ($unread -join '; ')) }
            else { Add-Result 'M-07' $(if ($multi -or $locked) { 'WARN' } else { 'PASS' }) $detail }
        }
    }
}

$fails = @($res | Where-Object { $_.Level -eq 'FAIL' }); $warns = @($res | Where-Object { $_.Level -eq 'WARN' })
$bad = $fails.Count -gt 0 -or ($WarnAsError -and $warns.Count -gt 0)
Write-MsaLog -Level STEP -Message ("Tổng: {0} FAIL, {1} WARN" -f $fails.Count, $warns.Count)
if ($EventLogSource -and $bad) {
    try { Write-EventLog -LogName Application -Source $EventLogSource -EventId 3310 -EntryType Error -Message ("MSA giám sát: " + (($fails + $warns | ForEach-Object { "$($_.Id) $($_.Level) $($_.Detail)" }) -join ' | ')) }
    catch { Write-MsaLog -Level WARN -Message "Không ghi được Event Log: $($_.Exception.Message)" }
}
if ($bad) { exit 1 } else { exit 0 }
