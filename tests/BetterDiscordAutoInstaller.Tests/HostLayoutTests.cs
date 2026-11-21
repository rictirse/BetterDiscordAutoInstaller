using BetterDiscordAutoInstaller.Platform;
using BetterDiscordAutoInstaller.Tests.TestSupport;

namespace BetterDiscordAutoInstaller.Tests;

public sealed class HostLayoutTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // ── ParseAppFolderVersion ──

    [Theory]
    [InlineData("app-1.0.9268", "1.0.9268")]
    [InlineData("APP-1.0.9268", "1.0.9268")]
    [InlineData("app-1.0.10000", "1.0.10000")]
    [InlineData("1.0.9268", "1.0.9268")]
    public void ParseAppFolderVersion_ValidName_ReturnsVersion(string folderName, string expected)
    {
        Assert.Equal(Version.Parse(expected), DiscordHostLayout.ParseAppFolderVersion(folderName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("app-")]
    [InlineData("app-abc")]
    [InlineData("Discord")]
    [InlineData("packages")]
    [InlineData(".app-1.0.10001.installing")]
    public void ParseAppFolderVersion_InvalidName_ReturnsNull(string folderName)
    {
        Assert.Null(DiscordHostLayout.ParseAppFolderVersion(folderName));
    }

    // ── GetLatestInstalledDiscordFolder ──

    [Fact]
    public void GetLatestInstalledDiscordFolder_ComparesVersionsNumerically()
    {
        var install = _temp.CreateDirectory("Discord");
        _temp.CreateDirectory("Discord", "app-1.0.9999");
        _temp.CreateDirectory("Discord", "app-1.0.10000");
        _temp.CreateDirectory("Discord", "app-1.0.9268");

        Assert.Equal("app-1.0.10000", DiscordHostLayout.GetLatestInstalledDiscordFolder(install));
    }

    [Fact]
    public void GetLatestInstalledDiscordFolder_IgnoresInstallingFolder()
    {
        var install = _temp.CreateDirectory("Discord");
        _temp.CreateDirectory("Discord", "app-1.0.9999");
        _temp.CreateDirectory("Discord", "app-1.0.10000");
        _temp.CreateDirectory("Discord", ".app-1.0.10001.installing");

        Assert.Equal("app-1.0.10000", DiscordHostLayout.GetLatestInstalledDiscordFolder(install));
    }

    [Fact]
    public void GetLatestInstalledDiscordFolder_WithoutAppFolders_ThrowsDirectoryNotFound()
    {
        var install = _temp.CreateDirectory("Discord");
        _temp.CreateDirectory("Discord", "packages");
        _temp.CreateDirectory("Discord", ".app-1.0.10001.installing");
        File.WriteAllText(_temp.Combine("Discord", "app-1.0.9999"), "not a directory");

        Assert.Throws<DirectoryNotFoundException>(() => DiscordHostLayout.GetLatestInstalledDiscordFolder(install));
    }

    [Fact]
    public void GetLatestInstalledDiscordFolder_MissingDirectory_ThrowsDirectoryNotFound()
    {
        var missing = _temp.Combine("DoesNotExist");

        Assert.Throws<DirectoryNotFoundException>(() => DiscordHostLayout.GetLatestInstalledDiscordFolder(missing));
    }

    // ── FindDesktopCoreDir ──

    [Fact]
    public void FindDesktopCoreDir_PicksHighestModuleNumber()
    {
        var host = _temp.CreateDirectory("Discord", "app-1.0.9268");
        _temp.CreateDirectory("Discord", "app-1.0.9268", "modules", "discord_desktop_core-1", "discord_desktop_core");
        _temp.CreateDirectory("Discord", "app-1.0.9268", "modules", "discord_desktop_core-2", "discord_desktop_core");
        _temp.CreateDirectory("Discord", "app-1.0.9268", "modules", "discord_desktop_core-10", "discord_desktop_core");
        _temp.CreateDirectory("Discord", "app-1.0.9268", "modules", "discord_voice-11", "discord_voice");

        Assert.Equal(
            Path.Combine(host, "modules", "discord_desktop_core-10", "discord_desktop_core"),
            DiscordHostLayout.FindDesktopCoreDir(host));
    }

    [Fact]
    public void FindDesktopCoreDir_WithoutModulesFolder_ReturnsNull()
    {
        var host = _temp.CreateDirectory("Discord", "app-1.0.9268");

        Assert.Null(DiscordHostLayout.FindDesktopCoreDir(host));
    }

    [Fact]
    public void FindDesktopCoreDir_WithoutDesktopCoreModule_ReturnsNull()
    {
        var host = _temp.CreateDirectory("Discord", "app-1.0.9268");
        _temp.CreateDirectory("Discord", "app-1.0.9268", "modules", "discord_voice-1", "discord_voice");

        Assert.Null(DiscordHostLayout.FindDesktopCoreDir(host));
    }

    // ── FindMacDesktopCoreDir（暫存目錄裡的假 bundle 與假 ~/Library/Application Support） ──

    private string AppSupport => _temp.Combine("Application Support");

    private static string BuildInfo(string releaseChannel, string version) =>
        $$"""{"releaseChannel":"{{releaseChannel}}","version":"{{version}}"}""";

    /// <summary>假的 .app bundle：只有 Contents/Resources（buildInfoJson 為 null 時不建立 build_info.json）</summary>
    private string CreateBundle(string? buildInfoJson)
    {
        var resources = _temp.CreateDirectory("Applications", "Discord.app", "Contents", "Resources");
        if (buildInfoJson != null) File.WriteAllText(Path.Combine(resources, "build_info.json"), buildInfoJson);
        return _temp.Combine("Applications", "Discord.app");
    }

    /// <summary>在 &lt;userData&gt;/app-&lt;version&gt;/modules 底下建立 discord_desktop_core-N（內容是假的短字串）</summary>
    private string CreateMacDesktopCore(string userData, string version, int moduleNumber = 1, bool indexJs = true, bool coreAsar = true)
    {
        var coreDir = _temp.CreateDirectory(
            "Application Support", userData, "app-" + version, "modules", $"discord_desktop_core-{moduleNumber}", "discord_desktop_core");
        if (indexJs) File.WriteAllText(Path.Combine(coreDir, "index.js"), "fake index");
        if (coreAsar) File.WriteAllText(Path.Combine(coreDir, "core.asar"), "fake core");
        return coreDir;
    }

    private string MacCoreDirPath(string userData, string version, int moduleNumber) =>
        Path.Combine(AppSupport, userData, "app-" + version, "modules", $"discord_desktop_core-{moduleNumber}", "discord_desktop_core");

    [Fact]
    public void FindMacDesktopCoreDir_UsesBundleVersionNotLatestAppFolder()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.422");
        CreateMacDesktopCore("discord", "0.0.423");
        CreateMacDesktopCore("discord", "0.0.424"); // 已下載好、等下次啟動才切換的新版

        Assert.Equal(
            MacCoreDirPath("discord", "0.0.423", 1),
            DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Theory]
    [InlineData("stable", "discord")]
    [InlineData("ptb", "discordptb")]
    [InlineData("canary", "discordcanary")]
    [InlineData("STABLE", "discord")]
    [InlineData("PTB", "discordptb")]
    [InlineData("Canary", "discordcanary")]
    public void FindMacDesktopCoreDir_MapsReleaseChannelToUserDataFolder(string releaseChannel, string expectedUserData)
    {
        var bundle = CreateBundle(BuildInfo(releaseChannel, "0.0.423"));
        // 三個 edition 都有同版本的模組，必須挑到 releaseChannel 對應的那一個
        CreateMacDesktopCore("discord", "0.0.423");
        CreateMacDesktopCore("discordptb", "0.0.423");
        CreateMacDesktopCore("discordcanary", "0.0.423");

        Assert.Equal(
            MacCoreDirPath(expectedUserData, "0.0.423", 1),
            DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_PicksHighestModuleNumber()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.423", moduleNumber: 1);
        CreateMacDesktopCore("discord", "0.0.423", moduleNumber: 2);

        Assert.Equal(
            MacCoreDirPath("discord", "0.0.423", 2),
            DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithoutBuildInfo_ReturnsNull()
    {
        var bundle = CreateBundle(null);
        CreateMacDesktopCore("discord", "0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithBrokenBuildInfo_ReturnsNull()
    {
        var bundle = CreateBundle("""{"releaseChannel":"stable","version":"0.0.423",""");
        CreateMacDesktopCore("discord", "0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Theory]
    [InlineData("""{"releaseChannel":"stable"}""")]
    [InlineData("""{"releaseChannel":"stable","version":""}""")]
    [InlineData("""{"releaseChannel":"stable","version":423}""")]
    [InlineData("""{"version":"0.0.423"}""")]
    public void FindMacDesktopCoreDir_WithoutVersionOrReleaseChannel_ReturnsNull(string buildInfoJson)
    {
        var bundle = CreateBundle(buildInfoJson);
        CreateMacDesktopCore("discord", "0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithUnknownReleaseChannel_ReturnsNull()
    {
        var bundle = CreateBundle(BuildInfo("development", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithoutAppFolderForBundleVersion_ReturnsNull()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.422");
        CreateMacDesktopCore("discord", "0.0.424");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithoutModules_ReturnsNull()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        _temp.CreateDirectory("Application Support", "discord", "app-0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithoutIndexJs_ReturnsNull()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.423", indexJs: false);

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_WithoutCoreAsar_ReturnsNull()
    {
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423"));
        CreateMacDesktopCore("discord", "0.0.423", coreAsar: false);

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    [Fact]
    public void FindMacDesktopCoreDir_VersionWithPathSeparator_ReturnsNull()
    {
        // 若直接拼路徑，discord/app-0.0.423/../../discordptb/app-0.0.423 會跑到 discordptb 的模組
        var bundle = CreateBundle(BuildInfo("stable", "0.0.423/../../discordptb/app-0.0.423"));
        _temp.CreateDirectory("Application Support", "discord", "app-0.0.423");
        CreateMacDesktopCore("discordptb", "0.0.423");

        Assert.Null(DiscordHostLayout.FindMacDesktopCoreDir(AppSupport, bundle));
    }

    // ── IsInsideDirectory（純路徑比對，不碰檔案系統） ──

    [Fact]
    public void IsInsideDirectory_FileInSubdirectory_ReturnsTrue()
    {
        var discord = _temp.Combine("Discord");

        Assert.True(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord, "Update.exe"), discord));
        Assert.True(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord, "app-1.0.9268", "Discord.exe"), discord));
        Assert.True(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord, "Update.exe"), discord + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void IsInsideDirectory_SiblingWithSamePrefix_ReturnsFalse()
    {
        var discord = _temp.Combine("Discord");
        var discord2 = _temp.Combine("Discord2");

        Assert.False(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord2, "Update.exe"), discord));
    }

    [Fact]
    public void IsInsideDirectory_EscapingWithDotDot_ReturnsFalse()
    {
        var discord = _temp.Combine("Discord");

        Assert.False(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord, "..", "Other", "Update.exe"), discord));
        Assert.False(DiscordHostLayout.IsInsideDirectory(Path.Combine(discord, "app-1.0.9268", "..", "..", "Update.exe"), discord));
    }
}
