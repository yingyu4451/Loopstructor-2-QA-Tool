using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Core;

public enum AutoPlayerRunState
{
    Standby,
    Running,
    Paused,
    Completed,
    Faulted,
    Incompatible
}

public enum AutomationOutcome
{
    Unknown,
    InProgress,
    Victory,
    Defeat,
    Timeout,
    WaveLimit,
    Stopped,
    Error
}

public enum AutomationStage
{
    WaitingForGame,
    FrontEnd,
    RandomSelection,
    InitializingRun,
    PreparingDefense,
    ManagingRewards,
    ManagingEvent,
    ManagingShop,
    SelectingRoute,
    StartingWave,
    Battle,
    Completed,
    Recovery
}

public enum AutomationGameMode
{
    Common,
    Random
}

public enum AutomationDecisionPriority
{
    VehicleRewards = 0,
    CatapultPoints = 1,
    Relics = 2
}

public enum AutoPlayerActivationMode
{
    IsolatedQa,
    ResidentPlayer
}

public static class AutoPlayerSafetyGate
{
    public static bool IsReady(
        AutoPlayerActivationMode mode,
        bool saveIsolationApplied,
        bool saveIsolationVerified,
        bool platformWritesBlocked,
        bool gameArtifactsRedirected) => mode switch
    {
        AutoPlayerActivationMode.IsolatedQa =>
            saveIsolationApplied
            && saveIsolationVerified
            && platformWritesBlocked
            && gameArtifactsRedirected,
        AutoPlayerActivationMode.ResidentPlayer =>
            !saveIsolationApplied
            && !saveIsolationVerified
            && !platformWritesBlocked
            && !gameArtifactsRedirected,
        _ => false
    };
}

public sealed class AutomationRunOptions
{
    public AutomationGameMode Mode { get; set; } = AutomationGameMode.Common;
    public int CharacterIndex { get; set; }
    public int DifficultyIndex { get; set; }
    public int SuperModuleIndex { get; set; }
    public int RandomVehicleIndex { get; set; }
    public int RandomFetterIndex { get; set; }
    public int GameSpeedControlVersion { get; set; }
    public bool OverrideGameSpeed { get; set; } = true;
    public int SpeedState { get; set; }
    public int MaxRunMinutes { get; set; } = 120;
    public int MaxWaves { get; set; }
    public bool ContinueExistingProfile { get; set; }
    public bool SkipStory { get; set; }
    public AutomationDecisionPriority DecisionPriority { get; set; } = AutomationDecisionPriority.CatapultPoints;
}

public sealed class AutomationAction
{
    public AutomationAction(string command, JObject? arguments, AutomationStage stage, string reason)
    {
        Command = command;
        Arguments = arguments ?? new JObject();
        Stage = stage;
        Reason = reason;
    }

    public string Command { get; }
    public JObject Arguments { get; }
    public AutomationStage Stage { get; }
    public string Reason { get; }

    public static AutomationAction Wait(AutomationStage stage, string reason) =>
        new("wait", new JObject(), stage, reason);
}

public sealed class TimelineEvent
{
    public DateTime TimestampUtc { get; set; }
    public AutomationStage Stage { get; set; }
    public string Kind { get; set; } = "info";
    public string Message { get; set; } = string.Empty;
}

