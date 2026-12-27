<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.1–4.3, deployment.md §6–7): dựng hoặc cập nhật máy chủ IIS cho MSA Statistical Analyzer. Chạy lại nhiều lần được.

.DESCRIPTION
  Mỗi bước kiểm trạng thái hiện có rồi mới đổi; chạy lại với cùng tham số không đổi gì thêm. Hỗ trợ -WhatIf (chỉ in việc sẽ làm)
  và -CheckOnly (chỉ chạy kiểm tra trước, không đổi gì). Mọi giá trị môi trường là tham số (không hardcode tên máy, thumbprint, tài khoản).

  Kiểm tra trước (P-xx): quyền Administrator, dịch vụ W3SVC, module IIS Application Initialization (warmup.dll, tính năng Web-AppInit),
  Request Filtering, ASP.NET Core Module V2 (Hosting Bundle), runtime ASP.NET Core 10, chứng chỉ (LocalMachine\My, có khóa riêng,
  còn hạn, SAN có tên DNS, EKU Server Authentication), tài khoản sao lưu tồn tại, CSDL không nằm trên ổ mạng, thư mục sao lưu khác ổ,
  phông PDF tồn tại, không còn biến MSA_ADMIN_PASSWORD ở cấp máy/người dùng.

  Việc làm (theo thứ tự):
    1. Thư mục <AppRoot>\releases, <AppRoot>\tools, <DataDir>, <KeysDir>, <LogDir>, <BackupDir>; nếu chưa có <AppRoot>\current thì tạo
       junction tới bản giữ chỗ releases\_placeholder (chỉ có app_offline.htm) để site không trỏ vào thư mục rỗng.
    2. App Pool: No Managed Code, Integrated, 1 worker, Disable Overlapped Recycle, không recycle định kỳ, Idle Time-out 0,
       Load User Profile, ApplicationPoolIdentity, AlwaysRunning (ADR-004 §4.1).
    3. Biến môi trường ở cấp App Pool (applicationHost.config), gồm Authentication:* và Qr:Enabled=false; không đặt trong web.config.
    4. Quyền NTFS theo ADR-004 §4.1 / deployment.md §7.3: bỏ kế thừa và đặt ACL tường minh ở MỌI thư mục, gồm <AppRoot>
       (Administrators, SYSTEM: F; App Pool, tài khoản sao lưu: RX) và thư mục dữ liệu/khóa/log/sao lưu; gỡ ACE của nhóm rộng; kiểm lại
       sau khi đặt. Chỉ đổi khi ACL hiện có khác mong muốn (lũy đẳng; -WhatIf/-CheckOnly không đổi gì). Kiểm trước P-18 báo ACL hiện có.
    5. Site: trỏ <AppRoot>\current, dùng App Pool, preloadEnabled=true (applicationDefaults và ứng dụng gốc), binding https SNI cho
       từng tên DNS, (tùy chọn) binding http chỉ để ứng dụng chuyển hướng sang https, limits maxConnections, serverAutoStart.
    6. Gắn chứng chỉ cho từng hostnameport bằng netsh http (SNI), thay khi thumbprint khác.
    7. Nguồn Event Log 'MSA.Monitor' cho script giám sát/kiểm sao lưu.
    8. Khởi động App Pool và site; kiểm tĩnh lại bằng Test-MsaPublishPackage.ps1 với applicationHost.config thật.

  Chế độ diễn tập (không dùng trên máy chủ thật): -AppcmdPath/-ApplicationHostConfigPath trỏ appcmd.exe và applicationhost.config của
  IIS Express để chạy đúng các lệnh appcmd ở bước 2, 3, 5 trên một tệp cấu hình riêng; -SkipPrecheck, -SkipAcl, -SkipSslBinding,
  -SkipServiceControl, -SkipEventLog bỏ các bước cần IIS thật/quyền quản trị; -AppPoolAccount thay danh tính App Pool khi đặt ACL.

.EXAMPLE
  # Kiểm tra trước, không đổi gì:
  .\Install-MsaIisServer.ps1 @cfg -CheckOnly
.EXAMPLE
  # Xem việc sẽ làm:
  .\Install-MsaIisServer.ps1 @cfg -WhatIf
