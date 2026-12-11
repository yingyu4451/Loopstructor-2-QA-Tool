using System.Diagnostics;
using Microsoft.Win32;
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
            (ProcessStartInfo startInfo, bool viaSteam) = CreateLaunchStartInfo(game, session);

            Process? process = Process.Start(startInfo);
            if (process == null)
            {
                session.DeleteTicket();
                return new GameLaunchResult { Message = "Windows 未能创建游戏进程。" };
            }

            if (viaSteam)
            {
                process.Dispose();
                process = WaitForGameProcess(game.ExecutablePath, TimeSpan.FromSeconds(30));
                if (process == null)
                {
                    session.DeleteTicket();
                    return new GameLaunchResult
                    {
                        Message = "Steam 已接受启动请求，但 30 秒内没有找到所选游戏进程。"
                    };
                }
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
                Message = viaSteam
                    ? $"Skyspine 已通过 Steam 启动（PID {process.Id}）。"
                    : $"Skyspine 已启动（PID {process.Id}）。",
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
        startInfo.Environment[Protocol.DirectLaunchEnvironmentVariable] = "1";
        foreach ((string key, string value) in session.EnvironmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        return startInfo;
    }

    /// <summary>
    /// 解析本次启动应该用哪条命令行：Steam 库内的玩家模式交给 steam.exe 拉起，
    /// 本地构建包与隔离 QA 直接启动所选 exe。
    /// 无论哪条路径都必须给出可用的启动信息——只返回并复用“是否走 Steam”的布尔值
    /// 曾导致本地包拿到空的 ProcessStartInfo，Process.Start 直接抛
    /// “Cannot start process because a file name has not been provided.”。
    /// </summary>
    internal static (ProcessStartInfo StartInfo, bool ViaSteam) CreateLaunchStartInfo(
        GameInstallValidation game,
        ActivationSession session)
    {
        ProcessStartInfo? steamStartInfo = TryCreateSteamStartInfo(game, session);
        return steamStartInfo == null
            ? (CreateStartInfo(game, session), false)
            : (steamStartInfo, true);
    }

    /// <summary>
    /// 玩家模式从 Manager 启动时改由 Steam 拉起所选应用，让 Steam Overlay
    /// 正常注入；隔离 QA 与本地构建包直接启动，以保留环境变量激活与存档隔离。
    /// 不适用时返回 <see langword="null"/>，由调用方回退到直接启动。
    /// </summary>
    internal static ProcessStartInfo? TryCreateSteamStartInfo(
        GameInstallValidation game,
        ActivationSession session)
    {
        if (!session.IsPersistent) return null;
        if (!IsUnderSteamCommon(game.GameRoot)) return null;

        string appId = ResolveSteamAppId(game);
        if (appId.Length == 0 || appId.Any(character => !char.IsDigit(character))) return null;
        if (!TryFindSteamExecutable(game.GameRoot, out string steamExe)) return null;

        ProcessStartInfo startInfo = new(steamExe)
        {
            WorkingDirectory = Path.GetDirectoryName(steamExe) ?? string.Empty,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("-applaunch");
        startInfo.ArgumentList.Add(appId);
        startInfo.ArgumentList.Add("-logFile");
        startInfo.ArgumentList.Add(session.LogPath);
        startInfo.ArgumentList.Add("-loopstructor-qa-steam-appid");
        startInfo.ArgumentList.Add(appId);
        return startInfo;
    }

    private static bool IsUnderSteamCommon(string gameRoot)
    {
        try
        {
            DirectoryInfo? directory = new(Path.GetFullPath(gameRoot));
            while (directory != null)
            {
                if (string.Equals(directory.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                directory = directory.Parent;
            }
        }
        catch (Exception)
        {
            // Invalid paths are not Steam library installs.
        }

        return false;
    }

    private static bool TryFindSteamExecutable(string gameRoot, out string steamExe)
    {
        steamExe = string.Empty;
        try
        {
            DirectoryInfo? directory = new(Path.GetFullPath(gameRoot));
            while (directory != null)
            {
                if (string.Equals(directory.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = Path.Combine(directory.Parent?.FullName ?? string.Empty, "steam.exe");
                    if (File.Exists(candidate))
                    {
                        steamExe = candidate;
                        return true;
                    }
                }

                directory = directory.Parent;
            }
        }
        catch (Exception)
        {
            // Fall through to the registry lookup.
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string? candidate = key?.GetValue("SteamExe") as string;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string? root = key?.GetValue("SteamPath") as string;
                if (!string.IsNullOrWhiteSpace(root)) candidate = Path.Combine(root, "steam.exe");
            }

            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                steamExe = Path.GetFullPath(candidate);
                return true;
            }
        }
        catch (Exception)
        {
            // Registry access is optional.
        }

        return false;
    }

    private static Process? WaitForGameProcess(string executablePath, TimeSpan timeout)
    {
        string processName = Path.GetFileNameWithoutExtension(executablePath);
        string expectedPath = Path.GetFullPath(executablePath);
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (Process candidate in Process.GetProcessesByName(processName))
            {
                try
                {
                    string actualPath = Path.GetFullPath(candidate.MainModule?.FileName ?? string.Empty);
                    if (string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
                catch (Exception)
                {
                    // Access to another process module is optional; keep polling.
                }

                candidate.Dispose();
            }

            Thread.Sleep(250);
        }

        return null;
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
