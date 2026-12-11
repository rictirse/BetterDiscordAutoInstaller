using System.Globalization;
using BetterDiscordAutoInstaller.Utils;

namespace BetterDiscordAutoInstaller.Tests;

/// <summary>
/// UpdaterLog.Analyze：回傳 null = 閒置，非 null = 忙碌（字串是原因）。
/// log 的時間戳帶時區，Analyze 會轉成本地時間比較；測試的 processStart / now 一律從帶時區的 DateTimeOffset 轉 .LocalDateTime，
/// 所以不論跑測試的機器在哪個時區（CI 的 UTC、開發機的 +08:00）結果都一樣。
/// </summary>
public sealed class UpdaterLogTests
{
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.ffffff zzz";

    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UpdaterLog");

    // processStart = null、now = 最後一行的時間 + 10 秒
    private static readonly Dictionary<string, string?> ExpectedWithoutProcessStart = new()
    {
        ["idle-up-to-date.log"] = null,
        ["busy-host-download.log"] = "checking / installing updates",
        ["busy-module-install.log"] = "installing modules",
        ["idle-after-failure.log"] = null,
        ["multi-session.log"] = null, // 第一個 session 停在 "Starting update to latest."，只看最後一個 session 才會是閒置
    };

    public static TheoryData<string> FixtureFiles => [.. ExpectedWithoutProcessStart.Keys];

    private static string ReadFixture(string fileName) => File.ReadAllText(Path.Combine(FixtureDir, fileName));

