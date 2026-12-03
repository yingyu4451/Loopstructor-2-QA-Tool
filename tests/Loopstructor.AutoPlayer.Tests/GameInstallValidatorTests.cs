using Loopstructor.AutoPlayer.Manager.Models;
using Loopstructor.AutoPlayer.Manager.Services;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class GameInstallValidatorTests
{
    [Fact]
    public async Task ValidateAsync_NonAsciiGamePathFailsBeforeFileSystemInspection()
    {
        string gameRoot = Path.GetFullPath(@"C:\游戏测试\Skyspine");
        GameInstallValidator validator = new();

        GameInstallValidation result = await validator.ValidateAsync(gameRoot);

        Assert.False(result.IsValid);
        string error = Assert.Single(result.Errors);
        Assert.Contains("非 ASCII", error, StringComparison.Ordinal);
        Assert.Contains("游戏本体本身不受此限制", error, StringComparison.Ordinal);
        Assert.Contains("仅含 ASCII 字符的路径", error, StringComparison.Ordinal);
        Assert.Contains("可包含英文字母、数字和空格", error, StringComparison.Ordinal);
        Assert.Contains(gameRoot, error, StringComparison.Ordinal);
        Assert.DoesNotContain("不存在", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveSteamAppId_PrefersTheSelectedInstallManifest()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorAppIdManifest", Guid.NewGuid().ToString("N"));
        string install = Path.Combine(root, "steamapps", "common", "Loopstructor 2 Demo");
        Directory.CreateDirectory(install);
        string manifest = Path.Combine(root, "steamapps", "appmanifest_3841850.acf");
        File.WriteAllText(manifest, """
            "AppState"
            {
                "appid"        "3841850"
                "name"         "Loopstructor 2: Skyspine Demo"
                "installdir"   "Loopstructor 2 Demo"
            }
            """);

        try
        {
            string appId = GameInstallValidator.ResolveSteamAppId(install, "3841840", out string? warning);

            Assert.Equal(GameInstallValidator.DemoSteamAppId, appId);
            Assert.Contains("不一致", warning ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveSteamAppId_UsesDeclaredStandaloneBuildAppId()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorAppIdStandalone", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            string appId = GameInstallValidator.ResolveSteamAppId(root, GameInstallValidator.PlaytestSteamAppId, out string? warning);

            Assert.Equal(GameInstallValidator.PlaytestSteamAppId, appId);
            Assert.True(string.IsNullOrEmpty(warning));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveSteamAppId_FallsBackToTheFullGameWhenNoMetadataExists()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorAppIdFallback", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            string appId = GameInstallValidator.ResolveSteamAppId(root, null, out string? warning);

            Assert.Equal(GameInstallValidator.FullSteamAppId, appId);
            Assert.Contains("完整版", warning ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