.EXAMPLE
  $cfg = Import-PowerShellDataFile .\msa-staging.psd1   # mẫu: msa-server.example.psd1
  .\Install-MsaIisServer.ps1 @cfg
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$SiteName = 'MSA',
    [string]$AppPoolName = 'MSA',
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9.-]+$')][string]$HostName,
    [ValidatePattern('^[A-Za-z0-9.-]+$')][string[]]$AdditionalHostNames = @(),
    [ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$CertificateThumbprint,
    [int]$HttpsPort = 443,
    # 0 = không có binding http. Khác 0: binding http chỉ để ứng dụng chuyển hướng sang https (UseHttpsRedirection).
    [int]$HttpRedirectPort = 80,
    # 1 = SNI (mặc định, cần netsh http hostnameport ở bước 6). 0 chỉ dùng khi chứng chỉ gắn theo IP:port (ví dụ diễn tập IIS Express).
    [ValidateSet(0, 1)][int]$HttpsSslFlags = 1,
    [string]$AppRoot = 'D:\Apps\MSA',
    [string]$DataDir = 'D:\MSAData',
    [string]$KeysDir,
    [string]$LogDir = 'D:\MSALogs',
    [string]$BackupDir = 'E:\MSABackup',
    [string]$DatabaseFileName = 'msa-analyzer.db',
    [Parameter(Mandatory = $true)][string]$BackupAccount,
    [string]$AppPoolAccount,
    [string]$FontPath = (Join-Path $env:windir 'Fonts\arial.ttf'),
    [ValidateRange(1, 3650)][int]$HstsMaxAgeDays = 1,
    [ValidateSet('SameAsRequest', 'Always')][string]$CookieSecurePolicy = 'SameAsRequest',
    [ValidateRange(1, 1440)][int]$IdleTimeoutMinutes = 30,
    [ValidateRange(1, 168)][int]$AbsoluteTimeoutHours = 12,
    [int]$MaxConnections = 500,
    [hashtable]$ExtraEnvironment = @{},
    [switch]$PruneEnvironment,
    [switch]$CheckOnly,
    [switch]$AllowSelfSignedCertificate,
    # Diễn tập/nâng cao:
    [string]$AppcmdPath = (Join-Path $env:windir 'System32\inetsrv\appcmd.exe'),
    [string]$ApplicationHostConfigPath,
    [switch]$SkipPrecheck,
    [switch]$SkipAcl,
    [switch]$SkipSslBinding,
    [switch]$SkipServiceControl,
    [switch]$SkipEventLog,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
if (-not $LogFile) { $LogFile = Join-Path ([IO.Path]::GetTempPath()) ("msa-install-{0:yyyyMMdd_HHmmss}.log" -f (Get-Date)) }
Start-MsaLog -Path $LogFile
$AppRoot = [IO.Path]::GetFullPath($AppRoot).TrimEnd("\\"); $DataDir = [IO.Path]::GetFullPath($DataDir).TrimEnd("\\")
$LogDir = [IO.Path]::GetFullPath($LogDir).TrimEnd("\\"); $BackupDir = [IO.Path]::GetFullPath($BackupDir).TrimEnd("\\")
if (-not $KeysDir) { $KeysDir = Join-Path $DataDir 'keys' }
$KeysDir = [IO.Path]::GetFullPath($KeysDir).TrimEnd("\\")
if ($ApplicationHostConfigPath) { $ApplicationHostConfigPath = [IO.Path]::GetFullPath($ApplicationHostConfigPath) }
if (-not $AppPoolAccount) { $AppPoolAccount = "IIS AppPool\$AppPoolName" }
$allHosts = @($HostName) + @($AdditionalHostNames | Where-Object { $_ -and $_ -ne $HostName })
$dbPath = Join-Path $DataDir $DatabaseFileName
$current = Join-Path $AppRoot 'current'
$whatIf = [bool]$WhatIfPreference
Write-MsaLog -Level STEP -Message ("Install-MsaIisServer: site '{0}', App Pool '{1}', tên {2}, https {3}, http chuyển hướng {4}, CheckOnly={5}, WhatIf={6}" -f $SiteName, $AppPoolName, ($allHosts -join ';'), $HttpsPort, $HttpRedirectPort, [bool]$CheckOnly, $whatIf)

# ---------------------------------------------------------------- biến môi trường mong muốn (deployment.md §6, §6.5.3)
$httpsPortValue = [string]$HttpsPort
$desiredEnv = [ordered]@{
    'ASPNETCORE_ENVIRONMENT'               = 'Production'
    'AllowedHosts'                         = ($allHosts -join ';')
    'ConnectionStrings__AnalyzerDatabase'  = "Data Source=$dbPath;Default Timeout=30"
    'DataProtection__KeysPath'             = $KeysDir
    'Logging__File__Path'                  = (Join-Path $LogDir 'msa-.log')
    'Reports__FontPath'                    = $FontPath
    'ASPNETCORE_HTTPS_PORT'                = $httpsPortValue
    'Hsts__MaxAgeDays'                     = [string]$HstsMaxAgeDays
    'Cookies__SecurePolicy'                = $CookieSecurePolicy
    'Authentication__IdleTimeoutMinutes'   = [string]$IdleTimeoutMinutes
    'Authentication__AbsoluteTimeoutHours' = [string]$AbsoluteTimeoutHours
    # ADR-007 §20: go-live không bật in QR. Ghi tường minh để biên bản cấu hình thấy rõ; bản chưa có QR bỏ qua khóa này.
    'Qr__Enabled'                          = 'false'
}
if ($IdleTimeoutMinutes -gt $AbsoluteTimeoutHours * 60) { throw 'IdleTimeoutMinutes không được lớn hơn AbsoluteTimeoutHours (deployment.md §6.5.3).' }
foreach ($k in $ExtraEnvironment.Keys) {
    if ($k -match '(?i)password|secret|pwd' -or $k -eq 'MSA_ADMIN_PASSWORD') { throw "Không đặt bí mật '$k' ở cấp App Pool (deployment.md §6.5.2)." }
    if ($k -eq 'Database__WriteGate__Guard') { throw 'Không đặt Database__WriteGate__Guard ở Production (deployment.md §6.1).' }
    $desiredEnv[$k] = [string]$ExtraEnvironment[$k]
}
foreach ($k in @($desiredEnv.Keys)) {
    if ($desiredEnv[$k] -match "'") { throw "Giá trị của $k chứa dấu nháy đơn; appcmd không nhận. Đổi đường dẫn/giá trị." }
    if (-not $desiredEnv[$k]) { throw "Giá trị của $k rỗng." }
}

# ---------------------------------------------------------------- ACL mong muốn (ADR-004 §4.1, deployment.md §7.3; DEV-FIX-069 BUG-070)
# Mọi thư mục đều bỏ kế thừa và chỉ có các ACE dưới đây. <AppRoot> đặt trước để thư mục con (releases, tools, ops, deploy-logs) kế thừa
# đúng ACL chỉ đọc; thư mục dữ liệu/khóa/log/sao lưu đặt sau với ACL riêng (không kế thừa).
$aclPlan = @(
    @{ Path = $AppRoot; Note = 'gói ứng dụng, công cụ sao lưu, script: App Pool và tài khoản sao lưu chỉ Read & Execute'
       Grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "${AppPoolAccount}:(OI)(CI)RX", "${BackupAccount}:(OI)(CI)RX") },
    @{ Path = $DataDir; Note = 'CSDL: App Pool và tài khoản sao lưu Modify'
       Grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "${AppPoolAccount}:(OI)(CI)M", "${BackupAccount}:(OI)(CI)M") },
    @{ Path = $KeysDir; Note = 'khóa Data Protection: chỉ App Pool Modify'
       Grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "${AppPoolAccount}:(OI)(CI)M") },
    @{ Path = $LogDir; Note = 'log: chỉ App Pool Modify'
       Grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "${AppPoolAccount}:(OI)(CI)M") },
    @{ Path = $BackupDir; Note = 'sao lưu: chỉ tài khoản sao lưu Modify, App Pool không có quyền'
       Grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "${BackupAccount}:(OI)(CI)M") }
)
foreach ($a in $aclPlan) {
    foreach ($b in $aclPlan) {
        if ($a.Path -ne $b.Path -and $b.Path.StartsWith($a.Path + '\', [StringComparison]::OrdinalIgnoreCase) -and $a.Path -eq $AppRoot) {
            throw "Thư mục $($b.Path) nằm trong <AppRoot> ${AppRoot}: đặt CSDL, khóa, log, sao lưu ngoài thư mục ứng dụng (ADR-004 §4.1, deployment.md §4)."
        }
    }
}

# ---------------------------------------------------------------- kiểm tra trước
$pre = New-Object System.Collections.Generic.List[object]
function Pre([string]$Id, [string]$Level, [string]$Detail) {
    $pre.Add([pscustomobject]@{ Id = $Id; Level = $Level; Detail = $Detail })
    Write-MsaLog -Level $Level -Message "$Id $Detail"
}
function Get-VolumeRoot([string]$p) { try { [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($p)).ToUpperInvariant() } catch { '' } }

if (-not $SkipPrecheck) {
    Write-MsaLog -Level STEP -Message 'Kiểm tra trước'
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    Pre 'P-00' 'INFO' ("Hệ điều hành: {0} {1} (ProductType {2}: 1 = máy trạm, 3 = máy chủ)" -f $os.Caption, $os.Version, $os.ProductType)
    if (Test-MsaAdministrator) { Pre 'P-01' 'PASS' 'Đang chạy với quyền Administrator' } else { Pre 'P-01' $(if ($CheckOnly) { 'WARN' } else { 'FAIL' }) 'Không có quyền Administrator (cần cho appcmd, icacls, netsh)' }
    $w3 = Get-Service -Name W3SVC -ErrorAction SilentlyContinue
    if ($w3) { Pre 'P-02' 'PASS' "Dịch vụ W3SVC có, trạng thái $($w3.Status)" } else { Pre 'P-02' 'FAIL' 'Chưa cài IIS (không có dịch vụ W3SVC). Cài tính năng Web-Server cần IT/Project Owner đồng ý.' }
    $inet = Join-Path $env:windir 'System32\inetsrv'
    if (Test-Path -LiteralPath (Join-Path $inet 'warmup.dll')) { Pre 'P-03' 'PASS' 'Có module Application Initialization (warmup.dll, tính năng Web-AppInit / IIS-ApplicationInit)' }
    else { Pre 'P-03' 'FAIL' 'Thiếu IIS Application Initialization. Máy chủ: Install-WindowsFeature Web-AppInit; Windows 10/11: Enable-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit (cần đồng ý của IT)' }
    if (Test-Path -LiteralPath (Join-Path $inet 'modrqflt.dll')) { Pre 'P-04' 'PASS' 'Có Request Filtering (modrqflt.dll)' } else { Pre 'P-04' 'FAIL' 'Thiếu Request Filtering (Web-Filtering)' }
    $ancm = Join-Path $env:ProgramFiles 'IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'
    if (Test-Path -LiteralPath $ancm) { Pre 'P-05' 'PASS' ("ASP.NET Core Module V2 {0}" -f (Get-Item -LiteralPath $ancm).VersionInfo.FileVersion) }
    else { Pre 'P-05' 'FAIL' 'Thiếu ASP.NET Core Module V2: cài ASP.NET Core 10 Hosting Bundle bản mới nhất (deployment.md §2).' }
    $rt = ''
    try { $rt = (& dotnet --list-runtimes 2>$null) -join "`n" } catch { }
    $aspnet = @([regex]::Matches($rt, 'Microsoft\.AspNetCore\.App (10\.0\.\d+)') | ForEach-Object { $_.Groups[1].Value })
    if ($aspnet.Count) { Pre 'P-06' 'PASS' ("Runtime ASP.NET Core 10: {0}" -f ($aspnet -join ', ')) } else { Pre 'P-06' 'FAIL' 'Không thấy Microsoft.AspNetCore.App 10.0.x (dotnet --list-runtimes)' }
    $inprocOk = @($aspnet | Where-Object { Test-Path -LiteralPath (Join-Path $env:ProgramFiles "dotnet\shared\Microsoft.AspNetCore.App\$_\aspnetcorev2_inprocess.dll") }).Count -gt 0
    if ($inprocOk) { Pre "P-06b" "PASS" "Có bộ xử lý in-process aspnetcorev2_inprocess.dll trong shared framework" } else { Pre "P-06b" "FAIL" "Không thấy aspnetcorev2_inprocess.dll trong %ProgramFiles%\dotnet\shared\Microsoft.AspNetCore.App\10.0.x (cài Hosting Bundle)" }
    if ($CertificateThumbprint) {
        $cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$CertificateThumbprint" -ErrorAction SilentlyContinue
        if (-not $cert) { Pre 'P-07' 'FAIL' "Không thấy chứng chỉ $CertificateThumbprint trong LocalMachine\My" }
        else {
            $days = [int]($cert.NotAfter - (Get-Date)).TotalDays
            Pre 'P-07' $(if ($cert.HasPrivateKey) { 'PASS' } else { 'FAIL' }) ("Chứng chỉ {0}, khóa riêng: {1}" -f $cert.Subject, $cert.HasPrivateKey)
            Pre 'P-08' $(if ($days -lt 0) { 'FAIL' } elseif ($days -lt 30) { 'WARN' } else { 'PASS' }) ("Hết hạn {0:yyyy-MM-dd} (còn {1} ngày; ADR-004 §4.3 nhắc trước 30 ngày)" -f $cert.NotAfter, $days)
            $san = @($cert.DnsNameList | ForEach-Object { $_.Unicode })
            foreach ($h in $allHosts) { Pre 'P-09' $(if ($san -contains $h) { 'PASS' } else { 'FAIL' }) ("SAN chứa '{0}' (SAN: {1})" -f $h, ($san -join ', ')) }
            $eku = @($cert.EnhancedKeyUsageList | ForEach-Object { $_.ObjectId })
            Pre 'P-10' $(if ($eku.Count -eq 0 -or $eku -contains '1.3.6.1.5.5.7.3.1') { 'PASS' } else { 'FAIL' }) ("EKU Server Authentication (EKU: {0})" -f ($eku -join ', '))
            $selfSigned = $cert.Issuer -eq $cert.Subject
            Pre 'P-11' $(if (-not $selfSigned) { 'PASS' } elseif ($AllowSelfSignedCertificate) { 'WARN' } else { 'FAIL' }) ("Bên cấp: {0} (ADR-004 §4.3: dùng CA nội bộ, không tự ký)" -f $cert.Issuer)
        }
    } else { Pre 'P-07' 'FAIL' 'Thiếu -CertificateThumbprint (chứng chỉ CA nội bộ, PO-T2)' }
    try { [void](New-Object Security.Principal.NTAccount($BackupAccount)).Translate([Security.Principal.SecurityIdentifier]); Pre 'P-12' 'PASS' "Tài khoản sao lưu '$BackupAccount' tồn tại" }
    catch { Pre 'P-12' 'FAIL' "Không tìm thấy tài khoản sao lưu '$BackupAccount'" }
    if ($DataDir -match '^\\\\') { Pre 'P-13' 'FAIL' "CSDL không được nằm trên ổ mạng/UNC ($DataDir; ADR-003, deployment.md §7)" } else { Pre 'P-13' 'PASS' "Thư mục CSDL cục bộ: $DataDir" }
    if ((Get-VolumeRoot $DataDir) -eq (Get-VolumeRoot $BackupDir)) { Pre 'P-14' 'WARN' "Thư mục sao lưu $BackupDir cùng ổ với CSDL $DataDir (ADR-004 §4.7: ổ vật lý khác)" } else { Pre 'P-14' 'PASS' 'Sao lưu khác ổ với CSDL' }
    if (Test-Path -LiteralPath $FontPath) { Pre 'P-15' 'PASS' "Phông PDF: $FontPath" } else { Pre 'P-15' 'FAIL' "Không thấy phông PDF $FontPath (deployment.md §5, ADR-004 §4.9)" }
    $pwScopes = @('Machine', 'User' | Where-Object { [Environment]::GetEnvironmentVariable('MSA_ADMIN_PASSWORD', $_) })
    if ($pwScopes.Count) { Pre 'P-16' 'FAIL' ("MSA_ADMIN_PASSWORD còn ở cấp {0}; xóa đi (deployment.md §6.5.2)" -f ($pwScopes -join ', ')) }
    else { Pre 'P-16' 'PASS' 'Không có MSA_ADMIN_PASSWORD cố định ở cấp máy/người dùng' }
    if ($HttpRedirectPort -eq 0 -and $CookieSecurePolicy -ne 'Always') { Pre 'P-17' 'WARN' 'Không có binding http nhưng Cookies__SecurePolicy chưa là Always (deployment.md §6)' }
    if ($HttpRedirectPort -ne 0) { Pre 'P-17' 'INFO' "Binding http :$HttpRedirectPort chỉ để chuyển hướng; sau khi kiểm 307 sang https, chạy lại với -CookieSecurePolicy Always" }
    # P-18 (DEV-FIX-069, BUG-070): ACL hiện có của thư mục đã tồn tại. Chỉ đọc; bước 4 sẽ sửa, nên là WARN, trừ -SkipAcl (không ai sửa) là FAIL.
    if (-not $SkipAcl) {
        foreach ($a in $aclPlan) {
            if (-not (Test-Path -LiteralPath $a.Path)) { Pre 'P-18' 'INFO' "$($a.Path) chưa có; bước 1 tạo, bước 4 đặt ACL tường minh"; continue }
            $probs = @(Get-MsaAclProblem -Path $a.Path -Grants $a.Grants)
            if (-not $probs.Count) { Pre 'P-18' 'PASS' "ACL $($a.Path) đúng ADR-004 §4.1 (không kế thừa)" }
            foreach ($p in $probs) { Pre 'P-18' 'WARN' ("ACL {0}: {1}{2}" -f $a.Path, $p.Detail, $(if ($p.Level -eq 'FAIL') { ' — bước 4 sẽ sửa' } else { '' })) }
        }
    } else { Pre 'P-18' 'WARN' '-SkipAcl: không kiểm, không đặt ACL (chỉ dùng khi diễn tập)' }
}
$fails = @($pre | Where-Object { $_.Level -eq 'FAIL' })
if ($CheckOnly) {
    Write-MsaLog -Level STEP -Message ("CheckOnly: {0} FAIL, {1} WARN. Không đổi gì." -f $fails.Count, @($pre | Where-Object { $_.Level -eq 'WARN' }).Count)
    if ($fails.Count) { exit 1 } else { exit 0 }
}
if ($fails.Count -and -not $whatIf) { Write-MsaLog -Level FAIL -Message "Dừng: $($fails.Count) mục kiểm tra trước không đạt (xem P-xx ở trên). Không đổi gì."; exit 1 }
if ($fails.Count -and $whatIf) { Write-MsaLog -Level WARN -Message "$($fails.Count) mục kiểm tra trước không đạt; -WhatIf vẫn in việc sẽ làm." }

# ---------------------------------------------------------------- appcmd
$haveAppcmd = Test-Path -LiteralPath $AppcmdPath
function Appcmd([string[]]$a, [switch]$Read, [switch]$AllowFail) {
    if (-not $haveAppcmd) { if ($Read) { return [pscustomobject]@{ ExitCode = 1; StdOut = ''; StdErr = 'appcmd không có' } } else { throw "Không thấy $AppcmdPath" } }
    $all = @($a)
    if ($ApplicationHostConfigPath) { $all += "/apphostconfig:$ApplicationHostConfigPath" }
    $r = Invoke-MsaProcess -FilePath $AppcmdPath -ArgumentList $all -Quiet:$Read
    if ($r.ExitCode -ne 0 -and -not $AllowFail -and -not $Read) { throw ("appcmd thất bại (mã {0}): {1} {2}" -f $r.ExitCode, $r.StdOut.Trim(), $r.StdErr.Trim()) }
    $r
}
function Invoke-Step([string]$Target, [string]$Action, [scriptblock]$Body) {
    if ($PSCmdlet.ShouldProcess($Target, $Action)) { & $Body } else { Write-MsaLog -Level WHATIF -Message "$Action -> $Target" }
}

# ---------------------------------------------------------------- 1. thư mục
Write-MsaLog -Level STEP -Message '1. Thư mục'
foreach ($d in @($AppRoot, (Join-Path $AppRoot 'releases'), (Join-Path $AppRoot 'tools'), $DataDir, $KeysDir, $LogDir, $BackupDir)) {
    if (Test-Path -LiteralPath $d -PathType Container) { Write-MsaLog -Level PASS -Message "Đã có $d" }
    else { Invoke-Step $d 'Tạo thư mục' { New-Item -ItemType Directory -Force -Path $d | Out-Null; Write-MsaLog -Level INFO -Message "Đã tạo $d" } }
}
if (Get-MsaJunctionTarget $current) { Write-MsaLog -Level PASS -Message ("{0} là junction tới {1}" -f $current, (Get-MsaJunctionTarget $current)) }
elseif (Test-Path -LiteralPath $current) { throw "$current tồn tại nhưng không phải junction (ADR-004 §4.8). Kiểm tra tay." }
else {
    Invoke-Step $current 'Tạo bản giữ chỗ releases\_placeholder (app_offline.htm) và junction current' {
        $ph = Join-Path $AppRoot 'releases\_placeholder'
        New-Item -ItemType Directory -Force -Path $ph | Out-Null
        [IO.File]::WriteAllText((Join-Path $ph 'app_offline.htm'), '<!doctype html><html lang="vi"><meta charset="utf-8"><title>Đang cài đặt</title><h1>Ứng dụng đang được cài đặt.</h1><p>Vui lòng quay lại sau.</p></html>', (New-Object Text.UTF8Encoding($false)))
        Set-MsaJunction -Path $current -Target $ph
        Write-MsaLog -Level INFO -Message "Đã tạo junction $current -> $ph"
    }
}

# ---------------------------------------------------------------- 2. App Pool
Write-MsaLog -Level STEP -Message "2. App Pool '$AppPoolName'"
$exists = (Appcmd @('list', 'apppool', "/name:$AppPoolName") -Read).ExitCode -eq 0
if (-not $exists) { Invoke-Step $AppPoolName 'Tạo App Pool' { Appcmd @('add', 'apppool', "/name:$AppPoolName") | Out-Null } }
Invoke-Step $AppPoolName 'Đặt thiết lập App Pool theo ADR-004 §4.1' {
    Appcmd @('set', 'apppool', "/apppool.name:$AppPoolName", '/managedRuntimeVersion:', '/managedPipelineMode:Integrated',
        '/processModel.maxProcesses:1', '/recycling.disallowOverlappingRotation:true', '/recycling.periodicRestart.time:00:00:00',
        '/processModel.idleTimeout:00:00:00', '/processModel.loadUserProfile:true', '/processModel.identityType:ApplicationPoolIdentity',
        '/startMode:AlwaysRunning', '/autoStart:true') | Out-Null
}

# ---------------------------------------------------------------- 3. biến môi trường App Pool
Write-MsaLog -Level STEP -Message '3. Biến môi trường App Pool'
$curEnv = @{}
$r = Appcmd @('list', 'config', '-section:system.applicationHost/applicationPools', '/xml', '/config:*') -Read
if ($r.ExitCode -eq 0 -and $r.StdOut) {
    try {
        [xml]$x = $r.StdOut
        foreach ($e in @($x.SelectNodes("//*[local-name()='system.applicationHost-applicationPools' or local-name()='applicationPools']/add[@name='$AppPoolName']/environmentVariables/add"))) { $curEnv[$e.name] = $e.value }
    } catch { Write-MsaLog -Level WARN -Message "Không đọc được biến môi trường hiện có: $($_.Exception.Message)" }
}
foreach ($k in $desiredEnv.Keys) {
    $v = $desiredEnv[$k]
    if ($curEnv.ContainsKey($k) -and $curEnv[$k] -ceq $v) { Write-MsaLog -Level PASS -Message "$k đã đúng"; continue }
    $shown = $v   # không có bí mật trong cấu hình App Pool (đã chặn ở trên)
    Invoke-Step "$AppPoolName/$k" ("Đặt biến môi trường = '{0}'" -f $shown) {
        if ($curEnv.ContainsKey($k)) {
            Appcmd @('set', 'config', '-section:system.applicationHost/applicationPools', "/-[name='$AppPoolName'].environmentVariables.[name='$k']", '/commit:apphost') | Out-Null
        }
        Appcmd @('set', 'config', '-section:system.applicationHost/applicationPools', "/+[name='$AppPoolName'].environmentVariables.[name='$k',value='$v']", '/commit:apphost') | Out-Null
    }
}
foreach ($k in @($curEnv.Keys | Where-Object { -not $desiredEnv.Contains($_) })) {
    if ($PruneEnvironment) {
        Invoke-Step "$AppPoolName/$k" 'Xóa biến môi trường không còn dùng (-PruneEnvironment)' {
            Appcmd @('set', 'config', '-section:system.applicationHost/applicationPools', "/-[name='$AppPoolName'].environmentVariables.[name='$k']", '/commit:apphost') | Out-Null
        }
    } else { Write-MsaLog -Level WARN -Message "Biến môi trường '$k' có ở App Pool nhưng không trong cấu hình mong muốn (giữ nguyên; dùng -PruneEnvironment để xóa)" }
}

# ---------------------------------------------------------------- 4. NTFS
Write-MsaLog -Level STEP -Message '4. Quyền NTFS (ADR-004 §4.1, deployment.md §7.3)'
if ($SkipAcl) { Write-MsaLog -Level WARN -Message 'Bỏ qua bước ACL (-SkipAcl)' }
else {
    $broadArgs = @(Get-MsaBroadSid | ForEach-Object { "*$_" })
    foreach ($a in $aclPlan) {
        $probs = @(Get-MsaAclProblem -Path $a.Path -Grants $a.Grants)
        $hard = @($probs | Where-Object { $_.Level -eq 'FAIL' })
        foreach ($p in @($probs | Where-Object { $_.Level -eq 'WARN' })) { Write-MsaLog -Level WARN -Message "$($a.Path): $($p.Detail)" }
        if (-not $hard.Count) { Write-MsaLog -Level PASS -Message ("ACL {0} đã đúng ({1})" -f $a.Path, $a.Note); continue }
        foreach ($p in $hard) { Write-MsaLog -Level INFO -Message "$($a.Path) cần sửa: $($p.Detail)" }
        Invoke-Step $a.Path ('icacls /inheritance:r /grant:r ' + ($a.Grants -join ' ') + ' ; /remove:g nhóm rộng') {
            # BUG-070: bỏ kế thừa ở MỌI thư mục, kể cả <AppRoot> (trước DEV-FIX-069 <AppRoot> chỉ được /grant thêm RX nên vẫn kế thừa,
            # ví dụ "Authenticated Users: Modify" của gốc ổ dữ liệu → App Pool ghi được gói phát hành và web.config).
            $r = Invoke-MsaProcess -FilePath icacls.exe -ArgumentList (@($a.Path, '/inheritance:r', '/grant:r') + $a.Grants)
            if ($r.ExitCode -ne 0) { throw "icacls thất bại cho $($a.Path)" }
            # Gỡ ACE tường minh của nhóm rộng nếu có (ACE kế thừa đã bỏ ở lệnh trên).
            foreach ($broad in $broadArgs) { [void](Invoke-MsaProcess -FilePath icacls.exe -ArgumentList @($a.Path, '/remove:g', $broad) -Quiet) }
            $after = @(Get-MsaAclProblem -Path $a.Path -Grants $a.Grants | Where-Object { $_.Level -eq 'FAIL' })
            if ($after.Count) { throw ("ACL {0} vẫn sai sau icacls: {1}" -f $a.Path, (($after | ForEach-Object { $_.Detail }) -join ' | ')) }
            Write-MsaLog -Level PASS -Message ("ACL {0} đã đặt ({1})" -f $a.Path, $a.Note)
        }
    }
    if (-not $whatIf) {
        # Thư mục con đã có (releases\<phiên bản>, tools\MSA.Backup-<phiên bản>) nhận lại ACE kế thừa từ <AppRoot> khi đặt ACL ở trên. Kiểm lại
        # để chắc không thư mục con nào còn ACL tường minh cho phép App Pool hoặc nhóm rộng ghi (ví dụ chép tay có giữ ACL cũ).
        $poolSid = (ConvertFrom-MsaIcaclsGrant "${AppPoolAccount}:(OI)(CI)RX").Sid
        $sids = @(Get-MsaBroadSid) + @($poolSid | Where-Object { $_ })
        foreach ($sub in @((Join-Path $AppRoot 'releases'), (Join-Path $AppRoot 'tools'))) {
            if (-not (Test-Path -LiteralPath $sub)) { continue }
            $dirs = @(Get-Item -LiteralPath $sub) + @(Get-ChildItem -LiteralPath $sub -Directory -Force | Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })
            foreach ($d in $dirs) {
                $w = @(Get-MsaWriteAce -Path $d.FullName -Sid $sids)
                if ($w.Count) { Write-MsaLog -Level FAIL -Message ("{0}: App Pool/nhóm rộng ghi được: {1}" -f $d.FullName, ($w -join '; ')); throw "Gói ứng dụng ghi được bởi App Pool hoặc nhóm rộng ($($d.FullName)); đặt lại ACL tay (deployment.md §7.3)." }
            }
        }
        foreach ($p in @($AppRoot, $DataDir, $KeysDir, $LogDir, $BackupDir)) {
            if (Test-Path -LiteralPath $p) { [void](Invoke-MsaProcess -FilePath icacls.exe -ArgumentList @($p)) }
        }
    }
}

