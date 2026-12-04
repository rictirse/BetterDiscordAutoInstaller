#!/usr/bin/env bash
# 發布新版（macOS / Linux）：pull → 檢查 → 建置三個平台 → push → 建立 GitHub Release（附 zip 與 release note）。
# Windows 請用 scripts/release.ps1，步驟相同。
#
# 用法：
#   scripts/release.sh --notes <release note 的 Markdown 檔>   正式發布
#   scripts/release.sh --notes <檔> --draft                    建成草稿，到 GitHub 網頁確認後再按發布
#   scripts/release.sh --dry-run                               只檢查與建置 zip，不 push、不發布
#
# 需要：git、.NET 10 SDK、GitHub CLI（gh，先 gh auth login）、zip。
# 版本號由 csproj 產生（1.0.<2026-10-01 起的天數>.<HHmm>），同時當作 release tag。
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

notes="" draft=0 dry_run=0
while [ $# -gt 0 ]; do
  case "$1" in
    --notes) notes="${2:-}"; shift 2 ;;
    --draft) draft=1; shift ;;
    --dry-run) dry_run=1; shift ;;
    -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

die() { echo "[ERROR] $*" >&2; exit 1; }
step() { echo; echo "==> $*"; }

# ── 1. 前置檢查 ──
for cmd in git dotnet zip; do command -v "$cmd" >/dev/null || die "$cmd not found."; done
if [ $dry_run -eq 0 ]; then
  [ -n "$notes" ] || die "Release notes are required: --notes <file.md> (or use --dry-run)."
  [ -f "$notes" ] || die "Release notes file not found: $notes"
  command -v gh >/dev/null || die "GitHub CLI (gh) not found. Install it from https://cli.github.com/"
  gh auth status >/dev/null 2>&1 || die "gh is not logged in. Run: gh auth login"
fi

branch=$(git rev-parse --abbrev-ref HEAD)
[ "$branch" = "master" ] || die "Releases are made from master (current branch: $branch)."
[ -z "$(git status --porcelain)" ] || die "Working tree has uncommitted changes. Commit or stash them first."

# ── 2. 拉最新（自己還沒推的 commit 會 rebase 到最新的 master 上；衝突時停下來，不強制） ──
step "Pulling origin/master"
git pull --rebase origin master || die "git pull failed. Resolve it manually, then run this script again."

# ── 3. 建置、測試、格式檢查（同 scripts/verify.sh） ──
step "Build, test and format check"
mkdir -p artifacts
if ! bash scripts/verify.sh > artifacts/verify.log 2>&1; then
  tail -n 30 artifacts/verify.log
  die "scripts/verify.sh failed (full log: artifacts/verify.log). Nothing was pushed or released."
fi
tail -n 3 artifacts/verify.log

# ── 4. 版本號：只算一次，三個平台用同一個 ──
version=$(dotnet msbuild BetterDiscordAutoInstaller/BetterDiscordAutoInstaller.csproj -getProperty:AssemblyVersion -p:Configuration=Release | tr -d '[:space:]')
[[ "$version" =~ ^1\.0\.[0-9]+\.[0-9]+$ ]] || die "Unexpected version: '$version'"
tag="$version"
echo "Version: $version"

if [ $dry_run -eq 0 ] && gh release view "$tag" >/dev/null 2>&1; then
  die "Release $tag already exists. Wait a minute and run again (the version includes HHmm)."
fi

# ── 5. 發布三個平台並打包 ──
out="artifacts/release-$version"
rm -rf "$out"; mkdir -p "$out"
assets=()
for rid in win-x64 osx-arm64 osx-x64; do
  step "Publishing $rid"
  dotnet publish BetterDiscordAutoInstaller -c Release -r "$rid" --self-contained \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true -p:DebugType=none \
    -p:AssemblyVersion="$version" -o "$out/$rid" --nologo -v quiet
  zipfile="$out/BetterDiscordAutoInstaller-$version-$rid.zip"
  # zip 會保留 macOS / Linux 上的執行權限
  (cd "$out/$rid" && zip -q -X "../$(basename "$zipfile")" *)
  assets+=("$zipfile")
  echo "  $zipfile"
done

if [ $dry_run -eq 1 ]; then
  step "Dry run finished. Zips are in $out (nothing was pushed or released)."
  exit 0
fi

# ── 6. 推送（被拒絕就停下來，絕不 --force） ──
step "Pushing master"
git push origin master || die "git push was rejected. Pull again and re-run; never force-push."
commit=$(git rev-parse HEAD)

# ── 7. 建立 GitHub Release（tag 由 gh 建在剛推上去的 commit） ──
step "Creating GitHub release $tag"
args=(release create "$tag" "${assets[@]}" --target "$commit" --title "v$version" --notes-file "$notes")
[ $draft -eq 1 ] && args+=(--draft)
gh "${args[@]}"

step "Done: v$version"
gh release view "$tag" --json url --jq .url
