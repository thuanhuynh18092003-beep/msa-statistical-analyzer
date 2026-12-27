# TASK-033 (ADR-004 §4.1–4.8): hàm dùng chung cho các script triển khai MSA Statistical Analyzer.
# Chạy được trên Windows PowerShell 5.1 (Windows Server 2019/2022) và PowerShell 7. Không phụ thuộc module WebAdministration.
# Không chứa giá trị riêng của môi trường: mọi đường dẫn, tên máy, tài khoản, thumbprint đều do script gọi truyền vào.
Set-StrictMode -Version 2.0
# Ghi tiếng Việt đúng khi stdout bị chuyển hướng (Task Scheduler, tệp log, tiến trình cha đọc UTF-8).
try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false) } catch { }

$script:MsaLogFile = $null

function Start-MsaLog {
    <# Bắt đầu ghi nhật ký vào tệp (UTF-8 không BOM, mỗi dòng một sự kiện). #>
    param([Parameter(Mandatory = $true)][string]$Path)
    $dir = Split-Path -Parent $Path
    # QS-49-3: thư mục nhật ký được tạo cả khi chạy -WhatIf (chỉ thư mục nhật ký), để -WhatIf không lỗi ở lần chạy đầu.
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir -WhatIf:$false | Out-Null }
    $script:MsaLogFile = $Path
    Write-MsaLog -Level INFO -Message ("Bắt đầu nhật ký: {0} | máy {1} | người chạy {2} | PowerShell {3}" -f $Path, $env:COMPUTERNAME, [Environment]::UserName, $PSVersionTable.PSVersion)
}

function Write-MsaLog {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Message,
        [ValidateSet('INFO', 'STEP', 'PASS', 'WARN', 'FAIL', 'WHATIF')][string]$Level = 'INFO'
    )
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'), $Level, $Message
    $color = switch ($Level) { 'PASS' { 'Green' } 'WARN' { 'Yellow' } 'FAIL' { 'Red' } 'STEP' { 'Cyan' } 'WHATIF' { 'Magenta' } default { 'Gray' } }
    Write-Host $line -ForegroundColor $color
    if ($script:MsaLogFile) {
        [IO.File]::AppendAllText($script:MsaLogFile, $line + "`r`n", (New-Object Text.UTF8Encoding($false)))
    }
}