# ---------------------------------------------------------------- 5. Site
Write-MsaLog -Level STEP -Message "5. Site '$SiteName'"
$siteXml = $null
$r = Appcmd @('list', 'site', "/name:$SiteName", '/config:*', '/xml') -Read
if ($r.ExitCode -eq 0 -and $r.StdOut -match '<SITE') { [xml]$siteXml = $r.StdOut }
$wantBindings = @()
foreach ($h in $allHosts) { $wantBindings += [pscustomobject]@{ Protocol = 'https'; Info = "*:${HttpsPort}:$h"; Ssl = $HttpsSslFlags } }
if ($HttpRedirectPort -ne 0) { foreach ($h in $allHosts) { $wantBindings += [pscustomobject]@{ Protocol = 'http'; Info = "*:${HttpRedirectPort}:$h"; Ssl = 0 } } }
if (-not $siteXml) {
    $first = $wantBindings[0]
    Invoke-Step $SiteName "Tạo site, physicalPath $current, binding $($first.Protocol)/$($first.Info)" {
        Appcmd @('add', 'site', "/name:$SiteName", "/physicalPath:$current", "/bindings:$($first.Protocol)/$($first.Info)") | Out-Null
        Appcmd @('set', 'site', "/site.name:$SiteName", "/bindings.[protocol='$($first.Protocol)',bindingInformation='$($first.Info)'].sslFlags:$($first.Ssl)") | Out-Null
    }
    # QS-33-2: dưới -WhatIf site chưa được tạo; không coi binding đầu là "đã có" để kế hoạch in đúng.
    $have = if ($whatIf) { @() } else { @($first) }
} else {
    $have = @($siteXml.SelectNodes('//binding') | ForEach-Object { [pscustomobject]@{ Protocol = $_.protocol; Info = $_.bindingInformation; Ssl = $(if ($_.HasAttribute('sslFlags')) { [int]$_.sslFlags } else { 0 }) } })
}
Invoke-Step $SiteName 'Đặt App Pool, preloadEnabled=true, maxConnections, serverAutoStart' {
    Appcmd @('set', 'app', "$SiteName/", "/applicationPool:$AppPoolName", '/preloadEnabled:true') | Out-Null
    Appcmd @('set', 'site', "/site.name:$SiteName", "/applicationDefaults.applicationPool:$AppPoolName", '/applicationDefaults.preloadEnabled:true',
        "/limits.maxConnections:$MaxConnections", '/serverAutoStart:true') | Out-Null
    Appcmd @('set', 'vdir', "$SiteName/", "/physicalPath:$current") | Out-Null
}
foreach ($b in $wantBindings) {
    $match = @($have | Where-Object { $_.Protocol -eq $b.Protocol -and $_.Info -eq $b.Info })
    if ($match.Count -and ($match[0].Ssl -eq $b.Ssl)) { Write-MsaLog -Level PASS -Message "Binding $($b.Protocol)/$($b.Info) đã có"; continue }
    Invoke-Step $SiteName "Thêm/sửa binding $($b.Protocol)/$($b.Info) sslFlags=$($b.Ssl)" {
        if ($match.Count) { Appcmd @('set', 'site', "/site.name:$SiteName", "/bindings.[protocol='$($b.Protocol)',bindingInformation='$($b.Info)'].sslFlags:$($b.Ssl)") | Out-Null }
        else { Appcmd @('set', 'site', "/site.name:$SiteName", "/+bindings.[protocol='$($b.Protocol)',bindingInformation='$($b.Info)',sslFlags='$($b.Ssl)']") | Out-Null }
    }
}
foreach ($b in $have) {
    if (-not @($wantBindings | Where-Object { $_.Protocol -eq $b.Protocol -and $_.Info -eq $b.Info }).Count) {
        Invoke-Step $SiteName "Gỡ binding không mong muốn $($b.Protocol)/$($b.Info)" {
            Appcmd @('set', 'site', "/site.name:$SiteName", "/-bindings.[protocol='$($b.Protocol)',bindingInformation='$($b.Info)']") | Out-Null
        }
    }
}

