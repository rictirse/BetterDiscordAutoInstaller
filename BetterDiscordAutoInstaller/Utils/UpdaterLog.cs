using System.Globalization;
using System.Text;

namespace BetterDiscordAutoInstaller.Utils;

/// <summary>Discord updater 某一次「Starting update to latest.」檢查的結果</summary>
internal enum UpdateCheckResult { UpToDate, UpdateAvailable, Unknown }

/// <summary>
/// 解析 Discord 新版 updater（updater.node）的 log。
/// 目前只在 Windows 驗證過 log 內容；macOS 版 log 的實際格式尚未確認，所以 macOS 不使用這裡的 marker。
/// </summary>
public static class UpdaterLog
{
    // Discord 新版 updater 的 log 是「累積」的（約 1MB 才輪替一次），會保留之前好幾次啟動的紀錄，
    // 所以判斷是否正在更新時只能看「本次啟動」那一段（最後一個 "Logging initialized" 之後）。
    private const string LogSessionStartMarker = "Logging initialized";
    private const string UpdateStartMarker = "Starting update to latest.";
    private const string UpdateCompleteMarker = "Update to latest complete.";
    private const string UpdateFailedMarker = "ERROR [updater_client]: Failed";
    private const string ModuleRequestMarker = "Requesting installation of module";
    private const string ModuleDoneMarker = "Install of module";
    private const string ModuleFailedMarker = "TaskFailed(ModuleInstall";

    // 一次檢查的結果行
    private const string AlreadyUpToDateMarker = "Already up to date. Nothing to do.";
    private static readonly string[] UpdateAvailableMarkers = ["needs_host", "Host to be installed", "Module to be installed"];

    /// <summary>
    /// Discord 開著時 updater 每小時檢查一次；最後一次檢查「已是最新」且在這個時間內，才相信它（見 ShouldDeferToUpdater）
    /// </summary>
    internal static readonly TimeSpan RecentUpdaterCheckWindow = TimeSpan.FromHours(2);

    /// <summary>檢查時間比現在晚（時鐘被調整等）時可以容忍的範圍，超過就當作時間不可信</summary>
    internal static readonly TimeSpan UpdaterCheckFutureTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 分析 updater log 的最後一段（本次啟動），判斷 updater 是否還在工作。
    /// </summary>
    internal static string? Analyze(string tail, DateTime? processStart, DateTime now)
    {
        bool recentlyStarted = processStart != null && now - processStart.Value < TimeSpan.FromMinutes(2);
        int sessionIdx = tail.LastIndexOf(LogSessionStartMarker, StringComparison.Ordinal);
        string session = sessionIdx >= 0 ? tail[sessionIdx..] : tail;

        // log 裡最後一次啟動早於目前的 Discord process → 這次啟動的 updater 還沒開始寫 log
        if (recentlyStarted && sessionIdx >= 0 &&
            TryParseLogLineTimestamp(tail, sessionIdx, out var sessionStart) &&
            sessionStart < processStart!.Value - TimeSpan.FromSeconds(15))
        {
            return "starting up";
        }

        int lastStart = session.LastIndexOf(UpdateStartMarker, StringComparison.Ordinal);
        int lastEnd = Math.Max(
            session.LastIndexOf(UpdateCompleteMarker, StringComparison.Ordinal),
            session.LastIndexOf(UpdateFailedMarker, StringComparison.Ordinal));
        if (lastStart > lastEnd) return "checking / installing updates";

        int requested = CountOccurrences(session, ModuleRequestMarker);
        int finished = CountOccurrences(session, ModuleDoneMarker) + CountOccurrences(session, ModuleFailedMarker);
        if (requested > finished) return "installing modules";

        return null;
    }

