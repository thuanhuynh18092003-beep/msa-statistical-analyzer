<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.8 bước 2–5, deployment.md §6.5.2): triển khai một gói phát hành lên máy chủ đã dựng bằng Install-MsaIisServer.ps1.

.DESCRIPTION
  1. Kiểm SHA-256 của gói .zip với tệp .zip.sha256 (hoặc -ExpectedSha256).
  2. Giải nén vào <AppRoot>\releases\.incoming-<Version>, kiểm từng tệp theo publish-manifest.txt, rồi chuyển thành
     <AppRoot>\releases\<Version> (web) và <AppRoot>\tools\MSA.Backup-<Version> (công cụ sao lưu). Không ghi đè phiên bản đã có.
  3. Kiểm tĩnh gói (Test-MsaPublishPackage.ps1).
  4. Sao lưu "trước triển khai" bằng MSA.Backup hiện hành (--kind predeploy); mã khác 0 thì dừng, không đổi gì.
  5. Dừng ứng dụng (IIS: app_offline.htm + dừng App Pool; Service: dừng dịch vụ; None: người vận hành tự dừng).
  6. Đổi junction <AppRoot>\current và <AppRoot>\tools\MSA.Backup sang phiên bản mới.
  7. (Tùy chọn, lần đầu bản có đăng nhập) create-admin trong lúc ứng dụng còn dừng; mật khẩu hỏi trên console (không qua biến môi trường).
  8. Khởi động, chờ /healthz = 200, kiểm nhanh trang đăng nhập và tệp tĩnh nén.
  9. Ghi <AppRoot>\deploy-log.txt; dọn phiên bản cũ, giữ -KeepReleases bản gần nhất (không bao giờ xóa bản đang chạy hoặc bản trước).

  Lỗi ở bước 5–8: script dừng và in lệnh rollback (Invoke-MsaRollback.ps1) kèm bản sao "trước triển khai".

