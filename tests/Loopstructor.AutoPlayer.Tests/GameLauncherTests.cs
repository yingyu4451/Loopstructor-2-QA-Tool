using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Loopstructor.AutoPlayer.Manager.Services;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class GameLauncherTests
{
    [Fact]
    public void CreateStartInfo_UsesSelectedBuildSteamApp()
    {
        string gameRoot = Path.Combine(Path.GetTempPath(), "Skyspine QA Build");
        string artifactRoot = Path.Combine(Path.GetTempPath(), "Skyspine QA Artifacts");
        GameInstallValidation game = new()
        {
            GameRoot = gameRoot,
            ExecutablePath = Path.Combine(gameRoot, "Loopstructor 2_ Skyspine.exe"),
            SteamAppId = GameInstallValidator.DemoSteamAppId
        };
        ActivationSession session = new()
        {
            GameRoot = gameRoot,
            TicketPath = Path.Combine(Path.GetTempPath(), "launch-ticket.json"),
            EnvironmentVariables = new Dictionary<string, string>
            {
                [Protocol.EnabledEnvironmentVariable] = "1",
                [Protocol.TokenEnvironmentVariable] = "test-token",
                [Protocol.CheatModeAllowedEnvironmentVariable] = "1"
            },
            Ticket = new LaunchTicket
            {
                ArtifactRoot = artifactRoot,
                ProfileRoot = Path.Combine(Path.GetTempPath(), "Skyspine QA Profile")
            }
        };

        System.Diagnostics.ProcessStartInfo startInfo = GameLauncher.CreateStartInfo(game, session);

        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(gameRoot, startInfo.WorkingDirectory);
        Assert.Equal(GameInstallValidator.DemoSteamAppId, startInfo.Environment["SteamAppId"]);
        Assert.Equal(GameInstallValidator.DemoSteamAppId, startInfo.Environment["SteamGameId"]);
        Assert.Equal("1", startInfo.Environment[Protocol.DirectLaunchEnvironmentVariable]);
        Assert.Equal("1", startInfo.Environment[Protocol.EnabledEnvironmentVariable]);
        Assert.Equal("test-token", startInfo.Environment[Protocol.TokenEnvironmentVariable]);
        Assert.Equal("1", startInfo.Environment[Protocol.CheatModeAllowedEnvironmentVariable]);
        Assert.Equal(new[] { "-logFile", session.LogPath }, startInfo.ArgumentList);
    }

    [Fact]
    public void TryCreateSteamStartInfo_UsesSteamForResidentPlayerSessions()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorSteamLaunch", Guid.NewGuid().ToString("N"));
        string install = Path.Combine(root, "steamapps", "common", "Loopstructor 2 Demo");
        string artifactRoot = Path.Combine(root, "artifacts");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(artifactRoot);
        string steamExe = Path.Combine(root, "steam.exe");
        File.WriteAllText(steamExe, string.Empty);
        GameInstallValidation game = new()
        {
            GameRoot = install,
            ExecutablePath = Path.Combine(install, "Loopstructor 2_ Skyspine.exe"),
            SteamAppId = GameInstallValidator.DemoSteamAppId
        };
        ActivationSession session = new()
        {
            GameRoot = install,
            TicketPath = string.Empty,
            IsPersistent = true,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            EnvironmentVariables = new Dictionary<string, string>(),
            Ticket = new LaunchTicket
            {
                ArtifactRoot = artifactRoot,
                ProfileRoot = Path.Combine(root, "profile")
            }
        };

        try
        {
            System.Diagnostics.ProcessStartInfo startInfo = Assert.IsType<System.Diagnostics.ProcessStartInfo>(
                GameLauncher.TryCreateSteamStartInfo(game, session));

            Assert.Equal(steamExe, startInfo.FileName);
            Assert.Equal(
                new[]
                {
                    "-applaunch",
                    GameInstallValidator.DemoSteamAppId,
                    "-logFile",
                    session.LogPath,
                    "-loopstructor-qa-steam-appid",
                    GameInstallValidator.DemoSteamAppId
                },
                startInfo.ArgumentList);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TryCreateSteamStartInfo_DoesNotDivertAStandaloneBuild()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorStandaloneLaunch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        GameInstallValidation game = new()
        {
            GameRoot = root,
            ExecutablePath = Path.Combine(root, "Loopstructor 2_ Skyspine.exe"),
            SteamAppId = GameInstallValidator.DemoSteamAppId
        };
        ActivationSession session = new()
        {
            GameRoot = root,
            TicketPath = string.Empty,
            IsPersistent = true,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            EnvironmentVariables = new Dictionary<string, string>(),
            Ticket = new LaunchTicket
            {
                ArtifactRoot = Path.Combine(root, "artifacts"),
                ProfileRoot = Path.Combine(root, "profile")
            }
        };

        try
        {
            Assert.Null(GameLauncher.TryCreateSteamStartInfo(game, session));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// 本地构建包（不在 steamapps 下）必须回退到直接启动所选 exe。
    /// 0.6.140 的 Steam 启动改造只保留了“是否走 Steam”的布尔值，本地包会拿到空的
    /// ProcessStartInfo，Process.Start 抛“Cannot start process because a file name has not been provided.”。
    /// </summary>
    [Fact]
    public void CreateLaunchStartInfo_StandaloneBuildStartsTheSelectedExecutable()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorStandaloneStart", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        GameInstallValidation game = new()
        {
            GameRoot = root,
            ExecutablePath = Path.Combine(root, "Loopstructor 2_ Skyspine.exe"),
            SteamAppId = GameInstallValidator.DemoSteamAppId
        };
        ActivationSession session = new()
        {
            GameRoot = root,
            TicketPath = string.Empty,
            IsPersistent = true,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            EnvironmentVariables = new Dictionary<string, string>(),
            Ticket = new LaunchTicket
            {
                ArtifactRoot = Path.Combine(root, "artifacts"),
                ProfileRoot = Path.Combine(root, "profile")
            }
        };

        try
        {
            (System.Diagnostics.ProcessStartInfo startInfo, bool viaSteam) =
                GameLauncher.CreateLaunchStartInfo(game, session);

            Assert.False(viaSteam);
            Assert.Equal(game.ExecutablePath, startInfo.FileName);
            Assert.False(startInfo.UseShellExecute);
            Assert.Equal(root, startInfo.WorkingDirectory);
            Assert.Equal(new[] { "-logFile", session.LogPath }, startInfo.ArgumentList);
            Assert.Equal(GameInstallValidator.DemoSteamAppId, startInfo.Environment["SteamAppId"]);
            Assert.Equal("1", startInfo.Environment[Protocol.DirectLaunchEnvironmentVariable]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateLaunchStartInfo_SteamInstallStillUsesSteam()
    {
        string root = Path.Combine(Path.GetTempPath(), "LoopstructorSteamStart", Guid.NewGuid().ToString("N"));
        string install = Path.Combine(root, "steamapps", "common", "Loopstructor 2 Demo");
        Directory.CreateDirectory(install);
        string steamExe = Path.Combine(root, "steam.exe");
        File.WriteAllText(steamExe, string.Empty);
        GameInstallValidation game = new()
        {
            GameRoot = install,
            ExecutablePath = Path.Combine(install, "Loopstructor 2_ Skyspine.exe"),
            SteamAppId = GameInstallValidator.DemoSteamAppId
        };
        ActivationSession session = new()
        {
            GameRoot = install,
            TicketPath = string.Empty,
            IsPersistent = true,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            EnvironmentVariables = new Dictionary<string, string>(),
            Ticket = new LaunchTicket
            {
                ArtifactRoot = Path.Combine(root, "artifacts"),
                ProfileRoot = Path.Combine(root, "profile")
            }
        };

        try
        {
            (System.Diagnostics.ProcessStartInfo startInfo, bool viaSteam) =
                GameLauncher.CreateLaunchStartInfo(game, session);

            Assert.True(viaSteam);
            Assert.Equal(steamExe, startInfo.FileName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateStartInfo_ResidentPlayerSessionUsesInstalledCredentialInsteadOfLaunchEnvironment()
    {
        string gameRoot = Path.Combine(Path.GetTempPath(), "Skyspine Player Build");
        GameInstallValidation game = new()
        {
            GameRoot = gameRoot,
            ExecutablePath = Path.Combine(gameRoot, "Loopstructor 2_ Skyspine.exe")
        };
        ActivationSession session = new()
        {
            GameRoot = gameRoot,
            TicketPath = string.Empty,
            IsPersistent = true,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            EnvironmentVariables = new Dictionary<string, string>(),
            Ticket = new LaunchTicket
            {
                PipeName = "Loopstructor.AutoPlayer.Player.test",
                Token = new string('a', 64),
                ArtifactRoot = Path.Combine(Path.GetTempPath(), "Skyspine Player Artifacts"),
                ProfileRoot = Path.Combine(Path.GetTempPath(), "Skyspine Player State")
            }
        };

        System.Diagnostics.ProcessStartInfo startInfo = GameLauncher.CreateStartInfo(game, session);

        Assert.False(startInfo.Environment.ContainsKey(Protocol.EnabledEnvironmentVariable));
        Assert.False(startInfo.Environment.ContainsKey(Protocol.TokenEnvironmentVariable));
        Assert.Equal(GameInstallValidator.ExpectedSteamAppId, startInfo.Environment["SteamAppId"]);
    }

    [Fact]
    public void BuildProfileRoot_AlwaysUsesNamedGameScopedQaProfile()
    {
        string dataRoot = Path.Combine(Path.GetTempPath(), "LoopstructorProfileTest");

        string first = ActivationSessionFactory.BuildProfileRoot(
            dataRoot, "game-123", "qa-default");
        string second = ActivationSessionFactory.BuildProfileRoot(
            dataRoot, "game-123", "qa-default");

        string expected = Path.Combine(dataRoot, "profiles", "game-123", "qa-default");
        Assert.Equal(expected, first);
        Assert.Equal(expected, second);
        Assert.DoesNotContain(Path.DirectorySeparatorChar + "cheat" + Path.DirectorySeparatorChar, first, StringComparison.Ordinal);
    }

    [Fact]
    public void RotatePreviousLog_PreservesOnlyTheImmediatelyPreviousGameLog()
    {
        string root = Path.Combine(Path.GetTempPath(), "Loopstructor.AutoPlayer.LaunchLogTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string current = Path.Combine(root, "Player.log");
            string previous = Path.Combine(root, "Player.previous.log");
            File.WriteAllText(current, "latest old process");
            File.WriteAllText(previous, "older process");

            GameLauncher.RotatePreviousLog(current);

            Assert.False(File.Exists(current));
            Assert.Equal("latest old process", File.ReadAllText(previous));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RotateGameErrorLog_MovesPreviousSessionErrorsAsideSoTheyAreNotReplayed()
    {
        string root = Path.Combine(Path.GetTempPath(), "Loopstructor.AutoPlayer.GameErrorRotationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string playerLog = Path.Combine(root, "Player.log");
            string current = Path.Combine(root, Protocol.GameErrorLogFileName);
            string previous = Path.Combine(root, "game-errors.previous.log");
            File.WriteAllText(current, "[old session] NullReferenceException");
            File.WriteAllText(previous, "even older session");

            GameLauncher.RotateGameErrorLog(playerLog);

            Assert.False(File.Exists(current));
            Assert.Equal("[old session] NullReferenceException", File.ReadAllText(previous));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RotateGameErrorLog_IsANoOpWhenThePreviousSessionProducedNoGameErrors()
    {
        string root = Path.Combine(Path.GetTempPath(), "Loopstructor.AutoPlayer.GameErrorRotationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string playerLog = Path.Combine(root, "Player.log");

            GameLauncher.RotateGameErrorLog(playerLog);

            Assert.Empty(Directory.GetFileSystemEntries(root));
            Assert.False(File.Exists(Path.Combine(root, Protocol.GameErrorLogFileName)));
            Assert.False(File.Exists(Path.Combine(root, "game-errors.previous.log")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
