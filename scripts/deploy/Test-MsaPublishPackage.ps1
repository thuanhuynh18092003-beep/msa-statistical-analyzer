<#
.SYNOPSIS
  TASK-033: kiểm tĩnh gói publish MSA.Analyzer.Web và (tùy chọn) applicationHost.config của IIS theo ADR-004 §4.1–4.3.

.DESCRIPTION
  Không sửa gì. In từng mục PASS/FAIL/WARN, mã thoát 0 khi không có FAIL, 1 khi có FAIL, 2 khi sai tham số.

  Gói publish (-PackagePath):
    - web.config: ANCM V2 in-process, stdoutLogEnabled=false, requestLimits maxAllowedContentLength=30000000 (ADR-004 §4.2),
      removeServerHeader=true, customHeaders chỉ có <remove name="X-Powered-By" />, không có environmentVariables (SR-032-06),
      không có header bảo mật ở IIS (deployment.md §8.2).
    - không có *.pdb ở gói web VÀ gói công cụ MSA.Backup đi kèm (P-20, DEV-FIX-069 BUG-072): -BackupPackagePath, hoặc tự tìm
      <thư mục cha>\MSA.Backup (bố cục gói build/.incoming) và <AppRoot>\tools\MSA.Backup-<phiên bản> (bố cục releases\<phiên bản>);
    - không có appsettings.Development.json; có bản nén .gz/.br của site.css/site.js (deployment.md §2–3);
    - appsettings.Production.json không đặt AllowedHosts = "*".

  applicationHost.config (-ApplicationHostConfig, tùy chọn; trên máy chủ: %windir%\System32\inetsrv\config\applicationHost.config):
    - App Pool (ADR-004 §4.1, deployment.md §7.2): No Managed Code, Integrated, maxProcesses=1, disallowOverlappingRotation=true,
      periodicRestart time=00:00:00, idleTimeout=00:00:00, loadUserProfile=true, startMode=AlwaysRunning, identity ApplicationPoolIdentity;
    - Site: preloadEnabled=true (applicationDefaults hoặc ứng dụng gốc), dùng đúng App Pool; binding https có SNI (sslFlags 1) cho
      -HostName; giới hạn maxConnections;
    - biến môi trường bắt buộc ở cấp App Pool (-RequiredEnvironment), không có MSA_ADMIN_PASSWORD;
    - cấp máy chủ: không có customHeaders trùng header của ứng dụng; requestLimits không thấp hơn 30000000 nếu bị khóa;
    - module ApplicationInitializationModule có mặt trong globalModules (tính năng Web-AppInit).

  Quyền NTFS (-AppRoot, tùy chọn; DEV-FIX-069 BUG-070, ADR-004 §4.1):
    - H-35 <AppRoot> đã bỏ kế thừa ACL; H-36 nhóm rộng (Users, Authenticated Users, Everyone, IIS_IUSRS…) không có ACE ghi trên
      <AppRoot>, thư mục gói web và gói MSA.Backup; H-37 App Pool (-AppPoolAccount, mặc định IIS AppPool\<AppPoolName>) không ghi được
      các thư mục đó (gói chỉ Read & Execute).

.EXAMPLE
  .\Test-MsaPublishPackage.ps1 -PackagePath D:\Apps\MSA\releases\2026.12.27-1