# ---------------------------------------------------------------- 6. chứng chỉ SNI
Write-MsaLog -Level STEP -Message '6. Gắn chứng chỉ (netsh http, SNI)'
if ($SkipSslBinding) { Write-MsaLog -Level WARN -Message 'Bỏ qua gắn chứng chỉ (-SkipSslBinding)' }
elseif (-not $CertificateThumbprint) { Write-MsaLog -Level WARN -Message 'Không có -CertificateThumbprint: bỏ qua gắn chứng chỉ' }
else {
    $iisAppId = '{4dc3e181-e14b-4a21-b022-59fc669b0914}'
    foreach ($h in $allHosts) {
        $hp = "${h}:$HttpsPort"
        $show = Invoke-MsaProcess -FilePath netsh.exe -ArgumentList @('http', 'show', 'sslcert', "hostnameport=$hp") -Quiet
        $curHash = ([regex]::Match($show.StdOut, '(?im)Certificate Hash\s*:\s*([0-9a-f]{40})')).Groups[1].Value
        if ($curHash -and $curHash -ieq $CertificateThumbprint) { Write-MsaLog -Level PASS -Message "$hp đã gắn $CertificateThumbprint"; continue }
        Invoke-Step $hp "Gắn chứng chỉ $CertificateThumbprint (thay '$curHash')" {
            if ($curHash) { [void](Invoke-MsaProcess -FilePath netsh.exe -ArgumentList @('http', 'delete', 'sslcert', "hostnameport=$hp")) }
            $r = Invoke-MsaProcess -FilePath netsh.exe -ArgumentList @('http', 'add', 'sslcert', "hostnameport=$hp", "certhash=$CertificateThumbprint", "appid=$iisAppId", 'certstorename=MY')
            if ($r.ExitCode -ne 0) { throw "netsh http add sslcert thất bại cho $hp" }
        }
    }
}

