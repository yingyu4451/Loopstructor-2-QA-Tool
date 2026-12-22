using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Loopstructor.AutoPlayer.Manager.Services;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class ManagerSettingsStoreTests
{
    [Fact]
    public void Load_LegacyNumericPriorityZeroMeansPreferVehicleRewards()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(settingsPath, "{\"DecisionPriority\":0}");

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(AutomationDecisionPriority.VehicleRewards, settings.DecisionPriority);
            Assert.Equal(0, (int)settings.DecisionPriority);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_LegacySpeedStateDoesNotEnableAutomaticSpeedOverride()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(settingsPath, "{\"SpeedState\":2}");

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Contains("1x", warning);
            Assert.True(settings.OverrideGameSpeed);
            Assert.Equal(0, settings.SpeedState);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_MigratesBlankLegacyUpdateSourceToPublishedRepository()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "GitHubOwner": "",
                  "GitHubRepository": " "
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(ManagerSettings.DefaultGitHubOwner, settings.GitHubOwner);
            Assert.Equal("Loopstructor-2-QA-Tool", settings.GitHubRepository);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_MigratesNullLegacyUpdateSourceToPublishedRepository()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "GitHubOwner": null,
                  "GitHubRepository": null
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(ManagerSettings.DefaultGitHubOwner, settings.GitHubOwner);
            Assert.Equal(ManagerSettings.DefaultGitHubRepository, settings.GitHubRepository);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_TrimsAndPreservesCustomUpdateSource()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "GitHubOwner": " custom-owner ",
                  "GitHubRepository": " custom-repository "
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal("custom-owner", settings.GitHubOwner);
            Assert.Equal("custom-repository", settings.GitHubRepository);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("gui2")]
    [InlineData("Loopstructor-2-AutoPlayer")]
    public void Load_MigratesFormerPublishedRepositoriesWithoutChangingCustomForks(string repository)
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "GitHubOwner": "yingyu4451",
                  "GitHubRepository": "REPOSITORY"
                }
                """.Replace("REPOSITORY", repository, StringComparison.Ordinal));

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(ManagerSettings.DefaultGitHubOwner, settings.GitHubOwner);
            Assert.Equal("Loopstructor-2-QA-Tool", settings.GitHubRepository);

            settings.GitHubOwner = "custom-owner";
            settings.GitHubRepository = repository;
            settings.NormalizeUpdateSource();
            Assert.Equal("custom-owner", settings.GitHubOwner);
            Assert.Equal(repository, settings.GitHubRepository);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_ReplacesBlankUpdateSourceWithPublishedRepository()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            ManagerSettings settings = new()
            {
                GitHubOwner = string.Empty,
                GitHubRepository = string.Empty
            };

            store.Save(settings);
            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(ManagerSettings.DefaultGitHubOwner, reloaded.GitHubOwner);
            Assert.Equal(ManagerSettings.DefaultGitHubRepository, reloaded.GitHubRepository);
            string savedJson = File.ReadAllText(settingsPath);
            Assert.Contains("\"GitHubOwner\": \"yingyu4451\"", savedJson);
            Assert.Contains("\"GitHubRepository\": \"Loopstructor-2-QA-Tool\"", savedJson);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_PreservesStoryAndDecisionSettings()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            ManagerSettings settings = new()
            {
                SkipStory = true,
                DecisionPriority = AutomationDecisionPriority.VehicleRewards
            };

            store.Save(settings);
            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.True(reloaded.SkipStory);
            Assert.Equal(AutomationDecisionPriority.VehicleRewards, reloaded.DecisionPriority);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_PreservesUiScaleCharacterAndRelicPriority()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            ManagerSettings settings = new()
            {
                UiScaleMode = UiScaleMode.Custom,
                CustomUiScalePercent = 135,
                CharacterCfgIndex = 8,
                DecisionPriority = AutomationDecisionPriority.Relics
            };

            store.Save(settings);
            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(UiScaleMode.Custom, reloaded.UiScaleMode);
            Assert.Equal(135, reloaded.CustomUiScalePercent);
            Assert.Equal(8, reloaded.CharacterCfgIndex);
            Assert.Equal(AutomationDecisionPriority.Relics, reloaded.DecisionPriority);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_PreservesSupportedSkinAndMigratesLegacySkin()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            ManagerSettings settings = new() { SkinId = "skyspine" };

            store.Save(settings);
            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal("skyspine", reloaded.SkinId);
            reloaded.SkinId = "signal";
            store.Save(reloaded);
            Assert.Equal("skyspine", store.Load(out _).SkinId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_RoundTripsRewardChestBypass()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            store.Save(new ManagerSettings { RewardChestBypassEnabled = true });

            Assert.True(store.Load(out string warning).RewardChestBypassEnabled);
            Assert.Empty(warning);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("saves")]
    [InlineData("vehicles")]
    [InlineData("events")]
    [InlineData("flowtest")]
    [InlineData("settings")]
    public void Save_PreservesSupportedActiveRoutes(string route)
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            store.Save(new ManagerSettings { ActiveRoute = route });

            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(route, reloaded.ActiveRoute);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_MigratesUnknownActiveRouteToGame()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            store.Save(new ManagerSettings { ActiveRoute = "not-a-route" });

            Assert.Equal("game", store.Load(out _).ActiveRoute);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_NormalizesCatalogPoolModeAndPersistentCheats()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            ManagerSettingsStore store = new(settingsPath);
            ManagerSettings settings = new()
            {
                CatalogPoolMode = "CONFIGURED",
                GameSpeedOverrideEnabled = true,
                GameSpeedValue = 99f,
                PersistentCheats = new List<string>
                {
                    "mapSkipEnabled",
                    "unknown-option",
                    "BASEgodmode",
                    "enemyIdsVisible",
                    "enemyIdsVisible"
                }
            };

            store.Save(settings);
            ManagerSettings reloaded = store.Load(out string warning);

            Assert.Empty(warning);
            Assert.Equal(CheatCatalogPoolModes.Configured, reloaded.CatalogPoolMode);
            Assert.True(reloaded.GameSpeedOverrideEnabled);
            Assert.Equal(20f, reloaded.GameSpeedValue, 3);
            Assert.Equal(
                new[] { "baseGodMode", "mapSkipEnabled", "enemyIdsVisible" },
                reloaded.PersistentCheats);
            reloaded.CatalogPoolMode = "unsupported";
            store.Save(reloaded);
            Assert.Equal(CheatCatalogPoolModes.All, store.Load(out _).CatalogPoolMode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_LegacyStartupUpdatePreference_IsIgnoredAndNotSavedAgain()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(settingsPath, "{\"CheckUpdatesOnStart\":false}");
            ManagerSettingsStore store = new(settingsPath);

            ManagerSettings settings = store.Load(out string warning);
            store.Save(settings);

            Assert.Empty(warning);
            Assert.DoesNotContain("CheckUpdatesOnStart", File.ReadAllText(settingsPath), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RestartGameAfterRestore_DefaultsToTrueAndRoundTripsThroughSavedSettings()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(settingsPath, "{\"RestartGameAfterRestore\":false}");
            ManagerSettingsStore store = new(settingsPath);

            ManagerSettings loaded = store.Load(out string warning);
            store.Save(loaded);

            Assert.Empty(warning);
            Assert.False(loaded.RestartGameAfterRestore);
            Assert.Contains("\"RestartGameAfterRestore\": false", File.ReadAllText(settingsPath), StringComparison.Ordinal);
            Assert.True(new ManagerSettings().RestartGameAfterRestore, "缺省必须保持读档后自动重启，避免旧安装行为变化。");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_InvalidFieldTypeKeepsOtherSettingsAndReportsFieldWarning()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "gameRoot": "C:\\Games\\Loopstructor2",
                  "maximumSaveBackups": 15,
                  "gameSpeedOverrideEnabled": true,
                  "gitHubOwner": "custom-owner",
                  "skipStory": "not-a-boolean"
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.True(File.Exists(settingsPath), "单个字段无效时不应移走设置文件。");
            Assert.Empty(Directory.GetFiles(root, "settings.json.bad-*"));
            Assert.Equal("C:\\Games\\Loopstructor2", settings.GameRoot);
            Assert.Equal(15, settings.MaximumSaveBackups);
            Assert.True(settings.GameSpeedOverrideEnabled);
            Assert.Equal("custom-owner", settings.GitHubOwner);
            Assert.False(settings.SkipStory);
            Assert.Contains("SkipStory", warning, StringComparison.Ordinal);
            Assert.Contains("默认", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("GameRoot", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_InvalidEnumValuesFallBackToDefaultsWhileValidValuesSurvive()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "SkipStory": true,
                  "DecisionPriority": "not-a-priority",
                  "UiScaleMode": 9,
                  "GameMode": "random",
                  "ProfileName": "custom-profile"
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.True(File.Exists(settingsPath));
            Assert.True(settings.SkipStory);
            Assert.Equal(AutomationDecisionPriority.CatapultPoints, settings.DecisionPriority);
            Assert.Equal(UiScaleMode.System, settings.UiScaleMode);
            Assert.Equal(AutomationGameMode.Random, settings.GameMode);
            Assert.Equal("custom-profile", settings.ProfileName);
            Assert.Contains("DecisionPriority", warning, StringComparison.Ordinal);
            Assert.Contains("UiScaleMode", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("GameMode", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_OutOfRangeNumericEnumFallsBackWithoutQuarantine()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "UiScaleMode": 9,
                  "GameMode": 0,
                  "DecisionPriority": 0,
                  "SkipStory": true,
                  "ProfileName": "numeric-enum"
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.True(File.Exists(settingsPath));
            Assert.Equal(UiScaleMode.System, settings.UiScaleMode);
            Assert.Equal(AutomationGameMode.Common, settings.GameMode);
            Assert.Equal(AutomationDecisionPriority.VehicleRewards, settings.DecisionPriority);
            Assert.True(settings.SkipStory);
            Assert.Equal("numeric-enum", settings.ProfileName);
            Assert.Contains("UiScaleMode", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("GameMode", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("DecisionPriority", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_BrokenJsonStillQuarantinesFileAndReturnsDefaults()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(settingsPath, """{"GameRoot": "C:\\Games", "SkipStory": tru""");

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.Equal(string.Empty, settings.GameRoot);
            Assert.False(File.Exists(settingsPath));
            string[] quarantined = Directory.GetFiles(root, "settings.json.bad-*");
            Assert.Single(quarantined);
            Assert.Contains("损坏文件", warning, StringComparison.Ordinal);
            Assert.Contains(quarantined[0], warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_InvalidFieldStillAppliesLegacySpeedMigration()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "SpeedState": 2,
                  "SkipStory": "not-a-boolean",
                  "MaximumSaveBackups": 12
                }
                """);

            ManagerSettings settings = new ManagerSettingsStore(settingsPath).Load(out string warning);

            Assert.True(settings.OverrideGameSpeed);
            Assert.Equal(0, settings.SpeedState);
            Assert.False(settings.SkipStory);
            Assert.Equal(12, settings.MaximumSaveBackups);
            Assert.Contains("1x", warning, StringComparison.Ordinal);
            Assert.Contains("SkipStory", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "LoopstructorAutoPlayerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