.EXAMPLE
  .\Test-MsaPublishPackage.ps1 -PackagePath D:\Apps\MSA\current -ApplicationHostConfig "$env:windir\System32\inetsrv\config\applicationHost.config" -SiteName MSA -AppPoolName MSA -HostName msa.nhamay.local
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [string]$ApplicationHostConfig,
    [string]$SiteName = 'MSA',
    [string]$AppPoolName = 'MSA',
    [string]$HostName,
    [int]$HttpsPort = 443,
    [int]$MaxConnections = 500,
    [string[]]$RequiredEnvironment = @(
        'ASPNETCORE_ENVIRONMENT', 'AllowedHosts', 'ConnectionStrings__AnalyzerDatabase', 'DataProtection__KeysPath',
        'Logging__File__Path', 'Reports__FontPath', 'ASPNETCORE_HTTPS_PORT', 'Cookies__SecurePolicy',
        'Authentication__IdleTimeoutMinutes', 'Authentication__AbsoluteTimeoutHours',
        # QS-33-5: Install đặt hai khóa này; Qr__Enabled=false phải tường minh tới khi có tên DNS (ADR-007 Phần C).
        'Hsts__MaxAgeDays', 'Qr__Enabled'),
    # Gói công cụ sao lưu đi kèm để kiểm P-20 (.pdb). Không truyền: tự tìm theo bố cục (xem .DESCRIPTION).
    [string]$BackupPackagePath,
    # Kiểm ACL H-35..H-37 khi có -AppRoot.
    [string]$AppRoot,
    [string]$AppPoolAccount,
    # Cho phép App Pool chạy bằng danh tính khác ApplicationPoolIdentity (ví dụ diễn tập IIS Express chạy bằng người dùng hiện tại).
    [switch]$AllowNonApplicationPoolIdentity,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force
if ($LogFile) { Start-MsaLog -Path $LogFile }

$script:fail = 0; $script:warn = 0
function Check([string]$Id, [bool]$Ok, [string]$Detail, [switch]$WarnOnly) {
    if ($Ok) { Write-MsaLog -Level PASS -Message "$Id $Detail" }
    elseif ($WarnOnly) { $script:warn++; Write-MsaLog -Level WARN -Message "$Id $Detail" }
    else { $script:fail++; Write-MsaLog -Level FAIL -Message "$Id $Detail" }
}

if (-not (Test-Path -LiteralPath $PackagePath -PathType Container)) { Write-MsaLog -Level FAIL -Message "Không thấy thư mục gói: $PackagePath"; exit 2 }
$pkg = (Resolve-Path -LiteralPath $PackagePath).Path
Write-MsaLog -Level STEP -Message "Kiểm gói publish: $pkg"

# ---------- web.config ----------
$wcPath = Join-Path $pkg 'web.config'
Check 'P-01' (Test-Path -LiteralPath $wcPath) 'web.config có trong gói'
if (Test-Path -LiteralPath $wcPath) {
    [xml]$wc = Get-Content -LiteralPath $wcPath -Raw -Encoding UTF8
    $ws = $wc.SelectSingleNode('/configuration/location/system.webServer')
    if ($null -eq $ws) { $ws = $wc.SelectSingleNode('/configuration/system.webServer') }
    Check 'P-02' ($null -ne $ws) 'web.config có system.webServer'
    if ($ws) {
        $h = $ws.SelectSingleNode("handlers/add[@name='aspNetCore']")
        Check 'P-03' ($h -and $h.modules -eq 'AspNetCoreModuleV2') ("handler aspNetCore dùng AspNetCoreModuleV2 (thấy '{0}')" -f $(if ($h) { $h.modules } else { '-' }))
        $anc = $ws.SelectSingleNode('aspNetCore')
        Check 'P-04' ($anc -and $anc.hostingModel -eq 'inprocess') ("hostingModel=inprocess (thấy '{0}')" -f $(if ($anc) { $anc.hostingModel } else { '-' }))
        Check 'P-05' ($anc -and $anc.stdoutLogEnabled -eq 'false') ("stdoutLogEnabled=false (thấy '{0}')" -f $(if ($anc) { $anc.stdoutLogEnabled } else { '-' }))
        Check 'P-06' ($anc -and $anc.arguments -match 'MSA\.Analyzer\.Web\.dll') ("arguments trỏ MSA.Analyzer.Web.dll (thấy '{0}')" -f $(if ($anc) { $anc.arguments } else { '-' }))
        $envNode = if ($anc) { $anc.SelectSingleNode('environmentVariables') } else { $null }
        Check 'P-07' ($null -eq $envNode -or $envNode.ChildNodes.Count -eq 0) 'web.config không chứa environmentVariables (cấu hình máy chủ đặt ở App Pool, SR-032-06)'
        $rf = $ws.SelectSingleNode('security/requestFiltering')
        Check 'P-08' ($rf -and $rf.removeServerHeader -eq 'true') 'requestFiltering removeServerHeader=true'
        $rl = if ($rf) { $rf.SelectSingleNode('requestLimits') } else { $null }
        $max = if ($rl) { $rl.maxAllowedContentLength } else { $null }
        Check 'P-09' ($max -eq '30000000') ("requestLimits maxAllowedContentLength=30000000 (ADR-004 §4.2; thấy '{0}')" -f $max)
        $ch = $ws.SelectSingleNode('httpProtocol/customHeaders')
        $adds = if ($ch) { @($ch.SelectNodes('add')) } else { @() }
        $removes = if ($ch) { @($ch.SelectNodes('remove') | ForEach-Object { $_.name }) } else { @() }
        Check 'P-10' ($adds.Count -eq 0) ("customHeaders không thêm header nào (deployment.md §8.2; thấy {0})" -f (($adds | ForEach-Object { $_.name }) -join ', '))
        Check 'P-11' ($removes -contains 'X-Powered-By') 'customHeaders có <remove name="X-Powered-By" />'
        Check 'P-12' ($null -eq $ws.SelectSingleNode('applicationInitialization')) 'không có <applicationInitialization> riêng (ADR-004 §4.1: preload ở cấp site là đủ)' -WarnOnly
        Check 'P-13' ($null -eq $ws.SelectSingleNode('rewrite')) 'không có quy tắc URL Rewrite trong gói' -WarnOnly
    }
}

