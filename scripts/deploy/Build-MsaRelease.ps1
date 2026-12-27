<#
.SYNOPSIS
  TASK-033 (ADR-004 §4.8 bước 1, deployment.md §2): dựng gói phát hành Release từ CLONE SẠCH của một tag/commit đã nghiệm thu.

.DESCRIPTION
  1. git clone vào thư mục mới (chưa tồn tại), checkout -Ref, kiểm `git status --porcelain` rỗng.
  2. Sinh manifest nguồn bằng scripts\make-manifest.ps1 (phạm vi mặc định) và so với -ExpectedManifestSha256 (nếu có).
  3. dotnet build -c Release (0 lỗi, 0 cảnh báo), dotnet test -c Release (đếm PASS/FAIL/SKIP; SKIP > 0 là lỗi),
     dotnet list package --vulnerable --include-transitive (0 gói).
  4. dotnet publish MSA.Analyzer.Web và tools\MSA.Backup vào <OutputRoot>\<Version>\{MSA.Analyzer.Web, MSA.Backup}.
  5. Kiểm tĩnh gói (Test-MsaPublishPackage.ps1), ghi publish-manifest.txt (đường dẫn tương đối + SHA-256), nén
     MSA-<Version>.zip kèm MSA-<Version>.zip.sha256 và release-info.txt (tag, commit, manifest nguồn, số test).

  Không đụng vào thư mục làm việc của nhà phát triển; mọi tệp tạo ra nằm trong -WorkRoot và -OutputRoot.

.PARAMETER Repository  Đường dẫn hoặc URL repo Git (ADR-001).
.PARAMETER Ref         Tag hoặc commit, ví dụ accept/TASK-041 hoặc 83cf76e.
.PARAMETER Version     Tên phiên bản thư mục releases\, ví dụ 2026.12.27-1 (ADR-004 §4.8: release/<yyyy.MM.dd>-<n>).
.PARAMETER SkipTests   Chỉ dùng cho diễn tập bản cũ đã nghiệm thu (đã có bằng chứng test). Gói phát hành thật phải chạy test.

