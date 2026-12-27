# Sinh source-manifest.txt (định dạng "đường_dẫn_tương_đối SHA256", CRLF, UTF-8 không BOM, sắp xếp theo Sort-Object của PowerShell).
# Thuật toán giữ nguyên bản DEV-FIX-027A (Report_progress\TASK-027\DEV-FIX-027A\Test_Evidence\scripts\make-manifest.ps1),
# đưa vào repo theo ADR-001 §4.1 (TASK-028).
#
# -Scope TASK-049 (mặc định, dùng từ TASK-049; ADR-004 §4.10 phương án M2): phạm vi TASK-037 + mọi tệp dưới scripts\
#   + mọi *.json dưới tests\ và tools\ + mọi tệp (mọi đuôi) dưới thư mục Fixtures\ bất kỳ trong tests\
#   + .gitattributes, .gitignore, global.json ở gốc repo (nếu có). Liệt kê thư mục bằng -Force (gồm cả tệp có thuộc tính ẩn).
#   Cùng thuật toán, định dạng dòng và cách sắp xếp với TASK-037; một commit có thể sinh cả hai phạm vi để nối chuỗi baseline cũ.
# -Scope TASK-037 (dùng từ TASK-037 tới trước TASK-049): phạm vi TASK-036 + tệp quản lý gói ở gốc repo (Directory.Packages.props,
#   Directory.Build.props nếu có, dotnet-tools.json) + mọi packages.lock.json dưới src\, tests\, tools\ (ADR-006 §4.3).
# -Scope TASK-036 (dùng từ TASK-036 tới trước TASK-037): phạm vi TASK-032 + mọi tệp *.js, *.css dưới src\MSA.Analyzer.Web\wwwroot\js\ và
#   src\MSA.Analyzer.Web\wwwroot\css\ (gồm wwwroot\js\pages\*.js và wwwroot\css\report-preview.css của ADR-005; không gồm wwwroot\lib).
# -Scope TASK-032 (dùng từ TASK-032 tới trước TASK-036): phạm vi DEV-FIX-027A + *.cs, *.csproj, *.md dưới tools\ (công cụ MSA.Backup)
#   + src\MSA.Analyzer.Web\web.config + MSA.StatisticalAnalyzer.slnx.
# -Scope DEV-FIX-027A (dùng từ DEV-FIX-027A tới TASK-031):
#   *.cs, *.cshtml, *.csproj, *.md, *.csv dưới src/tests/docs (trừ wwwroot\lib) + 2 LICENSE trong wwwroot\lib
#   + appsettings*.json, Properties\launchSettings.json, wwwroot\css\site.css, wwwroot\js\site.js.
# -Scope DEV-FIX-009 (phạm vi cũ, chỉ để sinh lại manifest TASK-025/DEV-FIX-009):
#   *.cs, *.cshtml, *.csproj, *.md, *.csv dưới src/tests/docs (trừ wwwroot\lib) + 2 LICENSE trong wwwroot\lib.
# Luôn loại các thư mục bin, obj, App_Data. Mặc định -Root là thư mục cha của scripts\.
# DEV-FIX-075 (BUG-075): mọi lệnh đọc/băm tệp dùng -LiteralPath (tên có [ ] không bị hiểu là ký tự đại diện). Tên không có ký tự đại diện cho kết quả
#   y hệt bản cũ. Script dừng với mã 1 và không để lại tệp -Out khi không đọc được tệp, khi hash không phải 64 ký tự hex hoặc khi không có tệp nào.
#
# Ví dụ: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\make-manifest.ps1 -Out D:\tmp\source-manifest.txt
param(
  [string]$Root = '',
  [Parameter(Mandatory = $true)][string]$Out,
  [ValidateSet('TASK-049', 'TASK-037', 'TASK-036', 'TASK-032', 'DEV-FIX-027A', 'DEV-FIX-009')][string]$Scope = 'TASK-049'
)
$ErrorActionPreference = "Stop"
try {
if ([string]::IsNullOrEmpty($Root)) { $Root = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..' }
$rootFull = (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\')
$licenses = @('src\MSA.Analyzer.Web\wwwroot\lib\chartjs\LICENSE.md', 'src\MSA.Analyzer.Web\wwwroot\lib\jquery-validation\LICENSE.md')
$extra = @('src\MSA.Analyzer.Web\Properties\launchSettings.json', 'src\MSA.Analyzer.Web\wwwroot\css\site.css', 'src\MSA.Analyzer.Web\wwwroot\js\site.js')
$extended = ($Scope -in @('DEV-FIX-027A', 'TASK-032', 'TASK-036', 'TASK-037', 'TASK-049'))
$task032 = ($Scope -in @('TASK-032', 'TASK-036', 'TASK-037', 'TASK-049'))
$task036 = ($Scope -in @('TASK-036', 'TASK-037', 'TASK-049'))
$task037 = ($Scope -in @('TASK-037', 'TASK-049'))
$task049 = ($Scope -eq 'TASK-049')
$root037 = @('Directory.Packages.props', 'Directory.Build.props', 'dotnet-tools.json')
$root049 = @('.gitattributes', '.gitignore', 'global.json')
$roots = @((Join-Path $rootFull 'src'), (Join-Path $rootFull 'tests'), (Join-Path $rootFull 'docs'))
if ($task032 -and (Test-Path -LiteralPath (Join-Path $rootFull 'tools'))) { $roots += (Join-Path $rootFull 'tools') }
if ($task049 -and (Test-Path -LiteralPath (Join-Path $rootFull 'scripts'))) { $roots += (Join-Path $rootFull 'scripts') }
$extra032 = @('src\MSA.Analyzer.Web\web.config')
# Các phạm vi cũ giữ nguyên lệnh liệt kê (không -Force) để sinh lại đúng byte manifest lịch sử.
$listed = @(if ($task049) { Get-ChildItem -LiteralPath $roots -Recurse -File -Force } else { Get-ChildItem -LiteralPath $roots -Recurse -File })
$files = $listed + @(if ($task032) { Get-Item -LiteralPath (Join-Path $rootFull 'MSA.StatisticalAnalyzer.slnx') }) +
  @(if ($task037) { foreach ($r in $root037) { $p = Join-Path $rootFull $r; if (Test-Path -LiteralPath $p -PathType Leaf) { Get-Item -LiteralPath $p } } }) +
  @(if ($task049) { foreach ($r in $root049) { $p = Join-Path $rootFull $r; if (Test-Path -LiteralPath $p -PathType Leaf) { Get-Item -LiteralPath $p -Force } } }) |
  ForEach-Object { [pscustomobject]@{ File = $_; Rel = $_.FullName.Substring($rootFull.Length + 1) } } |
  Where-Object { $_.Rel -notmatch '\\(bin|obj|App_Data)\\' } |
  Where-Object {
    (($_.File.Extension -in @('.cs', '.cshtml', '.csproj', '.md', '.csv')) -and ($_.Rel -notmatch '\\wwwroot\\lib\\')) -or
    ($_.Rel -in $licenses) -or
    ($extended -and (($_.File.Name -like 'appsettings*.json') -or ($_.Rel -in $extra))) -or
    ($task032 -and (($_.Rel -in $extra032) -or ($_.Rel -eq 'MSA.StatisticalAnalyzer.slnx'))) -or
    ($task036 -and ($_.Rel -match '^src\\MSA\.Analyzer\.Web\\wwwroot\\(js|css)\\.+\.(js|css)$')) -or
    ($task037 -and (($_.Rel -in $root037) -or ($_.Rel -match '^(src|tests|tools)\\.+\\packages\.lock\.json$'))) -or
    ($task049 -and (($_.Rel -in $root049) -or ($_.Rel -match '^scripts\\') -or ($_.Rel -match '^(tests|tools)\\.+\.json$') -or
      ($_.Rel -match '^tests\\(.+\\)?Fixtures\\.+')))
  } | Sort-Object Rel
if (-not $extended) {
  # Manifest DEV-FIX-009 được sắp theo StringComparer.OrdinalIgnoreCase ('_' đứng sau chữ cái).
  # Đã kiểm (TASK-028): cách sắp này sinh lại đúng 74C32FD19E78E925FF7781D5126A406D5F318DD3E9DDBE0B03B427DDCFF7E2DB.
  $byRel = @{}
  foreach ($f in $files) { $byRel[$f.Rel] = $f }
  $keys = [string[]]@($files | ForEach-Object { $_.Rel })
  [Array]::Sort($keys, [StringComparer]::OrdinalIgnoreCase)
  $files = foreach ($k in $keys) { $byRel[$k] }
}
$lines = foreach ($f in $files) {
  $h = (Get-FileHash -LiteralPath $f.File.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
  if ($h -cnotmatch '^[0-9A-F]{64}$') { throw ("Hash SHA-256 không hợp lệ ('{0}') cho tệp {1}" -f $h, $f.Rel) }
  '{0} {1}' -f $f.Rel, $h
}
if (@($lines).Count -eq 0) { throw "Không có tệp nào trong phạm vi $Scope dưới $rootFull" }
[IO.File]::WriteAllText($Out, (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding($false)))
'{0} tệp; SHA-256 manifest = {1}' -f @($lines).Count, (Get-FileHash -LiteralPath $Out -Algorithm SHA256).Hash
} catch {
  # Không để lại manifest dở hoặc manifest cũ có thể bị nhầm là kết quả của lượt này.
  if ($Out -and [IO.File]::Exists($Out)) { [IO.File]::Delete($Out) }
  [Console]::Error.WriteLine(('make-manifest LỖI: {0}. Không sinh manifest (mã 1).' -f $_.Exception.Message))
  exit 1
}