public sealed class AutoPlayerStatus
{
    public int ProtocolVersion { get; set; } = Protocol.CurrentVersion;
    public string PluginVersion { get; set; } = string.Empty;
    public AutoPlayerActivationMode ActivationMode { get; set; } = AutoPlayerActivationMode.IsolatedQa;
    public AutoPlayerRunState RunState { get; set; } = AutoPlayerRunState.Standby;
    public AutomationOutcome Outcome { get; set; } = AutomationOutcome.Unknown;
    public AutomationStage Stage { get; set; } = AutomationStage.WaitingForGame;
    public string StageDetail { get; set; } = string.Empty;
    public string Scene { get; set; } = string.Empty;
    /// <summary>当前 Unity 场景实例句柄；同名场景重载时也能观察为一次场景切换。</summary>
    public int SceneHandle { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string UnityVersion { get; set; } = string.Empty;
    public string BuildGuid { get; set; } = string.Empty;
    public string SteamBuildId { get; set; } = string.Empty;
    public string AssemblySha256 { get; set; } = string.Empty;
    public string AssemblyMvid { get; set; } = string.Empty;
    public IReadOnlyDictionary<string, string> ManagedAssemblySha256 { get; set; } =
        new Dictionary<string, string>();
    public bool ProductIdentityValid { get; set; }
    public bool FingerprintAccepted { get; set; }
    public string CompatibilityError { get; set; } = string.Empty;
    public bool RuntimeContractAvailable { get; set; }
    public IReadOnlyList<string> MissingRuntimeMembers { get; set; } = Array.Empty<string>();
    public bool SaveIsolationApplied { get; set; }
    public bool SaveIsolationVerified { get; set; }
    public string SaveIsolationError { get; set; } = string.Empty;
    public bool PlatformWritesBlocked { get; set; }
    public bool GameArtifactsRedirected { get; set; }
    public string IsolatedSaveRoot { get; set; } = string.Empty;
    public string ActiveSaveRoot { get; set; } = string.Empty;
    public string ArtifactDirectory { get; set; } = string.Empty;
    public bool NeedsProcessRestart { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int WavesStarted { get; set; }
    public int WavesCompleted { get; set; }
    public int CurrentMapStage { get; set; } = -1;
    public int CurrentMapLayer { get; set; } = -1;
    /// <summary>新版流程存档的当前大段序号（1 起）；仅作诊断信息，不参与章节命名。</summary>
    public int CurrentFlowChapter { get; set; }
    /// <summary>
    /// 游戏底部关卡面板显示的「第几章」（1 起）。取自面板的层号换算（教学/流程规则不同），
    /// 与玩家在游戏里看到的「章-关」一致；不再用流程大段序号。
    /// </summary>
    public int CurrentChapter => CurrentMapStage >= 0 ? CurrentMapStage + 1 : 0;
    public string LastRuntimeCommand { get; set; } = string.Empty;
    public double LastRuntimeCommandDurationMs { get; set; }
    public string MaxRuntimeCommand { get; set; } = string.Empty;
    public double MaxRuntimeCommandDurationMs { get; set; }
    public int SlowRuntimeCommandCount { get; set; }
    public double CurrentFps { get; set; }
    public double OnePercentLowFps { get; set; }
    public double FrameTimeP99Ms { get; set; }
    public int FrameSampleCount { get; set; }
    public double FrameTelemetryWindowSeconds { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime LastActionAtUtc { get; set; }
    public string LastCommand { get; set; } = string.Empty;
    public string LastMessage { get; set; } = string.Empty;
    public string EvidenceDirectory { get; set; } = string.Empty;
    public bool CheatSessionAuthorized { get; set; }
    public bool CheatAvailable { get; set; }
    public bool CheatModeEnabled { get; set; }
    public bool CheatUsed { get; set; }
    public int CheatActionCount { get; set; }
    public bool EnemyIdsVisible { get; set; }
    public bool EnemyBuffsVisible { get; set; }
    public float EnemyHitFlashSeconds { get; set; } = 0.5f;
    public bool BaseGodModeEnabled { get; set; }
    public bool MapSkipEnabled { get; set; }
    public bool RewardChestBypassEnabled { get; set; }
    /// <summary>当前游戏语言枚举值；由插件或 Editor 状态轮询同步给工具。</summary>
    public int? GameLanguage { get; set; }
    public string RunIntegrity { get; set; } = "clean";
    public string CheatAvailabilityReason { get; set; } = string.Empty;
    public IReadOnlyList<TimelineEvent> Timeline { get; set; } = Array.Empty<TimelineEvent>();
}

public sealed class BridgeHello
{
    public int ProtocolVersion { get; set; }
    public int GameProcessId { get; set; }
    public string ProcessInstanceId { get; set; } = string.Empty;
    public string PluginVersion { get; set; } = string.Empty;
    public AutoPlayerActivationMode ActivationMode { get; set; } = AutoPlayerActivationMode.IsolatedQa;
    public string GameVersion { get; set; } = string.Empty;
    public string UnityVersion { get; set; } = string.Empty;
    public string BuildGuid { get; set; } = string.Empty;
    public string AssemblySha256 { get; set; } = string.Empty;
    public string AssemblyMvid { get; set; } = string.Empty;
    public bool ProductIdentityValid { get; set; }
    public bool FingerprintAccepted { get; set; }
    public string CompatibilityError { get; set; } = string.Empty;
    public bool RuntimeContractAvailable { get; set; }
    public IReadOnlyList<string> MissingMembers { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Commands { get; set; } = Array.Empty<string>();
    public bool SaveIsolationApplied { get; set; }
    public bool SaveIsolationVerified { get; set; }
    public bool PlatformWritesBlocked { get; set; }
    public bool GameArtifactsRedirected { get; set; }
    public string ProfileRoot { get; set; } = string.Empty;
    public string ArtifactRoot { get; set; } = string.Empty;
    public int CheatProtocolVersion { get; set; }
    public bool CheatSessionAuthorized { get; set; }
    public bool CheatAvailable { get; set; }
    public bool CheatModeEnabled { get; set; }
    public bool CheatUsed { get; set; }
    public bool MapSkipEnabled { get; set; }
    public string CheatAvailabilityReason { get; set; } = string.Empty;
    public IReadOnlyList<string> CheatCapabilities { get; set; } = Array.Empty<string>();
}

public sealed class ControlRequest
{
    public string Id { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public int TargetGameProcessId { get; set; }
    public string TargetProcessInstanceId { get; set; } = string.Empty;
    public string Command { get; set; } = "status";
    public AutomationRunOptions? Options { get; set; }
    public JObject? Arguments { get; set; }
}

public static class AutoPlayerGameSpeed
{
    public const int CurrentOptionsVersion = 1;

    public static void Normalize(AutomationRunOptions options)
    {
        if (options.GameSpeedControlVersion < CurrentOptionsVersion)
        {
            // Older Managers always sent their historical 3x default. Reset that persisted game setting once.
            options.OverrideGameSpeed = true;
            options.SpeedState = 0;
        }

        options.GameSpeedControlVersion = CurrentOptionsVersion;
        options.SpeedState = Math.Max(0, Math.Min(2, options.SpeedState));
    }
}

public sealed class ControlResponse
{
    public string Id { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public AutoPlayerStatus? Status { get; set; }
    public BridgeHello? Hello { get; set; }
    public JObject? Data { get; set; }
}

public sealed class LaunchTicket
{
    public int Protocol { get; set; } = Loopstructor.AutoPlayer.Core.Protocol.CurrentVersion;
    public DateTime ExpiresUtc { get; set; }
    public string GameRootSha256 { get; set; } = string.Empty;
    public string PipeName { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string ProfileRoot { get; set; } = string.Empty;
    public string ArtifactRoot { get; set; } = string.Empty;
    public string ExpectedAssemblySha256 { get; set; } = string.Empty;
    public bool CheatModeAllowed { get; set; }
}

public static class Protocol
{
    public const int CurrentVersion = 3;
    public const int CheatCurrentVersion = 7;
    public const string EnabledEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_ENABLED";
    public const string TokenEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_TOKEN";
    public const string PipeEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_PIPE";
    public const string ProfileEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_PROFILE_ROOT";
    public const string ArtifactEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_ARTIFACT_ROOT";
    public const string ExpectedAssemblySha256EnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_ASSEMBLY_SHA256";
    public const string CheatModeAllowedEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_CHEAT_ALLOWED";
    public const string DirectLaunchEnvironmentVariable = "LOOPSTRUCTOR_AUTOPLAYER_DIRECT_LAUNCH";

    /// <summary>
    /// 插件把游戏进程的报错写进游戏 artifact 根目录下的这个文件，Host 读取后并入运行日志。
    /// 非 Development Build 不会在游戏内显示报错，这份文件是 QA 唯一能看到失败现场的入口；
    /// 两端共用同一常量，避免路径写歪。
    /// </summary>
    public const string GameErrorLogFileName = "game-errors.log";

    public static bool IsValidRequestId(string? requestId) =>
        Guid.TryParseExact(requestId, "N", out _);

    public static string DataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LoopstructorAutoPlayer");

    public static string HashGameRoot(string gameRoot)
    {
        string normalized = Path.GetFullPath(gameRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        using SHA256 sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
        StringBuilder result = new(digest.Length * 2);
        foreach (byte value in digest)
        {
            result.Append(value.ToString("x2"));
        }

        return result.ToString();
    }

    public static string GetTicketPath(string gameRoot)
    {
        string id = HashGameRoot(gameRoot).Substring(0, 16);
        return Path.Combine(DataRoot, "tickets", "launch-" + id + ".json");
    }

    public static string GetControlPipeName(
        string basePipeName,
        AutoPlayerActivationMode activationMode,
        int gameProcessId)
    {
        if (string.IsNullOrWhiteSpace(basePipeName)
            || basePipeName.Length > 220
            || basePipeName.IndexOfAny(new[] { '\\', '/', ':', '\0' }) >= 0)
        {
            throw new ArgumentException("控制管道基础名称无效。", nameof(basePipeName));
        }

        if (activationMode != AutoPlayerActivationMode.ResidentPlayer)
        {
            return basePipeName;
        }

        if (gameProcessId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gameProcessId), "玩家模式需要有效的游戏进程 PID。");
        }

        string processPipeName = basePipeName + ".pid-" + gameProcessId;
        if (processPipeName.Length > 240)
        {
            throw new ArgumentException("进程专属控制管道名称过长。", nameof(basePipeName));
        }

        return processPipeName;
    }
}

public static class CheatCommands
{
    public const string SetEnabled = "cheat.setEnabled";
    public const string QueryCatalog = "cheat.queryCatalog";
    public const string QueryState = "cheat.queryState";
    public const string QueryGameLanguages = "cheat.queryGameLanguages";
    public const string SetGameLanguage = "cheat.setGameLanguage";
    public const string OpenWishPanel = "cheat.openWishPanel";
    public const string QueryRunEvents = "cheat.queryRunEvents";
    public const string TriggerRunEvent = "cheat.triggerRunEvent";
    public const string GrantVehicle = "cheat.grantVehicle";
    public const string GrantVehicleAllLevels = "cheat.grantVehicleAllLevels";
    public const string RemoveVehicle = "cheat.removeVehicle";
    public const string ClearFieldVehicles = "cheat.clearFieldVehicles";
    public const string ClearBackpackVehicles = "cheat.clearBackpackVehicles";
    public const string GrantDisposable = "cheat.grantDisposable";
    public const string ClearConsumables = "cheat.clearConsumables";
    public const string GrantCatapultPoint = "cheat.grantCatapultPoint";
    public const string RemoveCatapultPoint = "cheat.removeCatapultPoint";
    public const string ClearBackpackCatapultPoints = "cheat.clearBackpackCatapultPoints";
    public const string RemoveFieldCatapultPoint = "cheat.removeFieldCatapultPoint";
    public const string ClearFieldCatapultPoints = "cheat.clearFieldCatapultPoints";
    public const string SetFieldCatapultDeleteMode = "cheat.setFieldCatapultDeleteMode";
    public const string SetBaseGodMode = "cheat.setBaseGodMode";
    public const string EndWave = "cheat.endWave";
    public const string ClearEnemies = "cheat.clearEnemies";
    public const string SkipRewardPopup = "cheat.skipRewardPopup";
    public const string SkipRewardChests = "cheat.skipRewardChests";
    public const string QueryVehicles = "cheat.queryVehicles";
    public const string ModifyVehicle = "cheat.modifyVehicle";
    public const string SetVehicleEnchantment = "cheat.setVehicleEnchantment";
    public const string QueryEnemies = "cheat.queryEnemies";
    public const string ModifyEnemy = "cheat.modifyEnemy";
    public const string SetEnemyIdOverlay = "cheat.setEnemyIdOverlay";
    public const string SetEnemyBuffOverlay = "cheat.setEnemyBuffOverlay";
    public const string SetEnemyHitFlashSeconds = "cheat.setEnemyHitFlashSeconds";
    public const string GrantRelic = "cheat.grantRelic";
    public const string GrantAllRelics = "cheat.grantAllRelics";
    public const string RemoveRelic = "cheat.removeRelic";
    public const string RemoveAllRelics = "cheat.removeAllRelics";
    public const string SetSpawnPointCapture = "cheat.setSpawnPointCapture";
    public const string SetSpawnPointOverlay = "cheat.setSpawnPointOverlay";
    public const string RemoveSpawnPoint = "cheat.removeSpawnPoint";
    public const string ClearSpawnPoints = "cheat.clearSpawnPoints";
    public const string SpawnEnemy = "cheat.spawnEnemy";
    public const string SetMapSkipEnabled = "cheat.setMapSkipEnabled";
    public const string SetHotkeysEnabled = "cheat.setHotkeysEnabled";
    public const string SetCatalogPoolMode = "cheat.setCatalogPoolMode";
    public const string SetTimeSpeed = "cheat.setTimeSpeed";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        SetEnabled,
        QueryCatalog,
        QueryState,
        QueryGameLanguages,
        QueryRunEvents,
        GrantVehicle,
        GrantVehicleAllLevels,
        RemoveVehicle,
        ClearFieldVehicles,
        ClearBackpackVehicles,
        GrantDisposable,
        ClearConsumables,
        GrantCatapultPoint,
        RemoveCatapultPoint,
        ClearBackpackCatapultPoints,
        RemoveFieldCatapultPoint,
        ClearFieldCatapultPoints,
        SetFieldCatapultDeleteMode,
        SetBaseGodMode,
        EndWave,
        TriggerRunEvent,
        ClearEnemies,
        SkipRewardPopup,
        SkipRewardChests,
        QueryVehicles,
        ModifyVehicle,
        SetVehicleEnchantment,
        QueryEnemies,
        ModifyEnemy,
        SetEnemyIdOverlay,
        SetEnemyBuffOverlay,
        SetEnemyHitFlashSeconds,
        GrantRelic,
        GrantAllRelics,
        RemoveRelic,
        RemoveAllRelics,
        SetSpawnPointCapture,
        SetSpawnPointOverlay,
        RemoveSpawnPoint,
        ClearSpawnPoints,
        SpawnEnemy,
        SetMapSkipEnabled,
        SetHotkeysEnabled,
        SetCatalogPoolMode,
        SetTimeSpeed,
        SetGameLanguage,
        OpenWishPanel
    };

    public static IReadOnlyList<string> Mutations { get; } = new[]
    {
        GrantVehicle,
        GrantVehicleAllLevels,
        RemoveVehicle,
        ClearFieldVehicles,
        ClearBackpackVehicles,
        GrantDisposable,
        ClearConsumables,
        GrantCatapultPoint,
        RemoveCatapultPoint,
        ClearBackpackCatapultPoints,
        RemoveFieldCatapultPoint,
        ClearFieldCatapultPoints,
        SetFieldCatapultDeleteMode,
        SetBaseGodMode,
        EndWave,
        TriggerRunEvent,
        ClearEnemies,
        SkipRewardPopup,
        SkipRewardChests,
        ModifyVehicle,
        SetVehicleEnchantment,
        ModifyEnemy,
        GrantRelic,
        GrantAllRelics,
        RemoveRelic,
        RemoveAllRelics,
        SpawnEnemy,
        SetMapSkipEnabled,
        SetTimeSpeed
    };

    public static IReadOnlyList<string> AutoPlayObservationCommands { get; } = new[]
    {
        SetEnabled,
        QueryCatalog,
        QueryState,
        QueryGameLanguages,
        QueryRunEvents,
        QueryVehicles,
        QueryEnemies,
        SetEnemyIdOverlay,
        SetEnemyBuffOverlay,
        SetEnemyHitFlashSeconds,
        SetSpawnPointOverlay
    };

    public static bool IsCheatCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) &&
        (command ?? string.Empty).StartsWith("cheat.", StringComparison.OrdinalIgnoreCase);

    public static bool IsMutationCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) &&
        Mutations.Contains(command ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 只有真正改变游戏运行时状态的命令才写入作弊标记。快捷键开关和获取池模式只改变
    /// 工具自身的监听/筛选行为；交还游戏速度（followGame）在没有接管时是空操作。
    /// </summary>
    public static bool IsTaintableMutation(
        string? command,
        JObject? arguments,
        bool timeSpeedOverrideActive)
    {
        if (!IsMutationCommand(command)) return false;
        if (string.Equals(command, SetTimeSpeed, StringComparison.OrdinalIgnoreCase) &&
            arguments?.Value<bool?>("followGame") == true)
        {
            return timeSpeedOverrideActive;
        }

        return true;
    }

    public static bool IsAutoPlayObservationCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) &&
        AutoPlayObservationCommands.Contains(command ?? string.Empty, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 作弊目录的获取池模式：<see cref="All"/> 为枚举全集（工具默认），
/// <see cref="Configured"/> 为游戏开发者作弊面板与奖励配置里列出的项目。
/// </summary>
public static class CheatCatalogPoolModes
{
    public const string All = "all";
    public const string Configured = "configured";

    public static bool IsValid(string? mode) =>
        string.Equals(mode, All, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, Configured, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? mode) =>
        string.Equals(mode, Configured, StringComparison.OrdinalIgnoreCase) ? Configured : All;
}

/// <summary>
/// 愿望单界面关闭后的去向：缺省只收起界面，win / lose 继续展示对应结算。
/// </summary>
public static class CheatWishPanelOutcomes
{
    public const string None = "";
    public const string Win = "win";
    public const string Lose = "lose";

    public static bool TryNormalize(string? outcome, out string normalized)
    {
        normalized = None;
        if (string.IsNullOrWhiteSpace(outcome) || string.Equals(outcome, "none", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(outcome, Win, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Win;
            return true;
        }
        if (string.Equals(outcome, Lose, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Lose;
            return true;
        }
        return false;
    }
}