function Get-MsaSha256 {
    param([Parameter(Mandatory = $true)][string]$Path)
    # DEV-FIX-075 (BUG-075): -LiteralPath (tên có [ ] không bị hiểu là ký tự đại diện); hash rỗng/sai dạng là lỗi, không trả chuỗi rỗng.
    # QS-49-3: Get-FileHash của PowerShell 5.1 làm theo -WhatIf của script gọi và không trả gì, nên băm trực tiếp bằng .NET
    # (mở như File.OpenRead của Get-FileHash: chỉ đọc, FileShare.Read). Đọc hash không thay đổi gì nên luôn chạy thật.
    $full = Convert-Path -LiteralPath $Path -ErrorAction Stop
    $stream = [IO.File]::OpenRead($full)
    try { $sha = [Security.Cryptography.SHA256]::Create(); try { $h = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') } finally { $sha.Dispose() } }
    finally { $stream.Dispose() }
    if ($h -cnotmatch '^[0-9A-F]{64}$') { throw ("Không tính được SHA-256 của {0} (thấy '{1}')" -f $Path, $h) }
    $h
}

function Read-MsaSha256File {
    <# Đọc tệp .sha256 (định dạng "HASH  tên-tệp" của MSA.Backup hoặc chỉ "HASH"). #>
    param([Parameter(Mandatory = $true)][string]$Path)
    $first = (Get-Content -LiteralPath $Path -TotalCount 1).Trim()
    ($first -split '\s+')[0].ToUpperInvariant()
}

function ConvertTo-MsaArgumentString {
    <# Ghép mảng đối số thành dòng lệnh Windows (quy tắc CommandLineToArgvW). #>
    param([string[]]$ArgumentList)
    $parts = foreach ($a in $ArgumentList) {
        if ($null -eq $a) { continue }
        if ($a -ne '' -and $a -notmatch '[\s"]') { $a; continue }
        $sb = New-Object Text.StringBuilder
        [void]$sb.Append('"')
        $bs = 0
        foreach ($ch in $a.ToCharArray()) {
            if ($ch -eq '\') { $bs++; continue }
            if ($ch -eq '"') { [void]$sb.Append([char]92, 2 * $bs + 1); [void]$sb.Append('"'); $bs = 0; continue }
            if ($bs) { [void]$sb.Append([char]92, $bs); $bs = 0 }
            [void]$sb.Append($ch)
        }
        if ($bs) { [void]$sb.Append([char]92, 2 * $bs) }
        [void]$sb.Append('"')
        $sb.ToString()
    }
    $parts -join ' '
}

function Invoke-MsaProcess {
    <#
      Chạy một tiến trình, chờ thoát, thu stdout/stderr (UTF-8), ghi vào nhật ký. Trả về đối tượng có ExitCode, StdOut, StdErr, Milliseconds.
      -SecretValues: các chuỗi phải che (thay bằng ***) trước khi ghi nhật ký.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory = (Get-Location).Path,
        [hashtable]$Environment = @{},
        [string[]]$RemoveEnvironment = @(),
        [string]$StandardInput,
        [int]$TimeoutSeconds = 3600,
        [string[]]$SecretValues = @(),
        [switch]$Quiet
    )
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ConvertTo-MsaArgumentString $ArgumentList
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardInput = $PSBoundParameters.ContainsKey('StandardInput')
    $psi.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object Text.UTF8Encoding($false)
    $psi.CreateNoWindow = $true
    foreach ($k in $Environment.Keys) { $psi.EnvironmentVariables[$k] = [string]$Environment[$k] }
    foreach ($k in $RemoveEnvironment) { if ($psi.EnvironmentVariables.ContainsKey($k)) { $psi.EnvironmentVariables.Remove($k) } }
    $mask = {
        param([string]$s)
        foreach ($v in $SecretValues) { if ($v) { $s = $s.Replace($v, '***') } }
        $s
    }
    if (-not $Quiet) { Write-MsaLog -Level INFO -Message (& $mask ('> {0} {1}' -f $FilePath, $psi.Arguments)) }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    if ($psi.RedirectStandardInput) {
        $p.StandardInput.Write($StandardInput)
        $p.StandardInput.Close()
    }
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
        try { $p.Kill() } catch { }
        throw ("Tiến trình {0} chạy quá {1} giây, đã dừng." -f $FilePath, $TimeoutSeconds)
    }
    $p.WaitForExit()
    $sw.Stop()
    $result = [pscustomobject]@{
        ExitCode     = $p.ExitCode
        StdOut       = $outTask.Result
        StdErr       = $errTask.Result
        Milliseconds = $sw.ElapsedMilliseconds
    }
    if (-not $Quiet) {
        foreach ($l in ($result.StdOut -split "`r?`n")) { if ($l) { Write-MsaLog -Level INFO -Message (& $mask ('  | ' + $l)) } }
        foreach ($l in ($result.StdErr -split "`r?`n")) { if ($l) { Write-MsaLog -Level WARN -Message (& $mask ('  ! ' + $l)) } }
        Write-MsaLog -Level INFO -Message ('  mã thoát {0}, {1} ms' -f $result.ExitCode, $result.Milliseconds)
    }
    $result
}

function Test-MsaAdministrator {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-MsaJunctionTarget {
    <# Trả về thư mục đích của junction, hoặc $null nếu không phải junction/không tồn tại. #>
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $item = Get-Item -LiteralPath $Path -Force
    if (-not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return $null }
    $t = $item.Target
    if ($t -is [array]) { $t = $t[0] }
    if (-not $t) { return $null }
    # PowerShell 5.1 có thể trả về dạng \??\D:\...
    $t = $t -replace '^\\\\\?\?\\', '' -replace '^\\\?\?\\', ''
    [IO.Path]::GetFullPath($t).TrimEnd('\')
}

function Set-MsaJunction {
    <#
      Trỏ junction $Path tới $Target. Chỉ gỡ junction (rmdir), KHÔNG xóa nội dung thư mục đích.
      Từ chối nếu $Path là thư mục thật (không phải junction).
    #>
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string]$Target)
    $Target = [IO.Path]::GetFullPath($Target).TrimEnd('\')
    if (-not (Test-Path -LiteralPath $Target -PathType Container)) { throw "Thư mục đích không tồn tại: $Target" }
    if (Test-Path -LiteralPath $Path) {
        if ($null -eq (Get-MsaJunctionTarget $Path)) { throw "$Path đã tồn tại và không phải junction. Không tự xóa; kiểm tra tay." }
        # rmdir trên junction chỉ gỡ điểm nối, không đụng tệp trong thư mục đích.
        & cmd.exe /d /c rmdir "$Path"
        if ($LASTEXITCODE -ne 0 -or (Test-Path -LiteralPath $Path)) { throw "Không gỡ được junction $Path" }
    }
    $out = & cmd.exe /d /c mklink /J "$Path" "$Target" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Không tạo được junction $Path -> $Target : $out" }
    $now = Get-MsaJunctionTarget $Path
    if ($now -ne $Target) { throw "Junction $Path trỏ tới '$now', mong đợi '$Target'" }
}

function Wait-MsaHttpStatus {
    <#
      Chờ tới khi URL trả mã mong đợi. Dùng curl.exe của Windows (có sẵn từ Windows 10 1803/Server 2019).
      -HostHeader: gửi Host khác URL (ví dụ kiểm qua IP). -CaCertFile: tin một CA riêng (không đụng kho chứng chỉ máy).
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [int]$ExpectedStatus = 200,
        [int]$TimeoutSeconds = 120,
        [string]$CaCertFile,
        [string[]]$Resolve = @()
    )
    $curl = Join-Path $env:windir 'System32\curl.exe'
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $last = ''
    do {
        $a = @('-s', '-o', 'NUL', '-w', '%{http_code}', '--max-time', '10')
        if ($CaCertFile) { $a += @('--cacert', $CaCertFile) }
        foreach ($r in $Resolve) { $a += @('--resolve', $r) }
        $a += $Url
        $last = (& $curl @a) 2>$null
        if ([int]("0$last") -eq $ExpectedStatus) { return $true }
        Start-Sleep -Seconds 2
    } while ((Get-Date) -lt $deadline)
    Write-MsaLog -Level WARN -Message ("{0} vẫn trả '{1}' sau {2} s (mong đợi {3})" -f $Url, $last, $TimeoutSeconds, $ExpectedStatus)
    $false
}

function Get-MsaDataSourceFromConnectionString {
    param([Parameter(Mandatory = $true)][string]$ConnectionString)
    foreach ($part in $ConnectionString -split ';') {
        $kv = $part -split '=', 2
        if ($kv.Count -eq 2 -and $kv[0].Trim() -match '^(Data Source|DataSource|Filename)$') { return $kv[1].Trim() }
    }
    throw 'Chuỗi kết nối không có Data Source.'
}

function Stop-MsaApplication {
    <#
      Dừng ứng dụng trước khi đổi phiên bản/khôi phục.
      IIS: đặt app_offline.htm vào thư mục site (ANCM tắt ứng dụng êm), rồi dừng App Pool và chờ w3wp của pool thoát.
      Service: dừng dịch vụ Windows (phương án C). None: không làm gì (người vận hành tự dừng, ví dụ diễn tập Kestrel).
    #>
    param(
        [ValidateSet('IIS', 'Service', 'Custom', 'None')][string]$HostingMode,
        [string]$SitePath, [string]$AppPoolName, [string]$ServiceName, [string]$Command,
        [string]$AppcmdPath = (Join-Path $env:windir 'System32\inetsrv\appcmd.exe'),
        [int]$TimeoutSeconds = 120
    )
    switch ($HostingMode) {
        'IIS' {
            $offline = Join-Path $SitePath 'app_offline.htm'
            [IO.File]::WriteAllText($offline, '<!doctype html><html lang="vi"><meta charset="utf-8"><title>Đang bảo trì</title><h1>Ứng dụng đang được cập nhật.</h1><p>Vui lòng quay lại sau vài phút.</p></html>', (New-Object Text.UTF8Encoding($false)))
            Write-MsaLog -Level INFO -Message "Đã đặt $offline"
            Start-Sleep -Seconds 5
            $r = Invoke-MsaProcess -FilePath $AppcmdPath -ArgumentList @('stop', 'apppool', "/apppool.name:$AppPoolName")
            $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
            do {
                $w = @(Get-CimInstance Win32_Process -Filter "Name='w3wp.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match [regex]::Escape("-ap `"$AppPoolName`"") })
                if (-not $w.Count) { Write-MsaLog -Level PASS -Message "App Pool $AppPoolName đã dừng, không còn w3wp"; return }
                Start-Sleep -Seconds 2
            } while ((Get-Date) -lt $deadline)
            throw "w3wp của App Pool $AppPoolName chưa thoát sau $TimeoutSeconds s"
        }
        'Service' {
            Stop-Service -Name $ServiceName -ErrorAction Stop
            (Get-Service -Name $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds($TimeoutSeconds))
            Write-MsaLog -Level PASS -Message "Dịch vụ $ServiceName đã dừng"
        }
        'Custom' { if (-not $Command) { throw 'HostingMode Custom cần -StopCommand' }; Write-MsaLog -Level INFO -Message "Lệnh dừng: $Command"; & ([scriptblock]::Create($Command)) }
        'None' { Write-MsaLog -Level WARN -Message 'HostingMode None: người vận hành phải tự bảo đảm ứng dụng đã dừng (MSA.Backup restore vẫn tự kiểm).' }
    }
}

