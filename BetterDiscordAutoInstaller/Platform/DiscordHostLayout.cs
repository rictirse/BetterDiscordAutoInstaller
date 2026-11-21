using System.Text.Json;

namespace BetterDiscordAutoInstaller.Platform;

/// <summary>
/// Discord 安裝目錄結構的純邏輯：
///   - Windows（Squirrel / 新版 updater）：&lt;安裝目錄&gt;\app-x.x.x（更新中的 ".app-x.x.x.installing" 不算）
///   - app-x.x.x\modules\discord_desktop_core-N\discord_desktop_core
///   - macOS：.app bundle 的 build_info.json，以及 ~/Library/Application Support/&lt;userData&gt;/app-x.x.x/modules
/// 只做路徑與檔案系統查詢，不呼叫任何平台專屬 API，所以不標 SupportedOSPlatform（測試可在任何平台執行）。
/// Windows 的部分是從 WindowsPlatformService 原封不動搬過來的，行為不變。
/// </summary>
internal static class DiscordHostLayout
{
    internal static Version? ParseAppFolderVersion(string folderName)
    {
        var versionPart = folderName.StartsWith("app-", StringComparison.OrdinalIgnoreCase) ? folderName[4..] : folderName;
        return Version.TryParse(versionPart, out var version) ? version : null;
    }

    internal static string GetLatestInstalledDiscordFolder(string parentPath)
    {
        if (!Directory.Exists(parentPath))
            throw new DirectoryNotFoundException($"Discord path not found: {parentPath}");

        // 只會比對 "app-*"，不會抓到更新中的 ".app-x.x.x.installing"
        var appDirs = Directory.GetDirectories(parentPath, "app-*")
                               .Select(Path.GetFileName)
                               .OfType<string>()
                               .ToList();

        if (appDirs.Count == 0)
            throw new DirectoryNotFoundException($"No 'app-*' folder found in: {parentPath}");

        // 依版本號排序；字串排序會讓 app-1.0.10000 排在 app-1.0.9999 前面
        return appDirs
            .OrderBy(name => ParseAppFolderVersion(name) ?? new Version(0, 0))
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Last();
    }

    /// <summary>
    /// 取得 discord_desktop_core 模組資料夾；有多個版本時取編號最大的（Discord 載入的那一個）
    /// </summary>
    internal static string? FindDesktopCoreDir(string hostPath)
    {
        var modulesPath = Path.Combine(hostPath, "modules");
        if (!Directory.Exists(modulesPath)) return null;

        const string prefix = "discord_desktop_core-";
        var latest = Directory.GetDirectories(modulesPath, prefix + "*")
            .Select(dir => (Dir: dir, Num: int.TryParse(Path.GetFileName(dir)[prefix.Length..], out var n) ? n : -1))
            .OrderBy(x => x.Num)
            .LastOrDefault();

        return latest.Dir == null ? null : Path.Combine(latest.Dir, "discord_desktop_core");
    }

    /// <summary>
    /// macOS：依 bundle 的 build_info.json 找 discord_desktop_core 模組資料夾。
    /// applicationSupport = ~/Library/Application Support。
    /// 回傳 &lt;applicationSupport&gt;/&lt;userData&gt;/app-&lt;version&gt;/modules/discord_desktop_core-&lt;最大 N&gt;/discord_desktop_core；
    /// 以下情況回傳 null，不丟例外：
    ///   build_info 不存在、無法解析、缺 version 或 releaseChannel、releaseChannel 不認得、
    ///   app-&lt;version&gt; 不存在、找不到模組、模組資料夾裡沒有 index.js 或 core.asar。
    /// </summary>
    internal static string? FindMacDesktopCoreDir(string applicationSupport, string bundlePath)
    {
        try
        {
            var (version, releaseChannel) = ReadBuildInfo(bundlePath);
            if (string.IsNullOrEmpty(version) || releaseChannel == null) return null;

            // app-<version> 必須是單一資料夾名稱，不能藉由路徑分隔字元跑到別的地方
            if (version.IndexOfAny(['/', '\\']) >= 0) return null;

            string? userData = GetMacUserDataFolderName(releaseChannel);
            if (userData == null) return null;

            // 用 bundle 目前的版本，不取最新的 app-*：Discord 更新時新版的 app-* 會先下載好，
            // 等下一次啟動才切換（/Applications 的 bundle 也是那時才變成新版），在那之前載入的是這個版本的模組
            var appDir = Path.Combine(applicationSupport, userData, "app-" + version);
            if (!Directory.Exists(appDir)) return null;

            var coreDir = FindDesktopCoreDir(appDir);
            if (coreDir == null) return null;

            // 沒有 index.js 時不回傳：否則 InjectPatch 會自己生出 Windows（CRLF）的預設檔，與 macOS 原廠（LF）不同
            return File.Exists(Path.Combine(coreDir, "index.js")) && File.Exists(Path.Combine(coreDir, "core.asar"))
                ? coreDir
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// macOS 的 Electron userData 資料夾名稱（~/Library/Application Support 底下）；不認得的 releaseChannel 回傳 null
    /// </summary>
    private static string? GetMacUserDataFolderName(string releaseChannel) => releaseChannel.ToLowerInvariant() switch
    {
        "stable" => "discord",
        "ptb" => "discordptb",
        "canary" => "discordcanary",
        _ => null
    };

    /// <summary>
    /// 讀取 macOS bundle 的 Contents/Resources/build_info.json，例如 {"releaseChannel":"stable","version":"0.0.396"}。
    /// 檔案不存在、無法解析或欄位不是字串時，對應的值為 null
    /// </summary>
    internal static (string? Version, string? ReleaseChannel) ReadBuildInfo(string bundlePath)
    {
        try
        {
            var path = Path.Combine(bundlePath, "Contents", "Resources", "build_info.json");
            if (!File.Exists(path)) return (null, null);

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            string? Get(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            return (Get("version"), Get("releaseChannel"));
        }
        catch
        {
            return (null, null);
        }
    }

    internal static bool IsInsideDirectory(string file, string directory)
    {
        try
        {
            var fullFile = Path.GetFullPath(file);
            var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullFile.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
