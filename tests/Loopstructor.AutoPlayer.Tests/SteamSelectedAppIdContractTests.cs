namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 游戏内 SteamManager 的 AppID 必须跟随所选 Steam 安装，否则 Demo 会被
/// RestartAppIfNecessary 换成完整版，Steam Overlay 和愿望单等能力随之丢失。
/// </summary>
public sealed class SteamSelectedAppIdContractTests
{
    [Fact]
    public void Patch_OverridesSteamManagerAppIdBeforeInitialization()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "SteamSelectedAppIdPatch.cs"));

        Assert.Contains("SteamManager", source);
        Assert.Contains("EnsureInitialized", source);
        Assert.Contains("SteamAppId", source);
        Assert.Contains("-loopstructor-qa-steam-appid", source);
        Assert.Contains("ref uint appId", source);
    }

    [Fact]
    public void LauncherAndRuntimeSession_WireTheSelectedAppId()
    {
        string root = FindRepositoryRoot();
        string launcher = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Manager", "Services", "GameLauncher.cs"));
        string session = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "AutoPlayerRuntimeSession.cs"));

        Assert.Contains("-loopstructor-qa-steam-appid", launcher);
        Assert.Contains("SteamSelectedAppIdPatch.TryInstall", session);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Loopstructor.AutoPlayer.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
