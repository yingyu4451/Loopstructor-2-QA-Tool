using System.Diagnostics;
using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Newtonsoft.Json;

namespace Loopstructor.AutoPlayer.Manager.Services;

public sealed class GameLauncher
{
    private readonly ActivationSessionFactory _sessionFactory;
    private readonly BepInExConfigWriter _configWriter;

    public GameLauncher(
        ActivationSessionFactory? sessionFactory = null,
        BepInExConfigWriter? configWriter = null)
    {
        _sessionFactory = sessionFactory ?? new ActivationSessionFactory();
        _configWriter = configWriter ?? new BepInExConfigWriter();
    }

    public GameLaunchResult Launch(
        GameInstallValidation game,
        string profileName)
    {
        if (!game.IsValid)
        {
            return new GameLaunchResult { Message = "所选 Skyspine 构建无效。" };
        }

        ActivationSession? session = null;
        try
        {
            session = _sessionFactory.Create(game, profileName);
            return Launch(game, session);
        }
        catch (Exception exception)
        {
            session?.DeleteTicket();
            return new GameLaunchResult { Message = "无法启动游戏。详细信息：" + exception.Message };
        }
    }

    public GameLaunchResult Launch(GameInstallValidation game, ActivationSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!game.IsValid)
        {
            return new GameLaunchResult { Message = "所选 Skyspine 游戏无效。" };
        }

        try
        {
            _configWriter.Write(game.GameRoot, game.AssemblySha256);
            RotatePreviousLog(session.LogPath);
            RotateGameErrorLog(session.LogPath);
            ProcessStartInfo startInfo = CreateStartInfo(game, session);

            Process? process = Process.Start(startInfo);
            if (process == null)
            {
                session.DeleteTicket();
                return new GameLaunchResult { Message = "Windows 未能创建游戏进程。" };
            }

            session.ProcessId = process.Id;
            try
            {
                session.ProcessStartTimeUtc = process.StartTime.ToUniversalTime();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                session.ProcessStartTimeUtc = null;
            }
            WriteLaunchMetadata(session, game);
            return new GameLaunchResult
            {
                Success = true,
                Message = $"Skyspine 已启动（PID {process.Id}）。",
                Session = session
            };
        }
        catch (Exception exception)
        {
            session.DeleteTicket();
            return new GameLaunchResult { Message = "无法启动游戏。详细信息：" + exception.Message };
        }
    }

    internal static ProcessStartInfo CreateStartInfo(GameInstallValidation game, ActivationSession session)
    {
        ProcessStartInfo startInfo = new(game.ExecutablePath)
        {
            WorkingDirectory = game.GameRoot,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-logFile");
        startInfo.ArgumentList.Add(session.LogPath);

        // Use the selected install's own AppID (full/demo/playtest). Always
        // pinning the full-game ID makes Steam replace a demo launch with the
        // installed full game when RestartAppIfNecessary runs.
        string steamAppId = ResolveSteamAppId(game);
        startInfo.Environment["SteamAppId"] = steamAppId;
        startInfo.Environment["SteamGameId"] = steamAppId;
        foreach ((string key, string value) in session.EnvironmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        return startInfo;
    }

    internal static string ResolveSteamAppId(GameInstallValidation game) =>
        string.IsNullOrWhiteSpace(game.SteamAppId)
            ? GameInstallValidator.ExpectedSteamAppId
            : game.SteamAppId.Trim();

    internal static void RotatePreviousLog(string logPath)
    {
        string current = Path.GetFullPath(logPath);
        string directory = Path.GetDirectoryName(current)
            ?? throw new InvalidOperationException("Player.log 缺少父目录。");
        Directory.CreateDirectory(directory);
        if (!File.Exists(current)) return;

        string previous = Path.Combine(directory, "Player.previous.log");
        File.Move(current, previous, overwrite: true);
    }

    /// <summary>
    /// 上一局遗留的 game-errors.log 与 Player.log 共用同一个 artifact 目录，Host 在新会话启动后会把
    /// 整份旧文件当成"新报错"回放。启动前先轮转，保证新会话只看到本局产生的错误。
    /// </summary>
    internal static void RotateGameErrorLog(string logPath)
    {
        string current = Path.GetFullPath(logPath);
        string directory = Path.GetDirectoryName(current)
            ?? throw new InvalidOperationException("Player.log 缺少父目录。");
        Directory.CreateDirectory(directory);

        string errorLog = Path.Combine(directory, Protocol.GameErrorLogFileName);
        if (!File.Exists(errorLog)) return;

        string previous = Path.Combine(directory, "game-errors.previous.log");
        File.Move(errorLog, previous, overwrite: true);
    }

    private static void WriteLaunchMetadata(ActivationSession session, GameInstallValidation game)
    {
        object metadata = new
        {
            launchedAtUtc = DateTime.UtcNow,
            gameRoot = game.GameRoot,
            executable = game.ExecutablePath,
            expectedAssemblySha256 = game.AssemblySha256,
            assemblyMvid = game.AssemblyMvid,
            pipeName = session.Ticket.PipeName,
            profileRoot = session.Ticket.ProfileRoot,
            artifactRoot = session.Ticket.ArtifactRoot,
            cheatModeAllowed = session.Ticket.CheatModeAllowed,
            activationMode = session.ActivationMode.ToString(),
            steamAppId = ResolveSteamAppId(game),
            processId = session.ProcessId
        };
        AtomicFile.WriteAllText(
            Path.Combine(session.Ticket.ArtifactRoot, "launch.json"),
            JsonConvert.SerializeObject(metadata, Formatting.Indented));
    }
}