.EXAMPLE
  .\Deploy-MsaRelease.ps1 -PackageZip D:\Drop\MSA-2026.12.27-1.zip -AppRoot D:\Apps\MSA -DatabasePath D:\MSAData\msa-analyzer.db `
     -BackupDir E:\MSABackup -HealthUrl https://msa.nhamay.local/healthz -AppPoolName MSA
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$PackageZip,
    [string]$ExpectedSha256,
    [string]$Version,
    [Parameter(Mandatory = $true)][string]$AppRoot,
    [Parameter(Mandatory = $true)][string]$DatabasePath,
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [Parameter(Mandatory = $true)][string]$HealthUrl,
    [ValidateSet('IIS', 'Service', 'Custom', 'None')][string]$HostingMode = 'IIS',
    [string]$AppPoolName = 'MSA',
    [string]$ServiceName,
    # HostingMode Custom: lệnh PowerShell dừng/khởi động ứng dụng (ví dụ trình quản lý dịch vụ riêng của IT).
    [string]$StopCommand,
    [string]$StartCommand,
    [string]$CaCertFile,
    [string[]]$Resolve = @(),
    [int]$HealthTimeoutSeconds = 180,
    [int]$KeepReleases = 3,
    [string]$CreateAdminUserName,
    [string]$CreateAdminDisplayName,
    # Mật khẩu tạm cho create-admin; không có thì hỏi trên console. Không truyền qua biến môi trường hay tệp.
    [securestring]$CreateAdminPassword,
    [string]$Dotnet = 'dotnet',
    [switch]$SkipPredeployBackup,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
$started = Get-Date
if (-not $Version) { $Version = [IO.Path]::GetFileNameWithoutExtension($PackageZip) -replace '^MSA-', '' }
if ($Version -notmatch '^[0-9A-Za-z._-]+$') { throw "Tên phiên bản không hợp lệ: $Version" }
# QS-49-2: -AppRoot không tồn tại (gõ sai hoặc máy chưa dựng) thì dừng trước khi mở nhật ký, không tạo thư mục nào ở đường dẫn đó.
if (-not (Test-Path -LiteralPath $AppRoot -PathType Container)) {
    throw ("Không có thư mục -AppRoot '{0}'. Kiểm lại đường dẫn; máy chủ mới thì chạy Install-MsaIisServer.ps1 trước (runbook-trien-khai.md §4). Chưa thay đổi gì trên máy chủ." -f $AppRoot)
}
if (-not $LogFile) { $LogFile = Join-Path $AppRoot ("deploy-logs\deploy-{0}-{1:yyyyMMdd_HHmmss}.log" -f $Version, (Get-Date)) }
Start-MsaLog -Path $LogFile
$releases = Join-Path $AppRoot 'releases'
$current = Join-Path $AppRoot 'current'
$toolLink = Join-Path $AppRoot 'tools\MSA.Backup'
$target = Join-Path $releases $Version
$toolTarget = Join-Path $AppRoot "tools\MSA.Backup-$Version"
$previous = Get-MsaJunctionTarget $current
$entry = [ordered]@{ Action = 'deploy'; Result = 'FAIL'; Version = $Version; Previous = $(if ($previous) { Split-Path -Leaf $previous } else { '' }) }
Write-MsaLog -Level STEP -Message "Triển khai $Version (đang chạy: $($entry.Previous)), HostingMode=$HostingMode"
# QS-R33-1: máy chưa dựng bằng Install-MsaIisServer.ps1 thì dừng trước khi giải nén (không tạo gì trong releases\ hay tools\).
$missingDirs = @(@($releases, (Join-Path $AppRoot 'tools')) | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Container) })
if ($missingDirs.Count) {
    $msg = ("Thiếu thư mục {0}: máy chủ chưa được dựng bằng Install-MsaIisServer.ps1 với -AppRoot '{1}' (runbook-trien-khai.md §4, deployment.md §7). " +
        "Chạy Install-MsaIisServer.ps1 trước rồi triển khai lại. Chưa thay đổi gì trên máy chủ (gói, current, CSDL giữ nguyên).") -f ($missingDirs -join ', '), $AppRoot
    Write-MsaLog -Level FAIL -Message $msg
    throw $msg
}

# 1. SHA-256 gói
$zipHash = Get-MsaSha256 $PackageZip
if (-not $ExpectedSha256) {
    $shaFile = "$PackageZip.sha256"
    if (-not (Test-Path -LiteralPath $shaFile)) { throw "Thiếu $shaFile và -ExpectedSha256: không triển khai gói chưa đối chiếu SHA-256." }
    $ExpectedSha256 = Read-MsaSha256File $shaFile
}
if ($zipHash -ne $ExpectedSha256.ToUpperInvariant()) { throw "SHA-256 gói $zipHash khác giá trị mong đợi $ExpectedSha256. Dừng." }
$entry.PackageSha256 = $zipHash
Write-MsaLog -Level PASS -Message "SHA-256 gói khớp: $zipHash"

# 2. giải nén + kiểm từng tệp
if (Test-Path -LiteralPath $target) { throw "Đã có $target. Không ghi đè phiên bản đã triển khai; dùng tên phiên bản mới." }
$incoming = Join-Path $releases ".incoming-$Version"
if ($PSCmdlet.ShouldProcess($target, 'Giải nén và kiểm publish-manifest')) {
  $placedTarget = $false; $placedTool = $false
  try {
    if (Test-Path -LiteralPath $incoming) { Remove-Item -LiteralPath $incoming -Recurse -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($PackageZip, $incoming)
    $pm = Join-Path $incoming 'publish-manifest.txt'
    if (-not (Test-Path -LiteralPath $pm)) { throw 'Gói không có publish-manifest.txt' }
    $bad = 0; $n = 0
    foreach ($line in Get-Content -LiteralPath $pm -Encoding UTF8) {
        if (-not $line) { continue }
        $i = $line.LastIndexOf(' '); $rel = $line.Substring(0, $i); $h = $line.Substring($i + 1)
        $f = Join-Path $incoming $rel; $n++
        if (-not (Test-Path -LiteralPath $f) -or (Get-MsaSha256 $f) -ne $h) { $bad++; Write-MsaLog -Level FAIL -Message "Sai/thiếu tệp: $rel" }
    }
    if ($bad) { throw "$bad/$n tệp không khớp publish-manifest.txt" }
    Write-MsaLog -Level PASS -Message "$n tệp khớp publish-manifest.txt"
    $r = Invoke-MsaProcess -FilePath powershell.exe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Test-MsaPublishPackage.ps1'), '-PackagePath', (Join-Path $incoming 'MSA.Analyzer.Web'), '-BackupPackagePath', (Join-Path $incoming 'MSA.Backup'))
    if ($r.ExitCode -ne 0) { throw 'Kiểm tĩnh gói có FAIL' }
    Move-Item -LiteralPath (Join-Path $incoming 'MSA.Analyzer.Web') -Destination $target
    $placedTarget = $true
    # F-033-01 / BUG-067 (TASK-033): ứng dụng luôn tạo <content root>\App_Data khi khởi động, kể cả khi CSDL ở thư mục khác. Thư mục gói chỉ có
    # Read & Execute cho App Pool (deployment.md §7.3) nên tạo sẵn thư mục rỗng ở đây (quyền quản trị) để ứng dụng không dừng vì UnauthorizedAccessException.
    # Cách né tạm: sau khi DEV-FIX-067 (Program.cs chỉ tạo App_Data khi CSDL nằm trong đó) vào main và mọi bản còn giữ để rollback đều có bản sửa,
    # có thể bỏ dòng này (và dòng tương ứng ở Invoke-MsaRollback.ps1); P-29 vẫn chặn App_Data có tệp.
    New-Item -ItemType Directory -Force -Path (Join-Path $target 'App_Data') | Out-Null
    if (Test-Path -LiteralPath $toolTarget) { throw "Đã có $toolTarget" }
    Move-Item -LiteralPath (Join-Path $incoming 'MSA.Backup') -Destination $toolTarget
    $placedTool = $true
    Copy-Item -LiteralPath (Join-Path $incoming 'release-info.txt') -Destination (Join-Path $target 'release-info.txt') -Force
    Copy-Item -LiteralPath $pm -Destination (Join-Path $target 'publish-manifest.txt') -Force
    Remove-Item -LiteralPath $incoming -Recurse -Force
    Write-MsaLog -Level PASS -Message "Đã đặt $target và $toolTarget"
  } catch {
    # QS-R33-1: lỗi ở bước 2–3 (trước khi dừng ứng dụng, chưa đổi current/CSDL) → dọn thư mục tạm và các thư mục do chính lượt này tạo,
    # để chạy lại cùng -Version được. Không đụng thư mục đã có từ trước (ví dụ tools\MSA.Backup-<Version> của lượt khác).
    $err = $_
    Write-MsaLog -Level FAIL -Message ("Bước giải nén/kiểm gói lỗi: {0}" -f $err.Exception.Message)
    $cleanup = @(); if (Test-Path -LiteralPath $incoming) { $cleanup += $incoming }
    if ($placedTarget) { $cleanup += $target }; if ($placedTool) { $cleanup += $toolTarget }
    foreach ($d in $cleanup) {
        try { Remove-Item -LiteralPath $d -Recurse -Force; Write-MsaLog -Level INFO -Message "Đã dọn $d" }
        catch { Write-MsaLog -Level WARN -Message ("Không dọn được {0}: {1}. Xóa tay trước khi chạy lại." -f $d, $_.Exception.Message) }
    }
    Write-MsaLog -Level INFO -Message 'Chưa dừng ứng dụng, chưa đổi current, chưa sao lưu hay ghi CSDL.'
    throw $err
  }
}

# 4. sao lưu trước triển khai
$toolNow = if (Test-Path -LiteralPath (Join-Path $toolLink 'MSA.Backup.exe')) { Join-Path $toolLink 'MSA.Backup.exe' } else { Join-Path $toolTarget 'MSA.Backup.exe' }
$hasDb = Test-Path -LiteralPath $DatabasePath
if ($SkipPredeployBackup) { Write-MsaLog -Level WARN -Message 'BỎ QUA sao lưu trước triển khai (-SkipPredeployBackup). Không dùng trên Production (deployment.md §6.5.1).' }
elseif (-not $hasDb) { Write-MsaLog -Level WARN -Message "Chưa có CSDL $DatabasePath (lần cài đầu): không có gì để sao lưu." }
elseif ($PSCmdlet.ShouldProcess($DatabasePath, 'Sao lưu predeploy')) {
    $before = @(Get-ChildItem -LiteralPath $BackupDir -Filter '*_predeploy_*.db' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    $r = Invoke-MsaBackupTool -ToolPath $toolNow -ArgumentList @('backup', '--database', $DatabasePath, '--target', $BackupDir, '--kind', 'predeploy')
    if ($r.ExitCode -ne 0) { throw "Sao lưu predeploy thất bại (mã $($r.ExitCode)). Không triển khai." }
    $new = @(Get-ChildItem -LiteralPath $BackupDir -Filter '*_predeploy_*.db' | Where-Object { $before -notcontains $_.FullName } | Sort-Object LastWriteTime -Descending)
    if ($new.Count) { $entry.BackupFile = $new[0].FullName; $entry.BackupSha256 = Get-MsaSha256 $new[0].FullName }
    Write-MsaLog -Level PASS -Message "Bản sao predeploy: $($entry.BackupFile) ($($entry.BackupSha256))"
}

$rollbackHint = {
    # QS-33-3: lần triển khai đầu không có bản trước để quay về (Invoke-MsaRollback từ chối _placeholder vì không có MSA.Analyzer.Web.dll).
    if (-not $entry.Previous -or $entry.Previous -eq '_placeholder') {
        Write-MsaLog -Level WARN -Message (("Lần triển khai đầu: không có phiên bản trước để rollback. Đưa site về trang giữ chỗ: dừng App Pool, " +
            "đặt lại junction '{0}' tới '{1}' (runbook-trien-khai.md §5, mục 'Triển khai đầu lỗi'), sửa nguyên nhân rồi triển khai lại với -Version mới. " +
            "CSDL: {2}{3}") -f $current, (Join-Path $releases '_placeholder'), $DatabasePath, $(if ($entry.BackupFile) { " (bản predeploy: $($entry.BackupFile))" } else { '' }))
        return
    }
    Write-MsaLog -Level WARN -Message ("Rollback: .\Invoke-MsaRollback.ps1 -AppRoot '{0}' -ToVersion '{1}' -DatabasePath '{2}' -HealthUrl '{3}' -HostingMode {4}{5}" -f $AppRoot, $entry.Previous, $DatabasePath, $HealthUrl, $HostingMode, $(if ($entry.BackupFile) { " [-RestoreBackup '$($entry.BackupFile)']" } else { '' }))
}
try {
    # 5–6. dừng, đổi junction
    if ($PSCmdlet.ShouldProcess($current, "Dừng ứng dụng và trỏ sang $target")) {
        if ($previous) { Stop-MsaApplication -HostingMode $HostingMode -SitePath $current -AppPoolName $AppPoolName -ServiceName $ServiceName -Command $StopCommand }
        $offlineOld = if ($previous) { Join-Path $previous 'app_offline.htm' } else { $null }
        Set-MsaJunction -Path $current -Target $target
        if ($offlineOld -and (Test-Path -LiteralPath $offlineOld) -and $HostingMode -ne 'IIS') { Remove-Item -LiteralPath $offlineOld -Force }
        Set-MsaJunction -Path $toolLink -Target $toolTarget
        Write-MsaLog -Level PASS -Message "current -> $target; tools\MSA.Backup -> $toolTarget"
    }
    # 7. create-admin (lần đầu bản có đăng nhập)
    if ($CreateAdminUserName -and $PSCmdlet.ShouldProcess($DatabasePath, "create-admin $CreateAdminUserName")) {
        $cs = "Data Source=$DatabasePath;Default Timeout=30"
        if ($CreateAdminPassword) { $p1 = $CreateAdminPassword; $p2 = $CreateAdminPassword }
        else { $p1 = Read-Host -AsSecureString "Mật khẩu tạm cho '$CreateAdminUserName' (tối thiểu 10 ký tự)"; $p2 = Read-Host -AsSecureString 'Nhập lại mật khẩu' }
        $b1 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($p1); $b2 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($p2)
        try {
            $s1 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b1); $s2 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b2)
            if ($s1 -cne $s2) { throw 'Hai lần nhập mật khẩu khác nhau.' }
            $a = @((Join-Path $target 'MSA.Analyzer.Web.dll'), 'create-admin', '--username', $CreateAdminUserName)
            if ($CreateAdminDisplayName) { $a += @('--display-name', $CreateAdminDisplayName) }
            $a += @('--environment', 'Production', '--ConnectionStrings:AnalyzerDatabase', $cs)
            $r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList $a -WorkingDirectory $target -StandardInput ($s1 + "`n") -RemoveEnvironment @('MSA_ADMIN_PASSWORD') -SecretValues @($s1)
        } finally {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b1); [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b2); $s1 = $null; $s2 = $null
        }
        if ($r.ExitCode -ne 0) { throw "create-admin mã $($r.ExitCode)" }
        if ($r.StdOut -notmatch [regex]::Escape($DatabasePath)) { throw "create-admin không ghi vào $DatabasePath (xem dòng CSDL: ở trên)" }
        Write-MsaLog -Level PASS -Message "create-admin mã 0 trên $DatabasePath"
    }
    # 8. khởi động + kiểm nhanh
    if ($PSCmdlet.ShouldProcess($HealthUrl, 'Khởi động và kiểm /healthz')) {
        Start-MsaApplication -HostingMode $HostingMode -SitePath $current -AppPoolName $AppPoolName -ServiceName $ServiceName -Command $StartCommand
        if ($HostingMode -eq 'IIS' -and $previous -and (Test-Path -LiteralPath (Join-Path $previous 'app_offline.htm'))) { Remove-Item -LiteralPath (Join-Path $previous 'app_offline.htm') -Force }
        if (-not (Wait-MsaHttpStatus -Url $HealthUrl -ExpectedStatus 200 -TimeoutSeconds $HealthTimeoutSeconds -CaCertFile $CaCertFile -Resolve $Resolve)) { throw '/healthz không về 200' }
        Write-MsaLog -Level PASS -Message "$HealthUrl = 200"
        # Ứng dụng phải dùng đúng CSDL cấu hình (biến môi trường App Pool đã áp): tệp dấu vết <tên CSDL>.instance cạnh CSDL vừa được ghi,
        # và gói phát hành không có App_Data (nếu có: ứng dụng đã tạo CSDL mặc định trong thư mục gói vì thiếu ConnectionStrings__AnalyzerDatabase).
        $inst = [IO.Path]::ChangeExtension($DatabasePath, '.instance')
        if (-not (Test-Path -LiteralPath $inst) -or (Get-Item -LiteralPath $inst).LastWriteTime -lt $started) { throw "Không thấy $inst được ghi sau khi khởi động: ứng dụng có thể không dùng CSDL $DatabasePath (kiểm biến môi trường App Pool)." }
        if (@(Get-ChildItem -LiteralPath (Join-Path $target 'App_Data') -File -ErrorAction SilentlyContinue).Count) { throw "Thư mục $target\App_Data có tệp: ứng dụng đang dùng CSDL mặc định trong gói, không phải $DatabasePath." }
        Write-MsaLog -Level PASS -Message "Ứng dụng dùng đúng CSDL ($inst cập nhật lúc $((Get-Item -LiteralPath $inst).LastWriteTime.ToString('HH:mm:ss'))), App_Data trong gói rỗng"
        Write-MsaLog -Level PASS -Message "$HealthUrl = 200"
        $base = $HealthUrl -replace '/healthz$', ''
        $curl = Join-Path $env:windir 'System32\curl.exe'
        $ca = @(); if ($CaCertFile) { $ca = @('--cacert', $CaCertFile) }; foreach ($x in $Resolve) { $ca += @('--resolve', $x) }
        $hdr = (& $curl -sS -D - -o NUL @ca "$base/Account/Login") -join "`n"
        $csp = @([regex]::Matches($hdr, '(?im)^content-security-policy:')).Count
        if ($hdr -notmatch '^HTTP/\S+ 200' -or $csp -ne 1) { throw "Trang đăng nhập: cần 200 và đúng một CSP (thấy: $($hdr -split "`n" | Select-Object -First 1), CSP x$csp)" }
        $size = (& $curl -sS -o NUL -w '%{size_download}' -H 'Accept-Encoding: gzip, br' @ca "$base/css/site.css")
        if ([int]$size -le 0) { throw "site.css nén trả 0 byte (deployment.md §3)" }
        Write-MsaLog -Level PASS -Message "Trang đăng nhập 200, CSP x1; site.css nén $size B"
    }
    $entry.Result = 'OK'
} catch {
    Write-MsaLog -Level FAIL -Message $_.Exception.Message
    & $rollbackHint
    $entry.Note = $_.Exception.Message
    throw
} finally {
    $entry.DurationSeconds = [int]((Get-Date) - $started).TotalSeconds
    if (-not $WhatIfPreference) { Add-MsaDeployLog -AppRoot $AppRoot -Entry $entry }
}

# 9. dọn phiên bản cũ
$keep = @((Split-Path -Leaf $target), $entry.Previous, '_placeholder')
$old = @(Get-ChildItem -LiteralPath $releases -Directory | Where-Object { $keep -notcontains $_.Name -and $_.Name -notlike '.incoming-*' } | Sort-Object CreationTime -Descending)
$removeCount = [Math]::Max(0, $old.Count - [Math]::Max(0, $KeepReleases - 2))
foreach ($d in ($old | Select-Object -Last $removeCount)) {
    # QS-33-1: App_Data của bản cũ có tệp (ví dụ CSDL mặc định lạc do biến môi trường App Pool chưa áp) → không xóa, để quản trị xem.
    $stray = @(Get-ChildItem -LiteralPath (Join-Path $d.FullName 'App_Data') -Recurse -File -Force -ErrorAction SilentlyContinue)
    if ($stray.Count) { Write-MsaLog -Level WARN -Message ("Không xóa phiên bản cũ {0}: App_Data có {1} tệp ({2}). Kiểm tra tay rồi xóa (deployment.md §7.3)." -f $d.Name, $stray.Count, (($stray | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ', ')); continue }
    if ($PSCmdlet.ShouldProcess($d.FullName, 'Xóa phiên bản cũ (giữ ' + $KeepReleases + ' bản)')) {
        Remove-Item -LiteralPath $d.FullName -Recurse -Force
        $t = Join-Path $AppRoot "tools\MSA.Backup-$($d.Name)"
        if (Test-Path -LiteralPath $t) { Remove-Item -LiteralPath $t -Recurse -Force }
        Write-MsaLog -Level INFO -Message "Đã xóa phiên bản cũ $($d.Name)"
    }
}
Write-MsaLog -Level STEP -Message ("Xong triển khai {0} trong {1} s. Chạy danh mục kiểm sau triển khai (deployment.md §10, go-live-checklist.md)." -f $Version, $entry.DurationSeconds)