    /// <summary>
    /// 找 log 裡最後一次 "Starting update to latest." 檢查的結果與時間（該行的時間，轉成本機時間）。
    /// 檢查範圍是從這一行到 log 結尾。不限定本次啟動：Discord 沒開時，最後一次檢查可能在前一次啟動裡，
    /// 新不新由呼叫端用時間判斷。
    ///   - 有要安裝的 host / module（needs_host、Host to be installed、Module to be installed）→ UpdateAvailable
    ///   - 有 "Already up to date. Nothing to do." → UpToDate
    ///   - 其他（可選更新、這次檢查還沒寫完、時間無法解析）→ Unknown
    /// 兩種結果行同時出現（理論上不會）時以 UpdateAvailable 為準，也就是維持原本「主導更新」的行為。
    /// 找不到任何 "Starting update to latest." → (Unknown, null)
    /// </summary>
    internal static (UpdateCheckResult Result, DateTime? CheckedAt) GetLastUpdateCheck(string tail)
    {
        int start = tail.LastIndexOf(UpdateStartMarker, StringComparison.Ordinal);
        if (start < 0) return (UpdateCheckResult.Unknown, null);

        // 時間無法解析就無從判斷這次檢查新不新
        if (!TryParseLogLineTimestamp(tail, start, out var checkedAt)) return (UpdateCheckResult.Unknown, null);

        var check = tail.AsSpan(start);
        foreach (var marker in UpdateAvailableMarkers)
        {
            if (check.Contains(marker, StringComparison.Ordinal)) return (UpdateCheckResult.UpdateAvailable, checkedAt);
        }

        if (check.Contains(AlreadyUpToDateMarker, StringComparison.Ordinal)) return (UpdateCheckResult.UpToDate, checkedAt);

        return (UpdateCheckResult.Unknown, checkedAt);
    }

    /// <summary>
    /// Discord 是分批推送新版的：全域 manifest 已經有新版，但還沒推到這台時，Discord 自己的 updater 會一直回「已是最新」。
    /// 這時本工具主導更新（關閉、還原注入、重開、等 updater）只是白忙一場。
    /// 回傳 true 表示 updater 最近（RecentUpdaterCheckWindow 內，含邊界）才檢查過且結果是已是最新，這次應該相信它。
    /// 檢查時間比 now 晚超過 UpdaterCheckFutureTolerance 時視為時間不可信，回傳 false。
    /// </summary>
    internal static bool ShouldDeferToUpdater(UpdateCheckResult result, DateTime? checkedAt, DateTime now)
    {
        if (result != UpdateCheckResult.UpToDate || checkedAt == null) return false;

        var age = now - checkedAt.Value;
        return age >= -UpdaterCheckFutureTolerance && age <= RecentUpdaterCheckWindow;
    }

    /// <summary>".app-*.installing" 裡最近有寫入的話，視為 Discord 還在下載的時間範圍</summary>
    internal static readonly TimeSpan InstallingActiveWindow = TimeSpan.FromMinutes(2);

    /// <summary>
    /// ".app-*.installing" 存在時，判斷 Discord 是否真的還在下載新版。
    /// 更新失敗時 Discord 會把 .installing 留在原地直到下次重試，不能光憑它存在就一直等。
    ///   - newestWriteInInstalling 在 now 之前 InstallingActiveWindow（含邊界）內 → true（比 now 晚也算 true：時鐘誤差時寧可多等）
    ///   - logTail 為 null（沒有 log 或讀不到）→ true（無從判斷，維持保守的行為）
    ///   - logTail 裡最後一個 "Starting update to latest." 之後沒有結束行（complete / Failed）→ true
    ///   - 其他（含 log 裡完全沒有 Starting）→ false
    /// 不限定本次啟動，看整段 tail 的最後一次檢查。
    /// </summary>
    internal static bool IsHostDownloadInProgress(string? logTail, DateTime? newestWriteInInstalling, DateTime now)
    {
        if (newestWriteInInstalling != null && now - newestWriteInInstalling.Value <= InstallingActiveWindow)
            return true;

        if (logTail == null) return true;

        int lastStart = logTail.LastIndexOf(UpdateStartMarker, StringComparison.Ordinal);
        if (lastStart < 0) return false;

        var afterStart = logTail.AsSpan(lastStart + UpdateStartMarker.Length);
        return !afterStart.Contains(UpdateCompleteMarker, StringComparison.Ordinal)
            && !afterStart.Contains(UpdateFailedMarker, StringComparison.Ordinal);
    }

    public static string ReadTail(string path, int maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 解析 log 行首的時間，例如 "[2026-11-15 13:07:07.832607 +08:00] INFO ..."
    /// </summary>
    private static bool TryParseLogLineTimestamp(string text, int indexInLine, out DateTime localTime)
    {
        localTime = default;
        int lineStart = text.LastIndexOf('\n', Math.Max(0, indexInLine - 1)) + 1;
        if (lineStart >= text.Length || text[lineStart] != '[') return false;
        int close = text.IndexOf(']', lineStart);
        if (close < 0) return false;

        if (DateTimeOffset.TryParseExact(text[(lineStart + 1)..close], "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
        {
            localTime = dto.LocalDateTime;
            return true;
        }
        return false;
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, idx = 0;
        while ((idx = text.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }
}