# ---------------------------------------------------------------- 7. Event Log
if (-not $SkipEventLog) {
    Write-MsaLog -Level STEP -Message "7. Nguồn Event Log 'MSA.Monitor'"
    $srcOk = $false
    try { $srcOk = [Diagnostics.EventLog]::SourceExists('MSA.Monitor') } catch { }
    if ($srcOk) { Write-MsaLog -Level PASS -Message 'Đã có nguồn MSA.Monitor' }
    else { Invoke-Step 'Application/MSA.Monitor' 'Đăng ký nguồn Event Log' { New-EventLog -LogName Application -Source 'MSA.Monitor' } }
}

# ---------------------------------------------------------------- 8. khởi động và kiểm tĩnh
if ($SkipServiceControl) { Write-MsaLog -Level WARN -Message 'Bỏ qua khởi động App Pool/site (-SkipServiceControl)' }
else {
    Write-MsaLog -Level STEP -Message '8. Khởi động App Pool và site'
    Invoke-Step $AppPoolName 'Khởi động App Pool' { [void](Appcmd @('start', 'apppool', "/apppool.name:$AppPoolName") -AllowFail) }
    Invoke-Step $SiteName 'Khởi động site' { [void](Appcmd @('start', 'site', "/site.name:$SiteName") -AllowFail) }
}
if (-not $whatIf) {
    $ahc = if ($ApplicationHostConfigPath) { $ApplicationHostConfigPath } else { Join-Path $env:windir 'System32\inetsrv\config\applicationHost.config' }
    $pkgPath = Get-MsaJunctionTarget $current
    if ($pkgPath -and (Test-Path -LiteralPath (Join-Path $pkgPath 'web.config')) -and (Test-Path -LiteralPath $ahc)) {
        Write-MsaLog -Level STEP -Message 'Kiểm tĩnh cấu hình sau khi cài'
        $tpArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Test-MsaPublishPackage.ps1'),
            '-PackagePath', $pkgPath, '-ApplicationHostConfig', $ahc, '-SiteName', $SiteName, '-AppPoolName', $AppPoolName, '-HostName', $HostName, '-HttpsPort', $HttpsPort, '-MaxConnections', $MaxConnections)
        # H-35..H-37 (BUG-070): kiểm ACL gói chỉ đọc; bỏ qua khi -SkipAcl (diễn tập không đặt ACL).
        if (-not $SkipAcl) { $tpArgs += @('-AppRoot', $AppRoot, '-AppPoolAccount', $AppPoolAccount) }
        $r = Invoke-MsaProcess -FilePath powershell.exe -ArgumentList $tpArgs
        if ($r.ExitCode -ne 0) { Write-MsaLog -Level FAIL -Message 'Kiểm tĩnh sau khi cài có FAIL'; exit 1 }
    } else { Write-MsaLog -Level INFO -Message "Chưa có gói ứng dụng trong $current (bản giữ chỗ): kiểm tĩnh đầy đủ sau Deploy-MsaRelease.ps1." }
}
Write-MsaLog -Level STEP -Message "Xong. Nhật ký: $LogFile"