function Start-MsaApplication {
    param(
        [ValidateSet('IIS', 'Service', 'Custom', 'None')][string]$HostingMode,
        [string]$SitePath, [string]$AppPoolName, [string]$ServiceName, [string]$Command,
        [string]$AppcmdPath = (Join-Path $env:windir 'System32\inetsrv\appcmd.exe')
    )
    switch ($HostingMode) {
        'IIS' {
            $offline = Join-Path $SitePath 'app_offline.htm'
            if (Test-Path -LiteralPath $offline) { Remove-Item -LiteralPath $offline -Force; Write-MsaLog -Level INFO -Message "Đã gỡ $offline" }
            $r = Invoke-MsaProcess -FilePath $AppcmdPath -ArgumentList @('start', 'apppool', "/apppool.name:$AppPoolName")
            if ($r.ExitCode -ne 0) { throw "Không khởi động được App Pool $AppPoolName" }
        }
        'Service' { Start-Service -Name $ServiceName -ErrorAction Stop; Write-MsaLog -Level PASS -Message "Đã khởi động dịch vụ $ServiceName" }
        'Custom' { if (-not $Command) { throw 'HostingMode Custom cần -StartCommand' }; Write-MsaLog -Level INFO -Message "Lệnh khởi động: $Command"; & ([scriptblock]::Create($Command)) }
        'None' { Write-MsaLog -Level WARN -Message 'HostingMode None: người vận hành tự khởi động ứng dụng.' }
    }
}