    /// <summary>檔案最後一行的時間戳（本地時間）</summary>
    private static DateTime LastLineTimestamp(string log)
    {
        var lastLine = log.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1];
        var stamp = lastLine[1..lastLine.IndexOf(']')];
        return DateTimeOffset.ParseExact(stamp, TimestampFormat, CultureInfo.InvariantCulture).LocalDateTime;
    }

    // ── fixture ──

    [Fact]
    public void EveryFixtureFileHasAnExpectation()
    {
        var files = Directory.GetFiles(FixtureDir, "*.log").Select(Path.GetFileName).Order(StringComparer.Ordinal);

        Assert.Equal(ExpectedWithoutProcessStart.Keys.Order(StringComparer.Ordinal), files);
    }

    [Theory]
    [MemberData(nameof(FixtureFiles))]
    public void Analyze_Fixture_WithoutProcessStart(string fileName)
    {
        var log = ReadFixture(fileName);
        var now = LastLineTimestamp(log).AddSeconds(10);

        Assert.Equal(ExpectedWithoutProcessStart[fileName], UpdaterLog.Analyze(log, processStart: null, now));
    }

    [Fact]
    public void Analyze_Fixture_NewProcessHasNotWrittenLogYet_ReturnsStartingUp()
    {
        var log = ReadFixture("idle-up-to-date.log");
        var processStart = new DateTimeOffset(2026, 1, 1, 19, 45, 38, TimeSpan.FromHours(8)).LocalDateTime.AddSeconds(60);
        var now = processStart.AddSeconds(5);

        Assert.Equal("starting up", UpdaterLog.Analyze(log, processStart, now));
    }

    // ── inline 邊界 ──

    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 17, 23, 9, 832, TimeSpan.FromHours(8));

    /// <summary>格式同 Discord updater：[2026-01-01 17:23:09.832000 +08:00] INFO [updater]: ...</summary>
    private static string Line(int secondsAfterBase, string text) =>
        $"[{BaseTime.AddSeconds(secondsAfterBase).ToString(TimestampFormat, CultureInfo.InvariantCulture)}] {text}\n";

    private static DateTime Local(int secondsAfterBase) => BaseTime.AddSeconds(secondsAfterBase).LocalDateTime;

    private const string LoggingInitialized = "INFO [updater]: Logging initialized";
    private const string UpdateStart = "INFO [updater_client::install]: Starting update to latest.";
    private const string UpdateComplete = "INFO [updater_client::install]: Update to latest complete.";
    private const string UpdateFailed = "ERROR [updater_client]: Failed 26: TaskFailed(HostInstall(NotFound))";

    private static string ModuleRequested(string module) => $"INFO [updater_client::install]: Requesting installation of module {module}.";
    private static string ModuleDone(string module) => $"INFO [updater_client::install]: Install of module {module} finished successfully.";
    private static string ModuleFailed(string module) => $"ERROR [updater_client]: Failed 9: TaskFailed(ModuleInstall({module}))";

    [Fact]
    public void Analyze_EmptyLog_ReturnsNull()
    {
        Assert.Null(UpdaterLog.Analyze("", processStart: null, Local(0)));
    }

    [Fact]
    public void Analyze_WithoutLoggingInitialized_AnalyzesWholeText()
    {
        var busy = Line(0, UpdateStart);
        var idle = Line(0, UpdateStart) + Line(2, UpdateComplete);

        Assert.Equal("checking / installing updates", UpdaterLog.Analyze(busy, processStart: null, Local(10)));
        Assert.Null(UpdaterLog.Analyze(idle, processStart: null, Local(10)));
    }

    [Fact]
    public void Analyze_WithoutLoggingInitialized_DoesNotReportStartingUp()
    {
        // 沒有 session 起點可以和 process 啟動時間比較 → 只看內容
        var log = Line(0, UpdateStart) + Line(2, UpdateComplete);
        var processStart = Local(120);

        Assert.Null(UpdaterLog.Analyze(log, processStart, processStart.AddSeconds(5)));
    }

    [Theory]
    [InlineData(UpdateComplete)]
    [InlineData(UpdateFailed)]
    public void Analyze_UpdateStartFollowedByCompleteOrFailure_ReturnsNull(string endLine)
    {
        var log = Line(0, LoggingInitialized) + Line(1, UpdateStart) + Line(5, endLine);

        Assert.Null(UpdaterLog.Analyze(log, processStart: null, Local(15)));
    }

    [Theory]
    [InlineData(UpdateComplete)]
    [InlineData(UpdateFailed)]
    public void Analyze_NewUpdateStartAfterPreviousEnd_ReturnsBusy(string endLine)
    {
        var log = Line(0, LoggingInitialized) + Line(1, UpdateStart) + Line(5, endLine) + Line(30, UpdateStart);

        Assert.Equal("checking / installing updates", UpdaterLog.Analyze(log, processStart: null, Local(40)));
    }

    [Fact]
    public void Analyze_MoreModuleRequestsThanFinished_ReturnsInstallingModules()
    {
        var log = Line(0, LoggingInitialized)
            + Line(1, ModuleRequested("discord_media"))
            + Line(1, ModuleRequested("discord_krisp"))
            + Line(1, ModuleRequested("discord_voice"))
            + Line(2, ModuleDone("discord_media"))
            + Line(3, ModuleFailed("discord_krisp"));

        Assert.Equal("installing modules", UpdaterLog.Analyze(log, processStart: null, Local(15)));
    }

    [Fact]
    public void Analyze_AllModuleRequestsFinishedOrFailed_ReturnsNull()
    {
        var log = Line(0, LoggingInitialized)
            + Line(1, ModuleRequested("discord_media"))
            + Line(1, ModuleRequested("discord_krisp"))
            + Line(2, ModuleDone("discord_media"))
            + Line(3, ModuleFailed("discord_krisp"));

        Assert.Null(UpdaterLog.Analyze(log, processStart: null, Local(15)));
    }

    [Fact]
    public void Analyze_OnlyLastSessionCounts()
    {
        var log = Line(0, LoggingInitialized)
            + Line(1, UpdateStart)
            + Line(1, ModuleRequested("discord_media"))
            + Line(600, LoggingInitialized)
            + Line(601, UpdateStart)
            + Line(605, UpdateComplete);

        Assert.Null(UpdaterLog.Analyze(log, processStart: null, Local(615)));
    }

    [Fact]
    public void Analyze_SessionStartedNearProcessStart_IsNotStartingUp()
    {
        // 這次啟動的 updater 已經寫了 log（session 起點在 process 啟動前 15 秒內）
        var log = Line(0, LoggingInitialized) + Line(1, UpdateStart) + Line(5, UpdateComplete);
        var processStart = Local(10);

        Assert.Null(UpdaterLog.Analyze(log, processStart, processStart.AddSeconds(5)));
    }

    [Fact]
    public void Analyze_ProcessRunningForMoreThanTwoMinutes_IsNotStartingUp()
    {
        var log = Line(0, LoggingInitialized) + Line(1, UpdateStart) + Line(5, UpdateComplete);
        var processStart = Local(600);

        Assert.Null(UpdaterLog.Analyze(log, processStart, processStart.AddMinutes(3)));
    }

    // ── GetLastUpdateCheck ──

    private const string UpdateOptionalFalse = "INFO [updater_client::install]: update_optional: false";
    private const string UpdateOptionalTrue = "INFO [updater_client::install]: update_optional: true";
    private const string AllowOptional = "INFO [updater_client::install]: allow_optional_updates: false, manifest required_update state: Some(true)";
    private const string AlreadyUpToDate = "INFO [updater_client::install]: Already up to date. Nothing to do.";
    private const string DeterminedOptional = "INFO [updater_client::install]: determined update is optional";
    private const string NeedsHost = "INFO [updater_client::install]: needs_host, None manifest HostUpdatePackage { host_version: HostVersionTriple(1, 0, 9271), ... }";
    private const string HostToBeInstalled = "INFO [updater_client::install]: Host to be installed: HostTaskIdentifier { ... }";
    private const string ModuleToBeInstalled = "INFO [updater_client::install]: Module to be installed: ModuleTaskIdentifier { ... }";

    /// <summary>沒有新版的一次檢查（格式同 Windows 實機）</summary>
    private static string UpToDateCheck(int secondsAfterBase) =>
        Line(secondsAfterBase, UpdateStart)
        + Line(secondsAfterBase, UpdateOptionalFalse)
        + Line(secondsAfterBase, AllowOptional)
        + Line(secondsAfterBase, AlreadyUpToDate)
        + Line(secondsAfterBase, UpdateComplete);

    /// <summary>有新版的一次檢查（host 更新）</summary>
    private static string UpdateAvailableCheck(int secondsAfterBase) =>
        Line(secondsAfterBase, UpdateStart)
        + Line(secondsAfterBase, NeedsHost)
        + Line(secondsAfterBase, HostToBeInstalled);

    [Fact]
    public void GetLastUpdateCheck_AlreadyUpToDate_ReturnsUpToDateWithStartTime()
    {
        var log = Line(0, LoggingInitialized) + UpToDateCheck(10);

        Assert.Equal((UpdateCheckResult.UpToDate, Local(10)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_HostUpdate_ReturnsUpdateAvailable()
    {
        var log = Line(0, LoggingInitialized) + UpdateAvailableCheck(10);

        Assert.Equal((UpdateCheckResult.UpdateAvailable, Local(10)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Theory]
    [InlineData(NeedsHost)]
    [InlineData(HostToBeInstalled)]
    [InlineData(ModuleToBeInstalled)]
    public void GetLastUpdateCheck_EachUpdateAvailableMarker_ReturnsUpdateAvailable(string resultLine)
    {
        var log = Line(0, UpdateStart) + Line(1, resultLine);

        Assert.Equal((UpdateCheckResult.UpdateAvailable, Local(0)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_UpdateAvailableThenFailed_ReturnsUpdateAvailable()
    {
        var log = UpdateAvailableCheck(0) + Line(30, UpdateFailed);

        Assert.Equal((UpdateCheckResult.UpdateAvailable, Local(0)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_OptionalUpdate_ReturnsUnknown()
    {
        var log = Line(0, UpdateStart) + Line(1, UpdateOptionalTrue) + Line(1, DeterminedOptional);

        Assert.Equal((UpdateCheckResult.Unknown, Local(0)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_EarlierUpdateAvailableLastUpToDate_UsesLastCheck()
    {
        var log = Line(0, LoggingInitialized) + UpdateAvailableCheck(10) + Line(40, UpdateFailed) + UpToDateCheck(3610);

        Assert.Equal((UpdateCheckResult.UpToDate, Local(3610)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_EarlierUpToDateLastUpdateAvailable_UsesLastCheck()
    {
        var log = Line(0, LoggingInitialized) + UpToDateCheck(10) + UpdateAvailableCheck(3610);

        Assert.Equal((UpdateCheckResult.UpdateAvailable, Local(3610)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_LastCheckNotFinished_ReturnsUnknownWithStartTime()
    {
        // 前一次是已是最新，但最後一次才剛開始、還沒有結果行 → 不能沿用前一次的結果
        var log = UpToDateCheck(0) + Line(3600, UpdateStart);

        Assert.Equal((UpdateCheckResult.Unknown, Local(3600)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_LastCheckInPreviousSession_StillReturnsIt()
    {
        // 不限定本次啟動：新 session 還沒開始檢查時，回傳前一個 session 最後一次的檢查
        var log = Line(0, LoggingInitialized) + UpToDateCheck(10) + Line(7200, LoggingInitialized);

        Assert.Equal((UpdateCheckResult.UpToDate, Local(10)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_BothUpToDateAndUpdateAvailableLines_PrefersUpdateAvailable()
    {
        // 理論上不會同時出現；出現時維持原本主導更新的行為
        var log = Line(0, UpdateStart) + Line(1, AlreadyUpToDate) + Line(2, ModuleToBeInstalled);

        Assert.Equal((UpdateCheckResult.UpdateAvailable, Local(0)), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Fact]
    public void GetLastUpdateCheck_NoUpdateStart_ReturnsUnknownWithoutTime()
    {
        var log = Line(0, LoggingInitialized) + Line(1, AlreadyUpToDate) + Line(2, UpdateComplete);

        Assert.Equal((UpdateCheckResult.Unknown, (DateTime?)null), UpdaterLog.GetLastUpdateCheck(log));
        Assert.Equal((UpdateCheckResult.Unknown, (DateTime?)null), UpdaterLog.GetLastUpdateCheck(""));
    }

    [Fact]
    public void GetLastUpdateCheck_UnparsableTimestamp_ReturnsUnknownWithoutTime()
    {
        var log = $"[not a timestamp] {UpdateStart}\n" + Line(1, AlreadyUpToDate) + Line(1, UpdateComplete);

        Assert.Equal((UpdateCheckResult.Unknown, (DateTime?)null), UpdaterLog.GetLastUpdateCheck(log));
    }

    [Theory]
    [InlineData("+08:00", 8)]
    [InlineData("-05:00", -5)] // 開發機在 +08:00 時，+08:00 的案例看不出有沒有轉換，多一個不同時區的
    public void GetLastUpdateCheck_ConvertsTimestampToLocalTime(string offsetText, int offsetHours)
    {
        var log = $"[2026-12-04 01:42:52.990000 {offsetText}] {UpdateStart}\n"
            + $"[2026-12-04 01:42:53.143805 {offsetText}] {AlreadyUpToDate}\n";
        var expected = new DateTimeOffset(2026, 12, 4, 1, 42, 52, 990, TimeSpan.FromHours(offsetHours));

        var (result, checkedAt) = UpdaterLog.GetLastUpdateCheck(log);

        Assert.Equal(UpdateCheckResult.UpToDate, result);
        Assert.NotNull(checkedAt);
        Assert.Equal(expected.LocalDateTime, checkedAt.Value);
        Assert.Equal(DateTimeKind.Local, checkedAt.Value.Kind);
        Assert.Equal(expected.UtcDateTime, checkedAt.Value.ToUniversalTime());
    }

    [Fact]
    public void GetLastUpdateCheck_WindowsLineEndings_Works()
    {
        var log = UpToDateCheck(0).Replace("\n", "\r\n") + UpToDateCheck(3600).Replace("\n", "\r\n");

        Assert.Equal((UpdateCheckResult.UpToDate, Local(3600)), UpdaterLog.GetLastUpdateCheck(log));
    }

    // ── IsHostDownloadInProgress ──

    private const string HostCleanup = "INFO [updater_client::install]: Cleaning up module at path: \"C:\\\\Users\\\\<user>\\\\AppData\\\\Local\\\\Discord\\\\.app-1.0.9273.installing\\\\modules\\\\discord_media-1\"";

    /// <summary>host 更新失敗那次（Starting → needs_host → ... → ERROR Failed）</summary>
    private static string FailedHostUpdate(int secondsAfterBase) =>
        Line(secondsAfterBase, UpdateStart)
        + Line(secondsAfterBase, NeedsHost)
        + Line(secondsAfterBase, HostToBeInstalled)
        + Line(secondsAfterBase + 7, HostCleanup)
        + Line(secondsAfterBase + 7, UpdateFailed);

    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    [Fact]
    public void IsHostDownloadInProgress_FailedUpdateAndStaleInstalling_ReturnsFalse()
    {
        Assert.False(UpdaterLog.IsHostDownloadInProgress(FailedHostUpdate(0), Now - TenMinutes, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_UnfinishedDownloadAndStaleInstalling_ReturnsTrue()
    {
        Assert.True(UpdaterLog.IsHostDownloadInProgress(UpdateAvailableCheck(0), Now - TenMinutes, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_CompletedAndStaleInstalling_ReturnsFalse()
    {
        var log = UpdateAvailableCheck(0) + Line(30, UpdateComplete);

        Assert.False(UpdaterLog.IsHostDownloadInProgress(log, Now - TenMinutes, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_FailedButInstallingWrittenRecently_ReturnsTrue()
    {
        Assert.True(UpdaterLog.IsHostDownloadInProgress(FailedHostUpdate(0), Now.AddSeconds(-30), Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_FailedAndNoInstallingWriteTime_ReturnsFalse()
    {
        Assert.False(UpdaterLog.IsHostDownloadInProgress(FailedHostUpdate(0), null, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_NoLogAndNoWriteTime_ReturnsTrue()
    {
        Assert.True(UpdaterLog.IsHostDownloadInProgress(null, null, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_LogWithoutUpdateStart_ReturnsFalse()
    {
        var log = Line(0, LoggingInitialized) + Line(1, AlreadyUpToDate);

        Assert.False(UpdaterLog.IsHostDownloadInProgress(log, Now - TenMinutes, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_OnlyLastCheckCounts()
    {
        var unfinishedThenFailed = UpdateAvailableCheck(0) + FailedHostUpdate(600);
        var failedThenUnfinished = FailedHostUpdate(0) + UpdateAvailableCheck(600);

        Assert.False(UpdaterLog.IsHostDownloadInProgress(unfinishedThenFailed, Now - TenMinutes, Now));
        Assert.True(UpdaterLog.IsHostDownloadInProgress(failedThenUnfinished, Now - TenMinutes, Now));
    }

    [Fact]
    public void IsHostDownloadInProgress_ActiveWindowBoundaryAndFutureWrite()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), UpdaterLog.InstallingActiveWindow);
        var log = FailedHostUpdate(0);

        Assert.True(UpdaterLog.IsHostDownloadInProgress(log, Now.AddMinutes(-2), Now));
        Assert.False(UpdaterLog.IsHostDownloadInProgress(log, Now.AddMinutes(-2).AddTicks(-1), Now));
        Assert.True(UpdaterLog.IsHostDownloadInProgress(log, Now.AddMinutes(1), Now));
    }

    // ── ShouldDeferToUpdater ──
    // 邊界：剛好 2 小時前仍算「最近」（含邊界），多 1 tick 就不算；未來方向剛好 5 分鐘也算，多 1 tick 就不算。

    private static readonly DateTime Now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8)).LocalDateTime;

    [Fact]
    public void ShouldDeferToUpdater_UpToDate30MinutesAgo_ReturnsTrue()
    {
        Assert.True(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddMinutes(-30), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_UpToDate3HoursAgo_ReturnsFalse()
    {
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddHours(-3), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_UpToDateWithoutTime_ReturnsFalse()
    {
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, null, Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_UpdateAvailable5MinutesAgo_ReturnsFalse()
    {
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpdateAvailable, Now.AddMinutes(-5), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_Unknown_ReturnsFalse()
    {
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.Unknown, Now.AddMinutes(-5), Now));
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.Unknown, null, Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_UpToDate10MinutesInFuture_ReturnsFalse()
    {
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddMinutes(10), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_UpToDateSlightlyInFuture_ReturnsTrue()
    {
        Assert.True(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddMinutes(3), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_ExactlyTwoHoursAgo_IsInclusive()
    {
        Assert.Equal(TimeSpan.FromHours(2), UpdaterLog.RecentUpdaterCheckWindow);

        Assert.True(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddHours(-2), Now));
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddHours(-2).AddTicks(-1), Now));
    }

    [Fact]
    public void ShouldDeferToUpdater_ExactlyFiveMinutesInFuture_IsInclusive()
    {
        Assert.True(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddMinutes(5), Now));
        Assert.False(UpdaterLog.ShouldDeferToUpdater(UpdateCheckResult.UpToDate, Now.AddMinutes(5).AddTicks(1), Now));
    }
}