# ---------- nội dung gói ----------
# P-20 (DEV-FIX-069, BUG-072): quét .pdb ở MỌI gói của bản phát hành: gói web và gói MSA.Backup đi kèm.
$pkgReal = $pkg; $jt = Get-MsaJunctionTarget $pkg; if ($jt) { $pkgReal = $jt }
$pdbRoots = @($pkgReal)
if ($BackupPackagePath) {
    if (Test-Path -LiteralPath $BackupPackagePath -PathType Container) { $pdbRoots += (Resolve-Path -LiteralPath $BackupPackagePath).Path; Check 'P-19' $true "gói MSA.Backup: $BackupPackagePath" }
    else { Check 'P-19' $false "không thấy gói MSA.Backup -BackupPackagePath $BackupPackagePath" }
} else {
    $parent = Split-Path -Parent $pkgReal
    $cands = @((Join-Path $parent 'MSA.Backup'))
    if ((Split-Path -Leaf $parent) -eq 'releases') { $cands += (Join-Path (Split-Path -Parent $parent) ('tools\MSA.Backup-' + (Split-Path -Leaf $pkgReal))) }
    $found = @($cands | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'MSA.Backup.dll') })
    $pdbRoots += $found
    Check 'P-19' ($found.Count -gt 0) ("gói MSA.Backup đi kèm để kiểm P-20 (tìm: {0}; thấy: {1})" -f ($cands -join ', '), $(if ($found.Count) { $found -join ', ' } else { 'không' })) -WarnOnly
}
$pdb = @(foreach ($root in $pdbRoots) { Get-ChildItem -LiteralPath $root -Recurse -File -Filter *.pdb -ErrorAction SilentlyContinue })
Check 'P-20' ($pdb.Count -eq 0) ("không có tệp .pdb trong {0} gói (thấy {1}{2})" -f $pdbRoots.Count, $pdb.Count, $(if ($pdb.Count) { ': ' + (($pdb | ForEach-Object { $_.FullName }) -join ', ') } else { '' }))
Check 'P-21' (-not (Test-Path -LiteralPath (Join-Path $pkg 'appsettings.Development.json'))) 'không có appsettings.Development.json'
foreach ($asset in 'css\site.css', 'js\site.js') {
    $base = Join-Path (Join-Path $pkg 'wwwroot') $asset
    $ok = (Test-Path -LiteralPath $base) -and (Test-Path -LiteralPath "$base.gz") -and (Test-Path -LiteralPath "$base.br")
    Check 'P-22' $ok "wwwroot\$asset có bản thường, .gz và .br (MapStaticAssets, deployment.md §3)"
}
$pages = @(Get-ChildItem -LiteralPath (Join-Path $pkg 'wwwroot\js\pages') -Filter *.js -ErrorAction SilentlyContinue)
Check 'P-23' ($pages.Count -gt 0) ("có wwwroot\js\pages\*.js (ADR-005; thấy {0} tệp)" -f $pages.Count)
Check 'P-24' (Test-Path -LiteralPath (Join-Path $pkg 'wwwroot\css\report-preview.css')) 'có wwwroot\css\report-preview.css'
foreach ($f in 'MSA.Analyzer.Web.dll', 'MSA.Analyzer.Web.exe', 'appsettings.json', 'appsettings.Production.json', 'MSA.Analyzer.Web.staticwebassets.endpoints.json') {
    Check 'P-25' (Test-Path -LiteralPath (Join-Path $pkg $f)) "có $f"
}
$rc = Join-Path $pkg "MSA.Analyzer.Web.runtimeconfig.json"
if (Test-Path -LiteralPath $rc) {
    $fw = (Get-Content -LiteralPath $rc -Raw -Encoding UTF8 | ConvertFrom-Json).runtimeOptions.frameworks | Where-Object { $_.name -eq "Microsoft.AspNetCore.App" }
    # Gói framework-dependent: bộ xử lý in-process (aspnetcorev2_inprocess.dll) nằm trong shared framework của máy chủ, không trong gói.
    Check "P-26" ($null -ne $fw -and $fw.version -like "10.*") ("runtimeconfig cần Microsoft.AspNetCore.App 10.x (thấy {0})" -f $(if ($fw) { $fw.version } else { "-" }))
}
$prodPath = Join-Path $pkg 'appsettings.Production.json'
if (Test-Path -LiteralPath $prodPath) {
    $prod = Get-Content -LiteralPath $prodPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $ah = if ($prod.PSObject.Properties['AllowedHosts']) { [string]$prod.AllowedHosts } else { '' }
    Check 'P-27' ($ah -and $ah -ne '*') ("appsettings.Production.json AllowedHosts không phải '*' (thấy '{0}')" -f $ah)
}
$db = @(Get-ChildItem -LiteralPath $pkg -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "\.(db|db-wal|db-shm|instance)$" })
Check 'P-28' ($db.Count -eq 0) ("gói không chứa tệp CSDL (thấy {0})" -f (($db | ForEach-Object { $_.Name }) -join ', '))
$appData = @(Get-ChildItem -LiteralPath (Join-Path $pkg 'App_Data') -Recurse -File -ErrorAction SilentlyContinue)
Check 'P-29' ($appData.Count -eq 0) ("App_Data trong gói không có tệp (thư mục rỗng tạo sẵn được phép, F-033-01; thấy {0} tệp)" -f $appData.Count)