function Add-MsaDeployLog {
    <# Ghi một dòng vào <AppRoot>\deploy-log.txt (UTF-8, phân cách tab). #>
    param([Parameter(Mandatory = $true)][string]$AppRoot, [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Entry)
    $path = Join-Path $AppRoot 'deploy-log.txt'
    $cols = 'Time', 'Action', 'Result', 'Version', 'Previous', 'PackageSha256', 'BackupFile', 'BackupSha256', 'Operator', 'Machine', 'DurationSeconds', 'Note'
    if (-not (Test-Path -LiteralPath $path)) { [IO.File]::WriteAllText($path, ($cols -join "`t") + "`r`n", (New-Object Text.UTF8Encoding($false))) }
    $Entry['Time'] = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz'); $Entry['Operator'] = [Environment]::UserDomainName + '\' + [Environment]::UserName; $Entry['Machine'] = $env:COMPUTERNAME
    $line = ($cols | ForEach-Object { ([string]$Entry[$_]) -replace "[`t`r`n]", ' ' }) -join "`t"
    [IO.File]::AppendAllText($path, $line + "`r`n", (New-Object Text.UTF8Encoding($false)))
}

function Invoke-MsaBackupTool {
    <# Chạy MSA.Backup.exe; trả về kết quả và đường dẫn bản sao vừa tạo (với lệnh backup). #>
    param([Parameter(Mandatory = $true)][string]$ToolPath, [Parameter(Mandatory = $true)][string[]]$ArgumentList)
    if (-not (Test-Path -LiteralPath $ToolPath)) { throw "Không thấy công cụ sao lưu $ToolPath" }
    Invoke-MsaProcess -FilePath $ToolPath -ArgumentList $ArgumentList -WorkingDirectory (Split-Path -Parent $ToolPath)
}

# ---------------------------------------------------------------- ACL NTFS (DEV-FIX-069, BUG-070; ADR-004 §4.1, deployment.md §7.3)
# Nhóm rộng không được có ACE cho phép trên thư mục MSA: Users, Authenticated Users, Everyone, CREATOR OWNER, IIS_IUSRS, INTERACTIVE,
# Guests, ANONYMOUS LOGON, This Organization, LOCAL. Danh tính ảo "IIS AppPool\<tên>" nằm trong Authenticated Users, Users, IIS_IUSRS,
# nên một ACE kế thừa từ gốc ổ (ví dụ D:\ có Authenticated Users: Modify) đủ để App Pool ghi được gói phát hành.
$script:MsaBroadSids = @('S-1-5-32-545', 'S-1-5-11', 'S-1-1-0', 'S-1-3-0', 'S-1-5-32-568', 'S-1-5-4', 'S-1-5-32-546', 'S-1-5-7', 'S-1-5-15', 'S-1-2-0')
# Bit ghi: WriteData 0x2, AppendData 0x4, WriteExtendedAttributes 0x10, DeleteSubdirectoriesAndFiles 0x40, WriteAttributes 0x100,
# Delete 0x10000, ChangePermissions 0x40000, TakeOwnership 0x80000, GENERIC_ALL 0x10000000, GENERIC_WRITE 0x40000000.
$script:MsaWriteMask = 0x2 -bor 0x4 -bor 0x10 -bor 0x40 -bor 0x100 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000

function Get-MsaBroadSid { <# SID các nhóm rộng (dạng chuỗi, không có '*'). #> $script:MsaBroadSids }

function Format-MsaSid {
    param([Parameter(Mandatory = $true)][string]$Sid)
    try { '{0} ({1})' -f (New-Object Security.Principal.SecurityIdentifier($Sid)).Translate([Security.Principal.NTAccount]).Value, $Sid } catch { $Sid }
}

function ConvertFrom-MsaIcaclsGrant {
    <# 'tài khoản:(OI)(CI)RX' hoặc '*S-1-5-18:(OI)(CI)F' → tài khoản, SID (null nếu chưa phân giải được), quyền, có (OI)(CI) không. #>
    param([Parameter(Mandatory = $true)][string]$Grant)
    $m = [regex]::Match($Grant, '^(?<who>.+?):(?<inh>(?:\((?:OI|CI)\))*)(?<r>F|M|RX|R)$')
    if (-not $m.Success) { throw "Không hiểu quyền icacls '$Grant'" }
    $who = $m.Groups['who'].Value
    $sid = $null
    try {
        if ($who.StartsWith('*')) { $sid = (New-Object Security.Principal.SecurityIdentifier($who.Substring(1))).Value }
        else { $sid = (New-Object Security.Principal.NTAccount($who)).Translate([Security.Principal.SecurityIdentifier]).Value }
    } catch { $sid = $null }
    $rights = switch ($m.Groups['r'].Value) { 'F' { 0x1F01FF } 'M' { 0x1301BF } 'RX' { 0x1200A9 } 'R' { 0x120089 } }
    $inh = $m.Groups['inh'].Value
    [pscustomobject]@{ Grant = $Grant; Account = $who; Sid = $sid; Rights = $rights; Inherit = ($inh -match 'OI' -and $inh -match 'CI') }
}

function Get-MsaAclProblem {
    <# So DACL của một thư mục với ACL tường minh mong muốn (danh sách dạng icacls). Chỉ đọc, không đổi gì.
       Trả về các mục @{ Level; Detail }, rỗng = đúng:
         FAIL: thư mục chưa có; kế thừa còn bật hoặc còn ACE kế thừa; thiếu/sai ACE mong muốn; nhóm rộng có ACE cho phép.
         WARN: tài khoản cụ thể khác có quyền ghi (script không tự gỡ; IT xác nhận hoặc gỡ tay). #>
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string[]]$Grants)
    $out = New-Object System.Collections.Generic.List[object]
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = 'chưa có thư mục' }); return $out.ToArray() }
    $acl = Get-Acl -LiteralPath $Path
    if (-not $acl.AreAccessRulesProtected) { $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = 'kế thừa ACL từ thư mục cha còn bật (cần /inheritance:r)' }) }
    $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
    $inherited = @($rules | Where-Object { $_.IsInherited })
    if ($inherited.Count) {
        $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = ('còn {0} ACE kế thừa: {1}' -f $inherited.Count, (($inherited | ForEach-Object { '{0} {1} {2}' -f (Format-MsaSid $_.IdentityReference.Value), $_.AccessControlType, $_.FileSystemRights }) -join '; ')) })
    }
    $explicitAllow = @($rules | Where-Object { -not $_.IsInherited -and $_.AccessControlType -eq 'Allow' })
    $want = @($Grants | ForEach-Object { ConvertFrom-MsaIcaclsGrant $_ })
    $sync = 0x100000
    foreach ($w in $want) {
        if (-not $w.Sid) { $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = "không phân giải được tài khoản '$($w.Account)' (App Pool hoặc tài khoản chưa tạo?)" }); continue }
        $mine = @($explicitAllow | Where-Object { $_.IdentityReference.Value -eq $w.Sid })
        $union = 0; foreach ($r in $mine) { $union = $union -bor ([int]$r.FileSystemRights) }
        $exact = @($mine | Where-Object { (([int]$_.InheritanceFlags) -band 3) -eq 3 -and ([int]$_.PropagationFlags) -eq 0 -and ((([int]$_.FileSystemRights) -bor $sync) -eq ($w.Rights -bor $sync)) })
        if (-not $mine.Count) { $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = "thiếu ACE $($w.Grant)" }) }
        elseif ((($union -bor $sync) -ne ($w.Rights -bor $sync)) -or -not $exact.Count) {
            $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = ('ACE của {0} khác mong muốn {1} (thấy: {2})' -f $w.Account, $w.Grant, (($mine | ForEach-Object { '{0} [{1}]' -f $_.FileSystemRights, $_.InheritanceFlags }) -join '; ')) })
        }
    }
    $wantSids = @($want | ForEach-Object { $_.Sid } | Where-Object { $_ })
    foreach ($r in $explicitAllow) {
        $sid = $r.IdentityReference.Value
        if ($wantSids -contains $sid) { continue }
        if ($script:MsaBroadSids -contains $sid) { $out.Add([pscustomobject]@{ Level = 'FAIL'; Detail = ('nhóm rộng {0} có ACE cho phép {1}' -f (Format-MsaSid $sid), $r.FileSystemRights) }) }
        elseif ((([int]$r.FileSystemRights) -band $script:MsaWriteMask) -ne 0) { $out.Add([pscustomobject]@{ Level = 'WARN'; Detail = ('tài khoản khác {0} có quyền ghi {1} (script không tự gỡ; IT xác nhận)' -f (Format-MsaSid $sid), $r.FileSystemRights) }) }
    }
    $out.ToArray()
}

function Get-MsaWriteAce {
    <# Các ACE cho phép có bit ghi (kể cả kế thừa) của những SID cho trước trên một đường dẫn (junction: đọc ACL của thư mục đích). Chỉ đọc. #>
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string[]]$Sid)
    $p = $Path; $j = Get-MsaJunctionTarget $Path; if ($j) { $p = $j }
    $acl = Get-Acl -LiteralPath $p
    @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | Where-Object {
            $_.AccessControlType -eq 'Allow' -and ($Sid -contains $_.IdentityReference.Value) -and ((([int]$_.FileSystemRights) -band $script:MsaWriteMask) -ne 0) } |
        ForEach-Object { '{0}: {1}{2}' -f (Format-MsaSid $_.IdentityReference.Value), $_.FileSystemRights, $(if ($_.IsInherited) { ' (kế thừa)' } else { '' }) })
}

Export-ModuleMember -Function *-Msa*