.EXAMPLE
  .\Build-MsaRelease.ps1 -Repository \\git\msa.git -Ref accept/TASK-041 -Version 2026.12.27-1 -WorkRoot D:\Build -OutputRoot D:\Build\artifacts `
     -ExpectedManifestSha256 CE576043AF01BED5FDB29073689AD33924BCFB893A50E42E26B553F9E67E03F6
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Repository,
    [Parameter(Mandatory = $true)][string]$Ref,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Za-z._-]+$')][string]$Version,
    [Parameter(Mandatory = $true)][string]$WorkRoot,
    [Parameter(Mandatory = $true)][string]$OutputRoot,
    [string]$ExpectedManifestSha256,
    [string]$ManifestScope,
    [switch]$SkipTests,
    [switch]$SkipVulnerabilityCheck,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'MsaDeploy.Common.psm1') -Force

$cloneDir = Join-Path $WorkRoot ("src-" + $Version)
$outDir = Join-Path $OutputRoot $Version
if (Test-Path -LiteralPath $cloneDir) { throw "Thư mục clone đã tồn tại: $cloneDir. Dùng -Version khác hoặc xóa thư mục build cũ (không dùng lại bản checkout, deployment.md §2)." }
if (Test-Path -LiteralPath $outDir) { throw "Thư mục gói đã tồn tại: $outDir" }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Start-MsaLog -Path (Join-Path $outDir 'build.log')
$info = [ordered]@{ Version = $Version; Ref = $Ref; Repository = $Repository; BuiltAt = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz'); Machine = $env:COMPUTERNAME }

function Assert-Exit($r, [string]$what) { if ($r.ExitCode -ne 0) { Write-MsaLog -Level FAIL -Message "$what thất bại (mã $($r.ExitCode))"; throw "$what thất bại" } }

Write-MsaLog -Level STEP -Message "1. Clone sạch $Repository @ $Ref -> $cloneDir"
$r = Invoke-MsaProcess -FilePath git -ArgumentList @('clone', '--quiet', '--no-hardlinks', $Repository, $cloneDir); Assert-Exit $r 'git clone'
$r = Invoke-MsaProcess -FilePath git -ArgumentList @('-c', 'advice.detachedHead=false', 'checkout', '--quiet', $Ref) -WorkingDirectory $cloneDir; Assert-Exit $r 'git checkout'
$r = Invoke-MsaProcess -FilePath git -ArgumentList @('rev-parse', 'HEAD') -WorkingDirectory $cloneDir -Quiet; $info.Commit = $r.StdOut.Trim()
$r = Invoke-MsaProcess -FilePath git -ArgumentList @('status', '--porcelain') -WorkingDirectory $cloneDir -Quiet
if ($r.StdOut.Trim()) { throw "git status --porcelain không rỗng trong clone sạch: $($r.StdOut)" }
Write-MsaLog -Level PASS -Message "commit $($info.Commit); git status --porcelain rỗng"

Write-MsaLog -Level STEP -Message '2. Manifest nguồn'
$manifest = Join-Path $outDir 'source-manifest.txt'
$mArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $cloneDir 'scripts\make-manifest.ps1'), '-Root', $cloneDir, '-Out', $manifest)
if ($ManifestScope) { $mArgs += @('-Scope', $ManifestScope) }
$r = Invoke-MsaProcess -FilePath powershell.exe -ArgumentList $mArgs; Assert-Exit $r 'make-manifest'
$info.SourceManifestSha256 = Get-MsaSha256 $manifest
$info.SourceManifestFiles = @(Get-Content -LiteralPath $manifest).Count
if ($ExpectedManifestSha256) {
    if ($info.SourceManifestSha256 -ne $ExpectedManifestSha256.ToUpperInvariant()) {
        Write-MsaLog -Level FAIL -Message "Manifest nguồn $($info.SourceManifestSha256) khác snapshot nghiệm thu $ExpectedManifestSha256. Dừng (CLAUDE.md quy tắc 1)."
        throw 'Manifest lệch'
    }
    Write-MsaLog -Level PASS -Message "manifest nguồn khớp snapshot nghiệm thu ($($info.SourceManifestFiles) tệp, $($info.SourceManifestSha256))"
} else { Write-MsaLog -Level WARN -Message "Không có -ExpectedManifestSha256: manifest nguồn $($info.SourceManifestSha256) ($($info.SourceManifestFiles) tệp) chưa được đối chiếu." }

$r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('--version') -Quiet; $info.Sdk = $r.StdOut.Trim()
Write-MsaLog -Level STEP -Message "3. Build Release (SDK $($info.Sdk))"
$r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('build', '-c', 'Release', '-nologo') -WorkingDirectory $cloneDir
[IO.File]::WriteAllText((Join-Path $outDir 'dotnet-build.log'), $r.StdOut + $r.StdErr, (New-Object Text.UTF8Encoding($false)))
Assert-Exit $r 'dotnet build'
$warn = [regex]::Match($r.StdOut, '(\d+)\s+Warning\(s\)'); $err = [regex]::Match($r.StdOut, '(\d+)\s+Error\(s\)')
$info.BuildWarnings = if ($warn.Success) { [int]$warn.Groups[1].Value } else { -1 }
$info.BuildErrors = if ($err.Success) { [int]$err.Groups[1].Value } else { -1 }
if ($info.BuildWarnings -ne 0 -or $info.BuildErrors -ne 0) { Write-MsaLog -Level FAIL -Message "Build: $($info.BuildErrors) lỗi, $($info.BuildWarnings) cảnh báo (yêu cầu 0/0)"; throw 'Build không sạch' }
Write-MsaLog -Level PASS -Message 'Build Release 0 lỗi, 0 cảnh báo'

if ($SkipTests) {
    Write-MsaLog -Level WARN -Message 'BỎ QUA dotnet test (-SkipTests). Chỉ dùng cho diễn tập bản đã nghiệm thu; gói phát hành thật phải chạy test.'
    $info.Tests = 'SKIPPED (-SkipTests)'
} else {
    Write-MsaLog -Level STEP -Message '3b. Test Release'
    $trxDir = Join-Path $outDir 'test-results'
    $r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('test', '-c', 'Release', '--no-build', '-nologo', '--logger', 'trx', '--results-directory', $trxDir) -WorkingDirectory $cloneDir -Quiet -TimeoutSeconds 7200
    [IO.File]::WriteAllText((Join-Path $outDir 'dotnet-test.log'), $r.StdOut + $r.StdErr, (New-Object Text.UTF8Encoding($false)))
    $tot = 0; $pass = 0; $failN = 0; $skip = 0
    foreach ($trx in Get-ChildItem -LiteralPath $trxDir -Filter *.trx -ErrorAction SilentlyContinue) {
        [xml]$x = Get-Content -LiteralPath $trx.FullName -Raw -Encoding UTF8
        $c = $x.TestRun.ResultSummary.Counters
        $tot += [int]$c.total; $pass += [int]$c.passed; $failN += [int]$c.failed; $skip += ([int]$c.notExecuted)
    }
    $info.Tests = "total=$tot passed=$pass failed=$failN notExecuted=$skip (mã thoát $($r.ExitCode))"
    if ($r.ExitCode -ne 0 -or $failN -gt 0 -or $skip -gt 0 -or $tot -eq 0) { Write-MsaLog -Level FAIL -Message "Test: $($info.Tests)"; throw 'Test không đạt' }
    Write-MsaLog -Level PASS -Message "Test: $($info.Tests)"
}

if ($SkipVulnerabilityCheck) { $info.Vulnerable = 'SKIPPED'; Write-MsaLog -Level WARN -Message 'BỎ QUA kiểm gói lỗ hổng (-SkipVulnerabilityCheck).' }
else {
    Write-MsaLog -Level STEP -Message '3c. dotnet list package --vulnerable --include-transitive'
    $r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('list', 'package', '--vulnerable', '--include-transitive') -WorkingDirectory $cloneDir -Quiet
    [IO.File]::WriteAllText((Join-Path $outDir 'vulnerable.log'), $r.StdOut + $r.StdErr, (New-Object Text.UTF8Encoding($false)))
    Assert-Exit $r 'dotnet list package --vulnerable'
    $hits = @($r.StdOut -split "`r?`n" | Where-Object { $_ -match '^\s+>\s' })
    $info.Vulnerable = "$($hits.Count) dòng gói có lỗ hổng"
    if ($hits.Count -gt 0) { Write-MsaLog -Level FAIL -Message ($hits -join ' | '); throw 'Có gói có lỗ hổng' }
    Write-MsaLog -Level PASS -Message 'Không có gói có lỗ hổng'
}

Write-MsaLog -Level STEP -Message '4. Publish'
$webOut = Join-Path $outDir 'MSA.Analyzer.Web'; $bakOut = Join-Path $outDir 'MSA.Backup'
$r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('publish', (Join-Path $cloneDir 'src\MSA.Analyzer.Web'), '-c', 'Release', '-nologo', '-o', $webOut) -WorkingDirectory $cloneDir -Quiet
[IO.File]::WriteAllText((Join-Path $outDir 'dotnet-publish-web.log'), $r.StdOut + $r.StdErr, (New-Object Text.UTF8Encoding($false))); Assert-Exit $r 'publish web'
$r = Invoke-MsaProcess -FilePath $Dotnet -ArgumentList @('publish', (Join-Path $cloneDir 'tools\MSA.Backup'), '-c', 'Release', '-nologo', '-o', $bakOut) -WorkingDirectory $cloneDir -Quiet
[IO.File]::WriteAllText((Join-Path $outDir 'dotnet-publish-backup.log'), $r.StdOut + $r.StdErr, (New-Object Text.UTF8Encoding($false))); Assert-Exit $r 'publish MSA.Backup'
Write-MsaLog -Level PASS -Message "Đã publish $webOut và $bakOut"

Write-MsaLog -Level STEP -Message '5. Kiểm tĩnh gói, publish-manifest, nén'
$r = Invoke-MsaProcess -FilePath powershell.exe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Test-MsaPublishPackage.ps1'), '-PackagePath', $webOut, '-BackupPackagePath', $bakOut)
[IO.File]::WriteAllText((Join-Path $outDir 'package-check.log'), $r.StdOut, (New-Object Text.UTF8Encoding($false)))
Assert-Exit $r 'Kiểm tĩnh gói'
$lines = foreach ($root in @($webOut, $bakOut)) {
    $prefix = Split-Path -Leaf $root
    Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName | ForEach-Object {
        '{0} {1}' -f ($prefix + $_.FullName.Substring($root.Length)), (Get-MsaSha256 $_.FullName)
    }
}
$pm = Join-Path $outDir 'publish-manifest.txt'
[IO.File]::WriteAllText($pm, (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding($false)))
$info.PublishFiles = @($lines).Count
$info.PublishManifestSha256 = Get-MsaSha256 $pm
$infoPath = Join-Path $outDir 'release-info.txt'
[IO.File]::WriteAllText($infoPath, (($info.GetEnumerator() | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value }) -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding($false)))
Copy-Item -LiteralPath $infoPath -Destination (Join-Path $webOut 'release-info.txt')
$zip = Join-Path $OutputRoot "MSA-$Version.zip"
if (Test-Path -LiteralPath $zip) { throw "Đã có $zip" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($outDir, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$zipHash = Get-MsaSha256 $zip
[IO.File]::WriteAllText("$zip.sha256", "$zipHash  MSA-$Version.zip`r`n", (New-Object Text.UTF8Encoding($false)))
Write-MsaLog -Level PASS -Message ("Gói {0} ({1:N0} B) SHA-256 {2}; publish-manifest {3} tệp SHA-256 {4}" -f $zip, (Get-Item -LiteralPath $zip).Length, $zipHash, $info.PublishFiles, $info.PublishManifestSha256)
Write-MsaLog -Level INFO -Message 'Ghi tag release/<yyyy.MM.dd>-<n> trên commit này sau khi Project Owner duyệt phát hành (ADR-001, ADR-004 §4.8).'