# ---------- applicationHost.config ----------
if ($ApplicationHostConfig) {
    Write-MsaLog -Level STEP -Message "Kiểm applicationHost.config: $ApplicationHostConfig (site '$SiteName', App Pool '$AppPoolName')"
    if (-not (Test-Path -LiteralPath $ApplicationHostConfig)) { Write-MsaLog -Level FAIL -Message 'Không thấy tệp applicationHost.config'; exit 2 }
    [xml]$ah = Get-Content -LiteralPath $ApplicationHostConfig -Raw -Encoding UTF8
    $pool = $ah.SelectSingleNode("/configuration/system.applicationHost/applicationPools/add[@name='$AppPoolName']")
    Check 'H-01' ($null -ne $pool) "App Pool '$AppPoolName' tồn tại"
    if ($pool) {
        $pm = $pool.SelectSingleNode('processModel'); $rc = $pool.SelectSingleNode('recycling'); $pr = $pool.SelectSingleNode('recycling/periodicRestart')
        $attr = { param($n, $a, $d) if ($n -and $n.HasAttribute($a)) { $n.GetAttribute($a) } else { $d } }
        $v = & $attr $pool 'managedRuntimeVersion' 'v4.0'; Check 'H-02' ($v -eq '') "managedRuntimeVersion='' (No Managed Code; thấy '$v')"
        $v = & $attr $pool 'managedPipelineMode' 'Integrated'; Check 'H-03' ($v -eq 'Integrated') "managedPipelineMode=Integrated (thấy '$v')"
        $v = & $attr $pm 'maxProcesses' '1'; Check 'H-04' ($v -eq '1') "processModel.maxProcesses=1 (thấy '$v')"
        $v = & $attr $rc 'disallowOverlappingRotation' 'false'; Check 'H-05' ($v -eq 'true') "recycling.disallowOverlappingRotation=true (thấy '$v')"
        $v = & $attr $pr 'time' '1.05:00:00'; Check 'H-06' ($v -eq '00:00:00') "periodicRestart.time=00:00:00 (thấy '$v')"
        $v = & $attr $pm 'idleTimeout' '00:20:00'; Check 'H-07' ($v -eq '00:00:00') "processModel.idleTimeout=00:00:00 (thấy '$v')"
        $v = & $attr $pm 'loadUserProfile' 'false'; Check 'H-08' ($v -eq 'true') "processModel.loadUserProfile=true (DPAPI, deployment.md §6.2; thấy '$v')"
        $v = & $attr $pool 'startMode' 'OnDemand'; Check 'H-09' ($v -eq 'AlwaysRunning') "startMode=AlwaysRunning (thấy '$v')"
        $v = & $attr $pm 'identityType' 'ApplicationPoolIdentity'
        Check 'H-10' ($v -eq 'ApplicationPoolIdentity') "identityType=ApplicationPoolIdentity (thấy '$v')" -WarnOnly:$AllowNonApplicationPoolIdentity
        $envs = @{}
        foreach ($e in @($pool.SelectNodes('environmentVariables/add'))) { $envs[$e.name] = $e.value }
        foreach ($k in $RequiredEnvironment) { Check 'H-11' ($envs.ContainsKey($k) -and $envs[$k]) "biến môi trường App Pool '$k' có giá trị" }
        Check 'H-12' (-not $envs.ContainsKey('MSA_ADMIN_PASSWORD')) 'App Pool không có MSA_ADMIN_PASSWORD (deployment.md §6.5.2)'
        if ($envs.ContainsKey('ASPNETCORE_ENVIRONMENT')) { Check 'H-13' ($envs['ASPNETCORE_ENVIRONMENT'] -eq 'Production') ("ASPNETCORE_ENVIRONMENT=Production (thấy '{0}')" -f $envs['ASPNETCORE_ENVIRONMENT']) }
        if ($envs.ContainsKey('AllowedHosts')) {
            $hosts = $envs['AllowedHosts'] -split ';' | Where-Object { $_ }
            Check 'H-14' (-not ($hosts -contains '*')) "AllowedHosts không có '*' (thấy '$($envs['AllowedHosts'])')"
            if ($HostName) { Check 'H-15' ($hosts -contains $HostName) "AllowedHosts có '$HostName'" }
        }
        if ($envs.ContainsKey('ConnectionStrings__AnalyzerDatabase')) {
            $cs = $envs['ConnectionStrings__AnalyzerDatabase']
            Check 'H-16' ($cs -match 'Default Timeout=30') 'chuỗi kết nối có Default Timeout=30 (deployment.md §6.1)'
            $ds = Get-MsaDataSourceFromConnectionString $cs
            Check 'H-17' ([IO.Path]::IsPathRooted($ds)) "Data Source là đường dẫn tuyệt đối ($ds)"
        }
        Check 'H-18' (-not $envs.ContainsKey('Database__WriteGate__Guard')) 'không đặt Database__WriteGate__Guard ở Production (deployment.md §6.1)'
        foreach ($k in @($envs.Keys)) { if ($k -match '(?i)password|secret|pwd') { Check 'H-19' $false "biến môi trường '$k' có vẻ là bí mật; không đặt bí mật ở App Pool" } }
    }
    $site = $ah.SelectSingleNode("/configuration/system.applicationHost/sites/site[@name='$SiteName']")
    Check 'H-20' ($null -ne $site) "Site '$SiteName' tồn tại"
    if ($site) {
        $app = $site.SelectSingleNode("application[@path='/']")
        $appPool = if ($app -and $app.HasAttribute('applicationPool')) { $app.applicationPool } else {
            $d = $site.SelectSingleNode('applicationDefaults'); if ($d -and $d.HasAttribute('applicationPool')) { $d.applicationPool } else { '' } }
        Check 'H-21' ($appPool -eq $AppPoolName) "ứng dụng gốc dùng App Pool '$AppPoolName' (thấy '$appPool')"
        $preApp = if ($app -and $app.HasAttribute('preloadEnabled')) { $app.preloadEnabled } else { $null }
        $defs = $site.SelectSingleNode('applicationDefaults')
        $preDef = if ($defs -and $defs.HasAttribute('preloadEnabled')) { $defs.preloadEnabled } else { $null }
        $siteDefaults = $ah.SelectSingleNode('/configuration/system.applicationHost/sites/applicationDefaults')
        $preGlobal = if ($siteDefaults -and $siteDefaults.HasAttribute('preloadEnabled')) { $siteDefaults.preloadEnabled } else { 'false' }
        $effective = if ($null -ne $preApp) { $preApp } elseif ($null -ne $preDef) { $preDef } else { $preGlobal }
        Check 'H-22' ($effective -eq 'true') "preloadEnabled hiệu lực = true (ứng dụng '$preApp', site '$preDef', mặc định '$preGlobal'; ADR-004 §4.1)"
        $vd = $site.SelectSingleNode("application[@path='/']/virtualDirectory[@path='/']")
        $phys = if ($vd) { [Environment]::ExpandEnvironmentVariables($vd.physicalPath) } else { '' }
        Check 'H-23' ($phys -ne '') "physicalPath = '$phys'"
        if ($phys -and (Test-Path -LiteralPath $phys)) {
            $j = Get-MsaJunctionTarget $phys
            Check 'H-24' ($null -ne $j) "physicalPath là junction (ADR-004 §4.8; trỏ tới '$j')" -WarnOnly
        }
        $bindings = @($site.SelectNodes('bindings/binding'))
        $https = @($bindings | Where-Object { $_.protocol -eq 'https' })
        Check 'H-25' ($https.Count -ge 1) ("có binding https (thấy: {0})" -f (($bindings | ForEach-Object { "$($_.protocol) $($_.bindingInformation)" }) -join '; '))
        if ($HostName) {
            $want = "*:${HttpsPort}:$HostName"
            $b = @($https | Where-Object { $_.bindingInformation -eq $want -or $_.bindingInformation -like "*:${HttpsPort}:$HostName" })
            Check 'H-26' ($b.Count -ge 1) "binding https '$want'"
            if ($b.Count -ge 1) { Check 'H-27' ($b[0].HasAttribute('sslFlags') -and ([int]$b[0].sslFlags -band 1)) 'binding https có SNI (sslFlags chứa 1)' -WarnOnly }
        }
        $lim = $site.SelectSingleNode('limits')
        $mc = if ($lim -and $lim.HasAttribute('maxConnections')) { $lim.maxConnections } else { '4294967295' }
        Check 'H-28' ([int64]$mc -le $MaxConnections) "site limits maxConnections ≤ $MaxConnections (thấy $mc; ADR-004 §4.2)"
    }
    $gm = @($ah.SelectNodes("/configuration/system.webServer/globalModules/add[@name='ApplicationInitializationModule']"))
    Check 'H-30' ($gm.Count -ge 1) 'globalModules có ApplicationInitializationModule (tính năng Web-AppInit)'
    $an = @($ah.SelectNodes("/configuration/system.webServer/globalModules/add[@name='AspNetCoreModuleV2']"))
    Check 'H-31' ($an.Count -ge 1) 'globalModules có AspNetCoreModuleV2 (Hosting Bundle)'
    $srvHeaders = @($ah.SelectNodes('/configuration/system.webServer/httpProtocol/customHeaders/add') | ForEach-Object { $_.name })
    $appHeaders = 'Content-Security-Policy', 'Permissions-Policy', 'X-Content-Type-Options', 'X-Frame-Options', 'Referrer-Policy', 'Strict-Transport-Security'
    $dup = @($srvHeaders | Where-Object { $appHeaders -contains $_ })
    Check 'H-32' ($dup.Count -eq 0) ("cấp máy chủ không thêm header của ứng dụng (deployment.md §8.2; thấy: {0})" -f (($srvHeaders) -join ', '))
    $srvRl = $ah.SelectSingleNode('/configuration/system.webServer/security/requestFiltering/requestLimits')
    if ($srvRl -and $srvRl.HasAttribute('maxAllowedContentLength')) {
        Check 'H-33' ([int64]$srvRl.maxAllowedContentLength -ge 30000000) ("cấp máy chủ maxAllowedContentLength ≥ 30000000 hoặc không đặt (thấy {0})" -f $srvRl.maxAllowedContentLength) -WarnOnly
    }
    $loc = $ah.SelectSingleNode("/configuration/location[@path='$SiteName']/system.webServer/security/requestFiltering/requestLimits")
    if ($loc -and $loc.HasAttribute('maxAllowedContentLength')) {
        Check 'H-34' ($loc.maxAllowedContentLength -eq '30000000') ("<location path='$SiteName'> maxAllowedContentLength=30000000 (thấy {0})" -f $loc.maxAllowedContentLength)
    }
}

