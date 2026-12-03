namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// Manager 直接启动时 Steam Overlay 不会注入；愿望单按钮需要回退到系统浏览器。
/// </summary>
public sealed class WishlistOverlayFallbackContractTests
{
    [Fact]
    public void Patch_TargetsTheWishlistMethodAndFallsBackToTheBrowser()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "WishlistOverlayFallbackPatch.cs"));

        Assert.Contains("URLController", source);
        Assert.Contains("OpenSteamWishListByOverlay", source);
        Assert.Contains("Protocol.EnabledEnvironmentVariable", source);
        Assert.Contains("Application.OpenURL", source);
        Assert.Contains("steamWishListUrl", source);
        Assert.Contains("return false", source);
    }

    [Fact]
    public void RuntimeSession_InstallsTheFallback()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "AutoPlayerRuntimeSession.cs"));

        Assert.Contains("WishlistOverlayFallbackPatch.TryInstall(_harmony, _logger.LogInfo)", source);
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
