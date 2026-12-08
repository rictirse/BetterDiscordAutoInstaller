# 發布新版（Windows）：pull → 檢查 → 建置三個平台 → push → 建立 GitHub Release（附 zip 與 release note）。
# macOS / Linux 請用 scripts/release.sh，步驟相同。
#
# 用法（在 PowerShell 執行）：
#   .\scripts\release.ps1 -NotesFile <release note 的 Markdown 檔>   正式發布
#   .\scripts\release.ps1 -NotesFile <檔> -Draft                     建成草稿，到 GitHub 網頁確認後再按發布
#   .\scripts\release.ps1 -DryRun                                    只檢查與建置 zip，不 push、不發布
# 如果出現「已停用指令碼執行」，改用：powershell -ExecutionPolicy Bypass -File .\scripts\release.ps1 ...
#
# 需要：git、.NET 10 SDK、GitHub CLI（gh，先 gh auth login）。
# 版本號由 csproj 產生（1.0.<2026-10-01 起的天數>.<HHmm>），同時當作 release tag。
# 注意：Windows 上做的 zip 不會保留 macOS 的執行權限，Mac 使用者要照 README 執行 chmod +x。
[CmdletBinding()]
param(
    [string]$NotesFile,
    [switch]$Draft,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location (Split-Path -Parent $PSScriptRoot)

function Die([string]$Message) {
    Write-Host "[ERROR] $Message" -ForegroundColor Red
    exit 1
}
function Step([string]$Message) { Write-Host ''; Write-Host "==> $Message" -ForegroundColor Cyan }
# 執行外部指令，失敗時停止（外部指令的失敗不會觸發 $ErrorActionPreference）
function Invoke-Checked([string]$FailMessage, [scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { Die $FailMessage }
}
# 安靜執行外部指令，只回傳是否成功。
# Windows PowerShell 5.1 在 'Stop' 下把外部指令的 stderr 導向時，會變成終止錯誤（NativeCommandError），
# 所以這裡暫時改成 'Continue'
function Test-Native([scriptblock]$Command) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Command *> $null } finally { $ErrorActionPreference = $prev }
    return ($LASTEXITCODE -eq 0)
}

# ── 1. 前置檢查 ──
foreach ($cmd in 'git', 'dotnet') {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Die "$cmd not found." }
}
if (-not $DryRun) {
    if (-not $NotesFile) { Die 'Release notes are required: -NotesFile <file.md> (or use -DryRun).' }
    if (-not (Test-Path -LiteralPath $NotesFile -PathType Leaf)) { Die "Release notes file not found: $NotesFile" }
    $NotesFile = (Resolve-Path -LiteralPath $NotesFile).Path
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Die 'GitHub CLI (gh) not found. Install it with: winget install GitHub.cli' }
    if (-not (Test-Native { gh auth status })) { Die 'gh is not logged in. Run: gh auth login' }
}

$branch = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branch -ne 'master') { Die "Releases are made from master (current branch: $branch)." }
if (git status --porcelain) { Die 'Working tree has uncommitted changes. Commit or stash them first.' }

# ── 2. 拉最新（自己還沒推的 commit 會 rebase 到最新的 master 上；衝突時停下來，不強制） ──
Step 'Pulling origin/master'
Invoke-Checked 'git pull failed. Resolve it manually, then run this script again.' { git pull --rebase origin master }

# ── 3. 建置、測試、格式檢查（同 scripts/verify.sh） ──
Step 'Build, test and format check'
Invoke-Checked 'Build failed. Nothing was pushed or released.' { dotnet build BetterDiscordAutoInstaller.slnx --nologo -clp:NoSummary -warnaserror }
foreach ($proj in Get-ChildItem tests -Recurse -Filter *.csproj | Sort-Object FullName) {
    if ((Get-Content -Raw $proj.FullName) -match '<TargetFrameworks?>[^<]*-windows') { continue }
    Invoke-Checked "Tests failed ($($proj.Name)). Nothing was pushed or released." { dotnet test $proj.FullName --no-build }
}
Invoke-Checked 'Format check failed. Run: dotnet format whitespace BetterDiscordAutoInstaller.slnx' { dotnet format whitespace BetterDiscordAutoInstaller.slnx --verify-no-changes --no-restore }

# ── 4. 版本號：只算一次，三個平台用同一個 ──
$version = (dotnet msbuild BetterDiscordAutoInstaller/BetterDiscordAutoInstaller.csproj -getProperty:AssemblyVersion -p:Configuration=Release | Out-String).Trim()
if ($version -notmatch '^1\.0\.\d+\.\d+$') { Die "Unexpected version: '$version'" }
$tag = $version
Write-Host "Version: $version"

if (-not $DryRun) {
    if (Test-Native { gh release view $tag }) { Die "Release $tag already exists. Wait a minute and run again (the version includes HHmm)." }
}

# ── 5. 發布三個平台並打包 ──
$out = Join-Path 'artifacts' "release-$version"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
$assets = @()
foreach ($rid in 'win-x64', 'osx-arm64', 'osx-x64') {
    Step "Publishing $rid"
    $dir = Join-Path $out $rid
    Invoke-Checked "Publish failed for $rid." {
        dotnet publish BetterDiscordAutoInstaller -c Release -r $rid --self-contained `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:DebugType=none `
            "-p:AssemblyVersion=$version" -o $dir --nologo -v quiet
    }
    $zip = Join-Path $out "BetterDiscordAutoInstaller-$version-$rid.zip"
    Compress-Archive -Path (Join-Path $dir '*') -DestinationPath $zip -Force
    $assets += (Resolve-Path $zip).Path
    Write-Host "  $zip"
}

if ($DryRun) {
    Step "Dry run finished. Zips are in $out (nothing was pushed or released)."
    exit 0
}

# ── 6. 推送（被拒絕就停下來，絕不 --force） ──
Step 'Pushing master'
Invoke-Checked 'git push was rejected. Pull again and re-run; never force-push.' { git push origin master }
$commit = (git rev-parse HEAD).Trim()

# ── 7. 建立 GitHub Release（tag 由 gh 建在剛推上去的 commit） ──
Step "Creating GitHub release $tag"
$ghArgs = @('release', 'create', $tag) + $assets + @('--target', $commit, '--title', "v$version", '--notes-file', $NotesFile)
if ($Draft) { $ghArgs += '--draft' }
Invoke-Checked 'gh release create failed. The commit is already pushed; fix the problem and create the release on GitHub.' { gh @ghArgs }

Step "Done: v$version"
gh release view $tag --json url --jq .url