# ---------- quyền NTFS (DEV-FIX-069, BUG-070) ----------
if ($AppRoot) {
    Write-MsaLog -Level STEP -Message "Kiểm quyền NTFS: $AppRoot"
    if (-not (Test-Path -LiteralPath $AppRoot -PathType Container)) { Check 'H-35' $false "không thấy -AppRoot $AppRoot" }
    else {
        $rootAcl = Get-Acl -LiteralPath $AppRoot
        Check 'H-35' $rootAcl.AreAccessRulesProtected "<AppRoot> $AppRoot đã bỏ kế thừa ACL (ADR-004 §4.1, deployment.md §7.3)"
        $targets = @($AppRoot) + $pdbRoots
        foreach ($t in $targets) {
            $w = @(Get-MsaWriteAce -Path $t -Sid @(Get-MsaBroadSid))
            Check 'H-36' ($w.Count -eq 0) ("nhóm rộng không có quyền ghi trên {0}{1}" -f $t, $(if ($w.Count) { ' (thấy: ' + ($w -join '; ') + ')' } else { '' }))
        }
        if (-not $AppPoolAccount) { $AppPoolAccount = "IIS AppPool\$AppPoolName" }
        $poolSid = (ConvertFrom-MsaIcaclsGrant "${AppPoolAccount}:(OI)(CI)RX").Sid
        if (-not $poolSid) { Check 'H-37' $false "không phân giải được tài khoản App Pool '$AppPoolAccount'" -WarnOnly }
        else {
            foreach ($t in $targets) {
                $w = @(Get-MsaWriteAce -Path $t -Sid @($poolSid))
                Check 'H-37' ($w.Count -eq 0) ("App Pool '{0}' chỉ Read & Execute trên {1}{2}" -f $AppPoolAccount, $t, $(if ($w.Count) { ' (thấy: ' + ($w -join '; ') + ')' } else { '' }))
            }
        }
    }
}

Write-MsaLog -Level STEP -Message ("Kết quả kiểm tĩnh: {0} FAIL, {1} WARN" -f $script:fail, $script:warn)
if ($script:fail -gt 0) { exit 1 } else { exit 0 }
