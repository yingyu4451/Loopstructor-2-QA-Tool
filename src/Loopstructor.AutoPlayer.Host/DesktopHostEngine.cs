using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Loopstructor.AutoPlayer.Manager.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Host;

internal sealed class DesktopHostEngine : IAsyncDisposable
{
    private static readonly JsonSerializer CamelSerializer = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        Converters = { new StringEnumConverter(new CamelCaseNamingStrategy()) }
    });
    private static readonly HashSet<string> CacheableCheatQueries = new(StringComparer.Ordinal)
    {
        CheatCommands.QueryCatalog,
        CheatCommands.QueryState,
        CheatCommands.QueryVehicles,
        CheatCommands.QueryEnemies,
        CheatCommands.QueryGameLanguages,
        CheatCommands.QueryRunEvents,
    };
    private const int MaximumLogEntries = 600;
    private readonly Func<string, object?, Task> _emit;
    private readonly CancellationToken _lifetime;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly ManagerSettingsStore _settingsStore;
    private readonly GameInstallValidator _validator = new();
    private readonly BepInExConfigWriter _configWriter = new();
    private readonly InstalledControlSessionStore _installedSessions;
    private readonly PipeControlClient _pipeClient = new();
    private readonly LogTailReader _logTail = new();
    private readonly LogTailReader _gameErrorTail = new();
    private readonly OfflineDataCache _offlineCache;
    private readonly GameUpdateShutdownCoordinator _gameUpdateShutdown = new();
    private readonly List<HostLogEntry> _logs = new();
    private readonly DistributionLayout _distribution;
    private readonly BepInExInstaller _installer;
    private readonly GameLauncher _gameLauncher;
    private readonly UpdateCoordinator _updates;
    private readonly SaveBackupService _saveBackups;
    private readonly UnityProjectBridgeInstaller _editorBridgeInstaller;
    private readonly EditorBridgeRegistry _editorBridgeRegistry;
    private readonly EditorBridgeClient _editorBridgeClient = new();
    private readonly CancellationTokenSource _pollLifetime;
    private ManagerSettings _settings;
    private GameInstallValidation? _game;
    private PluginInstallStatus? _pluginStatus;
    private ActivationSession? _session;
    private BridgeHello? _hello;
    private AutoPlayerStatus? _status;
    private ManagerUpdateStatus? _updateStatus;
    private UnityProjectInspection? _editorProject;
    private IReadOnlyList<EditorBridgeInstance> _editorInstances = Array.Empty<EditorBridgeInstance>();
    private EditorBridgeConnectionResult? _editorConnection;
    private TrustedEditorBridgeInstance? _editorTrustedInstance;
    private string _selectedEditorInstanceId = string.Empty;
    private DateTime? _editorMissingSinceUtc;
    private bool _trusted;
    private bool _pollConnectedLastTime;
    private DateTime _nextAutomaticCheatEnableUtc;
    private string _lastAutomaticCheatEnableError = string.Empty;
    private readonly CheatSettingApplyTracker _hotkeyApply = new();
    private string _lastHotkeyApplyError = string.Empty;
    private readonly CheatSettingApplyTracker _catalogPoolApply = new();
    private string _lastCatalogPoolApplyError = string.Empty;
    private readonly HashSet<string> _persistentCheatsApplied = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _persistentCheatErrors = new(StringComparer.Ordinal);
    private DateTime _nextPersistentCheatApplyUtc;
    private bool? _rewardChestBypassAppliedState;
    private DateTime _nextRewardChestBypassApplyUtc;
    private float? _enemyHitFlashAppliedSeconds;
    private DateTime _nextEnemyHitFlashApplyUtc;
    private bool _gameSpeedApplied;
    private bool _gameSpeedAppliedOverride;
    private float _gameSpeedAppliedValue;
    private DateTime _nextGameSpeedApplyUtc;
    private bool? _observedTimeSpeedOverrideActive;
    private float? _observedTimeSpeed;
    private string _observedScene = string.Empty;
    private int _observedSceneHandle;
    private bool? _lastObservedCheatModeEnabled;
    private readonly PollSnapshotGate _pollSnapshotGate = new();
    private long _logSequence;
    private string _connectionLabel = "等待游戏连接";
    private string _connectionReason = string.Empty;
    private Task? _pollTask;

    public DesktopHostEngine(Func<string, object?, Task> emit, CancellationToken lifetime)
        : this(emit, lifetime, ResolveDataRoot())
    {
    }

    internal DesktopHostEngine(Func<string, object?, Task> emit, CancellationToken lifetime, string dataRoot)
    {
        _emit = emit;
        _lifetime = lifetime;
        dataRoot = Path.GetFullPath(dataRoot);
        _settingsStore = new ManagerSettingsStore(Path.Combine(dataRoot, "manager", "settings.json"));
        _installedSessions = new InstalledControlSessionStore(dataRoot);
        _offlineCache = new OfflineDataCache(dataRoot);
        _pollLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _settings = _settingsStore.Load(out string warning);
        _distribution = DistributionLayout.Locate();
        _installer = new BepInExInstaller(_distribution, _configWriter);
        _gameLauncher = new GameLauncher(new ActivationSessionFactory(), _configWriter);
        _updates = new UpdateCoordinator(_distribution);
        _saveBackups = new SaveBackupService(Path.Combine(dataRoot, "save-backups"));
        _editorBridgeInstaller = new UnityProjectBridgeInstaller(_distribution);
        _editorBridgeRegistry = new EditorBridgeRegistry(Path.Combine(dataRoot, "editor-instances"), dataRoot: dataRoot);
        _saveBackups.EnsureBackupRoot(_settings.GameRoot);
        if (!string.IsNullOrWhiteSpace(warning)) AddLog("warn", warning);
    }

    private static string ResolveDataRoot()
    {
        string? overrideRoot = Environment.GetEnvironmentVariable("LOOPSTRUCTOR_AUTOPLAYER_HOST_DATA_ROOT");
        return string.IsNullOrWhiteSpace(overrideRoot)
            ? Protocol.DataRoot
            : Path.GetFullPath(overrideRoot);
    }

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_settings.UnityProjectRoot))
            _editorProject = _editorBridgeInstaller.Inspect(_settings.UnityProjectRoot);
        if (!string.IsNullOrWhiteSpace(_settings.GameRoot))
        {
            try
            {
                await ValidateGameCoreAsync(_settings.GameRoot);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                AddLog("warn", "上次选择的游戏目录当前不可用，请重新选择：" + exception.Message);
            }
        }

        await EmitSnapshotAsync();
        _pollTask = PollLoopAsync(_pollLifetime.Token);
        _ = CheckUpdatesCoreAsync(announce: false);
    }

    public async Task<JToken?> ExecuteAsync(string method, JObject? parameters)
    {
        await _operationGate.WaitAsync(_lifetime);
        try
        {
            return method switch
            {
                "app.getSnapshot" => Serialize(BuildSnapshot()),
                "settings.save" => await SaveSettingsAsync(parameters),
                "game.validate" => await ValidateGameAsync(RequiredString(parameters, "path")),
                "editor.validateProject" => ValidateEditorProject(RequiredString(parameters, "path")),
                "editor.installBridge" => InstallEditorBridge(),
                "editor.uninstallBridge" => UninstallEditorBridge(),
                "editor.listInstances" => ListEditorInstances(),
                "editor.connect" => await ConnectEditorAsync(RequiredString(parameters, "instanceId")),
                "editor.disconnect" => DisconnectEditor(),
                "plugin.install" => await InstallPluginAsync(),
                "plugin.setEnabled" => SetPluginEnabled(parameters?.Value<bool?>("enabled") == true),
                "plugin.uninstall" => UninstallPlugin(),
                "game.launch" => LaunchGame(),
                "connection.refresh" => await RefreshConnectionAsync(),
                "cheat.command" => await SendCheatAsync(parameters),
                "cache.read" => _offlineCache.Read(),
                "flow.readProgress" => ReadFlowProgress(),
                "automation.querySetup" => await QueryAutomationSetupAsync(),
                "automation.start" => await StartAutomationAsync(),
                "automation.pause" => await SendAutomationControlAsync("pause", null),
                "automation.resume" => await SendAutomationControlAsync("resume", null),
                "automation.stop" => await StopAutomationAsync(),
                "update.check" => await CheckUpdatesAsync(),
                "update.inspectProcesses" => InspectUpdateProcesses(),
                "update.closeGame" => await CloseGameForUpdateAsync(),
                "update.apply" => await StartUpdateAsync(parameters?.Value<int?>("desktopProcessId") ?? 0),
                "diagnostics.openEvidence" => OpenEvidenceDirectory(),
                "backups.open" => OpenSaveBackupDirectory(),
                "backups.list" => ListSaveBackups(),
                "backups.restore" => await RestoreSaveBackupAsync(RequiredString(parameters, "backupId")),
                "backups.star" => StarSaveBackup(RequiredString(parameters, "backupId"), OptionalString(parameters, "name")),
                "backups.starActive" => StarActiveSave(OptionalString(parameters, "name")),
                "backups.renameStarred" => RenameStarredSave(RequiredString(parameters, "starredId"), OptionalString(parameters, "name")),
                "backups.deleteStarred" => DeleteStarredSave(RequiredString(parameters, "starredId")),
                "backups.restoreStarred" => await RestoreStarredSaveAsync(RequiredString(parameters, "starredId")),
                "backups.openStarred" => OpenStarredSaveDirectory(),
                "logs.clear" => ClearLogs(),
                _ => throw new InvalidOperationException("Host 不允许调用未知方法：" + method)
            };
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<JToken> SaveSettingsAsync(JObject? parameters)
    {
        ManagerSettings incoming = parameters?.ToObject<ManagerSettings>()
                                   ?? throw new InvalidOperationException("设置内容为空。");
        incoming.GameRoot = _settings.GameRoot;
        incoming.UnityProjectRoot = _settings.UnityProjectRoot;
        incoming.GitHubOwner = _settings.GitHubOwner;
        incoming.GitHubRepository = _settings.GitHubRepository;
        incoming.ProfileName = string.IsNullOrWhiteSpace(incoming.ProfileName)
            ? "player-default"
            : incoming.ProfileName.Trim();
        if (!Enum.IsDefined(incoming.GameMode)) incoming.GameMode = AutomationGameMode.Common;
        if (!Enum.IsDefined(incoming.DecisionPriority))
            incoming.DecisionPriority = AutomationDecisionPriority.CatapultPoints;
        incoming.SpeedState = Math.Clamp(incoming.SpeedState, 0, 2);
        incoming.MaxRunMinutes = Math.Clamp(incoming.MaxRunMinutes, 5, 480);
        incoming.CharacterCfgIndex = Math.Max(-1, incoming.CharacterCfgIndex);
        incoming.NormalizeUpdateSource();
        _settings = incoming;
        _settingsStore.Save(_settings);
        await ObserveSaveBackupsAsync(null);
        ResetCheatApplicationMarkers();
        await ApplyGameHotkeysAsync();
        await ApplyCatalogPoolModeAsync();
        await ApplyPersistentCheatsAsync();
        await EmitSnapshotAsync();
        return Serialize(_settings);
    }

    private async Task<JToken> ValidateGameAsync(string root)
    {
        await ValidateGameCoreAsync(root);
        await EmitSnapshotAsync();
        return Serialize(new { validation = _game, plugin = _pluginStatus });
    }

    private async Task ValidateGameCoreAsync(string root)
    {
        ClearEditorTarget();
        ResetSession();
        GameInstallValidation validation = await _validator.ValidateAsync(root, _lifetime);
        if (!validation.IsValid)
        {
            _game = null;
            _pluginStatus = null;
            ResetSession();
            string message = validation.Errors.FirstOrDefault() ?? "游戏构建验证失败。";
            AddLog("error", message);
            throw new InvalidOperationException(message);
        }

        _game = validation;
        _settings.GameRoot = validation.GameRoot;
        _settingsStore.Save(_settings);
        RefreshPluginStatus();
        AddLog("safe", $"已验证 Skyspine {Display(validation.ProductVersion)} / {ShortHash(validation.AssemblySha256)}。");
        foreach (string warning in validation.Warnings) AddLog("warn", warning);
        if (_pluginStatus?.State == PluginState.Enabled) PrepareInstalledSession(selectProfile: false);
    }

    private JToken ValidateEditorProject(string root)
    {
        UnityProjectInspection inspection = _editorBridgeInstaller.Inspect(root);
        if (!string.IsNullOrWhiteSpace(_selectedEditorInstanceId)
            && (_editorProject == null || !SamePath(_editorProject.Path, inspection.Path)))
        {
            ClearEditorTarget();
            ResetSession();
            if (_pluginStatus?.State == PluginState.Enabled) PrepareInstalledSession(selectProfile: false);
        }
        _editorProject = inspection;
        if (!inspection.Valid) throw new InvalidOperationException(inspection.Message);
        _settings.UnityProjectRoot = inspection.Path;
        _settingsStore.Save(_settings);
        AddLog("safe", $"已验证 Unity 工程 {inspection.UnityVersion}：{inspection.Path}");
        _ = EmitSnapshotAsync();
        return Serialize(inspection);
    }

    private JToken InstallEditorBridge()
    {
        string projectRoot = RequireEditorProject();
        EditorBridgeOperationResult result = _editorBridgeInstaller.Install(projectRoot);
        _editorProject = result.Inspection ?? _editorBridgeInstaller.Inspect(projectRoot);
        AddLog(result.Success ? "success" : "error", result.Message);
        _ = EmitSnapshotAsync();
        return Serialize(result);
    }

    private JToken UninstallEditorBridge()
    {
        string projectRoot = RequireEditorProject();
        EditorBridgeOperationResult result = _editorBridgeInstaller.Uninstall(projectRoot);
        _editorProject = result.Inspection ?? _editorBridgeInstaller.Inspect(projectRoot);
        if (result.Success)
        {
            ClearEditorTarget();
            ResetSession();
            if (_pluginStatus?.State == PluginState.Enabled) PrepareInstalledSession(selectProfile: false);
        }
        AddLog(result.Success ? "success" : "error", result.Message);
        _ = EmitSnapshotAsync();
        return Serialize(result);
    }

    private JToken ListEditorInstances()
    {
        _editorInstances = _editorBridgeRegistry.ListInstances();
        _ = EmitSnapshotAsync();
        return Serialize(_editorInstances);
    }

    private async Task<JToken> ConnectEditorAsync(string instanceId)
    {
        if (!_editorBridgeRegistry.TryGetTrusted(instanceId, out TrustedEditorBridgeInstance instance, out string error))
            throw new InvalidOperationException(error);
        if (_editorProject == null || !_editorProject.Valid || !SamePath(_editorProject.Path, instance.ProjectPath))
            throw new InvalidOperationException("该 Unity Editor 实例不属于当前选择的 Unity 工程。");
        EditorBridgeConnectionResult connection = await _editorBridgeClient.ConnectAsync(instance, _lifetime);
        if (!connection.Success) throw new InvalidOperationException(connection.Message);
        ResetSession();
        _selectedEditorInstanceId = instance.InstanceId;
        _editorTrustedInstance = instance;
        _editorConnection = connection;
        _editorMissingSinceUtc = null;
        _connectionLabel = connection.RuntimeReady ? "正在验证 Unity Editor Play Mode" : "Editor 已连接 · 未进入 Play Mode";
        _connectionReason = connection.Message;
        if (connection.RuntimeReady) TrustEditor(instance, connection);
        await EmitSnapshotAsync();
        return Serialize(connection);
    }

    private JToken DisconnectEditor()
    {
        ClearEditorTarget();
        ResetSession();
        if (_pluginStatus?.State == PluginState.Enabled) PrepareInstalledSession(selectProfile: false);
        _ = EmitSnapshotAsync();
        return Serialize(new { success = true, message = "Unity Editor 已断开。" });
    }

    private async Task<JToken> InstallPluginAsync()
    {
        GameInstallValidation game = RequireGame();
        PluginOperationResult result = await _installer.InstallAsync(game, _lifetime);
        RefreshPluginStatus();
        if (result.Success) PrepareInstalledSession(selectProfile: true);
        AddLog(result.Success ? "success" : "error", result.Message);
        await EmitSnapshotAsync();
        return Serialize(result);
    }

    private JToken SetPluginEnabled(bool enabled)
    {
        GameInstallValidation game = RequireGame();
        PluginOperationResult result = _installer.SetEnabled(game.GameRoot, enabled);
        RefreshPluginStatus();
        if (result.Success && enabled) PrepareInstalledSession(selectProfile: false);
        if (result.Success && !enabled) ResetSession();
        AddLog(result.Success ? "success" : "error", result.Message);
        _ = EmitSnapshotAsync();
        return Serialize(result);
    }

    private JToken UninstallPlugin()
    {
        GameInstallValidation game = RequireGame();
        PluginOperationResult result = _installer.Uninstall(game.GameRoot);
        if (result.Success)
        {
            _installedSessions.Delete(game.GameRoot);
            ResetSession();
        }
        RefreshPluginStatus();
        AddLog(result.Success ? "success" : "error", result.Message);
        _ = EmitSnapshotAsync();
        return Serialize(result);
    }

    private JToken LaunchGame()
    {
        GameInstallValidation game = RequireGame();
        if (_pluginStatus?.State != PluginState.Enabled)
            throw new InvalidOperationException("启动前必须安装并启用插件。");

        IReadOnlyList<int> running = FindRunningGameProcesses(game.ExecutablePath);
        if (running.Count > 1)
            throw new InvalidOperationException("检测到多个相同目录的 Skyspine 游戏进程，请只保留一个。");
        if (running.Count == 1)
        {
            PrepareInstalledSession(selectProfile: false);
            BindProcess(running[0]);
            AddLog("info", $"游戏已运行（PID {running[0]}），正在连接现有进程。");
            _ = EmitSnapshotAsync();
            return Serialize(new { success = true, processId = running[0], attached = true });
        }

        ActivationSession installed = _installedSessions.Ensure(game, _settings.ProfileName, selectProfile: true);
        GameLaunchResult result = _gameLauncher.Launch(game, installed);
        if (!result.Success || result.Session == null)
            throw new InvalidOperationException(result.Message);
        AdoptSession(result.Session, includeExistingLog: true);
        _connectionLabel = "正在等待插件握手";
        AddLog("info", result.Message);
        _ = EmitSnapshotAsync();
        return Serialize(new { success = true, processId = result.Session.ProcessId, attached = false });
    }

    private async Task<JToken> RefreshConnectionAsync()
    {
        await PollOnceAsync();
        await EmitSnapshotAsync();
        return Serialize(BuildSnapshot());
    }

    private async Task<JToken> SendCheatAsync(JObject? parameters)
    {
        string command = RequiredString(parameters, "command");
        if (!CheatCommands.All.Contains(command, StringComparer.Ordinal))
            throw new InvalidOperationException("该作弊命令不在 Host 白名单中。");
        bool editor = !string.IsNullOrWhiteSpace(_selectedEditorInstanceId);
        if ((editor && (!_trusted || _editorTrustedInstance == null))
            || (!editor && (!_trusted || _session == null)))
            throw new InvalidOperationException("尚未与当前游戏建立安全连接。");

        JObject? arguments = parameters?["arguments"] as JObject;
        PipeCallResult call = editor
            ? await _editorBridgeClient.SendCheatAsync(_editorTrustedInstance!, command, arguments, _lifetime)
            : await _pipeClient.SendCheatAsync(_session!, command, arguments, _lifetime);
        if (!call.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = call.Error;
            bool unknown = call.RequestMayHaveExecuted && CheatCommands.IsMutationCommand(command);
            string error = unknown
                ? "命令可能已经执行，但结果尚未确认；为避免重复写入，请重新连接后先读取状态。"
                : call.Error;
            AddLog("error", error);
            await EmitSnapshotAsync();
            throw new InvalidOperationException(error);
        }

        ControlResponse response = call.Response!;
        if (editor)
        {
            if (response.Data != null) ApplyEditorState(response.Data);
            if (response.Success && CheatCommands.IsMutationCommand(command) && _status != null)
            {
                _status.CheatUsed = true;
                _status.CheatActionCount++;
            }
            response.Status = _status;
        }
        if (response.Status != null) _status = response.Status;
        ObserveStatusTransitions(_status);
        ObserveCheatData(response.Data);
        if (response.Success && string.Equals(command, CheatCommands.SetEnabled, StringComparison.Ordinal))
            ResetCheatApplicationMarkers();
        if (response.Data != null) InlineVerifiedCatalogIcons(response.Data);
        if (response.Success && response.Data != null && CacheableCheatQueries.Contains(command))
            RecordOfflineCache(command, response.Data, editor);
        if (!response.Success || !string.Equals(command, CheatCommands.QueryState, StringComparison.Ordinal))
            AddLog(response.Success ? "cheat" : "error", response.Message);
        await EmitSnapshotAsync();
        return Serialize(response);
    }

    private void RecordOfflineCache(string entryName, JToken data, bool editor)
    {
        if (editor)
        {
            TrustedEditorBridgeInstance? instance = _editorTrustedInstance;
            _offlineCache.Record(
                "editor",
                _editorProject?.Path ?? _settings.UnityProjectRoot,
                (instance?.InstanceId ?? string.Empty) + ":" + (instance?.ProcessId ?? 0).ToString(CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(instance?.GameVersion)
                    ? _editorProject?.UnityVersion ?? string.Empty
                    : instance!.GameVersion,
                instance?.AssemblySha256 ?? string.Empty,
                entryName,
                data);
            return;
        }

        string sessionKey = _session?.ProcessInstanceId ?? string.Empty;
        if (sessionKey.Length == 0) sessionKey = _session?.TicketPath ?? string.Empty;
        _offlineCache.Record(
            "game",
            _game?.GameRoot ?? _settings.GameRoot,
            sessionKey,
            _game?.ProductVersion ?? string.Empty,
            _game?.AssemblySha256 ?? string.Empty,
            entryName,
            data);
    }

    /// <summary>
    /// 只读当前流程档（PlayerFlow/slot_*/profile.json），供“流程测试”页核对教程死亡、
    /// 副官解锁、设施升级与无尽/排行榜解锁。路径始终取自 Host 已校验的运行状态，
    /// 不接受渲染进程传入任意路径。
    /// </summary>
    private JToken ReadFlowProgress()
    {
        if (!_trusted)
            throw new InvalidOperationException("尚未与当前游戏建立安全连接。");

        string saveRoot = _status?.ActiveSaveRoot?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(saveRoot))
        {
            return Serialize(new
            {
                available = false,
                saveRoot = string.Empty,
                profilePath = string.Empty,
                lastWriteUtc = (DateTime?)null,
                reason = "游戏尚未上报当前流程存档目录；进入基地或开始一局后再刷新。",
                progress = (FlowProgressSnapshot?)null
            });
        }

        string profilePath = Path.Combine(saveRoot, FlowProgressFileReader.ProfileFileName);
        FlowProgressFileResult result = FlowProgressFileReader.TryRead(profilePath);
        JToken payload = Serialize(new
        {
            available = result.Available,
            saveRoot,
            profilePath = result.ProfilePath,
            lastWriteUtc = result.LastWriteUtc,
            reason = result.Reason,
            progress = result.Progress
        });
        if (result.Available)
        {
            RecordOfflineCache(
                "flow.readProgress",
                payload,
                editor: !string.IsNullOrWhiteSpace(_selectedEditorInstanceId));
        }
        return payload;
    }

    private async Task<JToken> StopAutomationAsync()
    {
        return await SendAutomationControlAsync("stop", null);
    }

    private async Task<JToken> QueryAutomationSetupAsync()
    {
        ControlResponse response = await QueryAutomationSetupCoreAsync();
        if (response.Success && response.Data != null)
            RecordOfflineCache("automation.querySetup", response.Data, editor: false);
        return Serialize(response);
    }

    private async Task<ControlResponse> QueryAutomationSetupCoreAsync()
    {
        if (!string.IsNullOrWhiteSpace(_selectedEditorInstanceId))
            throw new InvalidOperationException("Unity Editor 连接仅提供 QA 运行控制；自动游玩请连接 Player 构建。");
        if (!_trusted || _session == null)
            throw new InvalidOperationException("连接游戏后才能读取可玩的模式和角色。");
        PipeCallResult call = await _pipeClient.QueryAutomationSetupAsync(_session, _lifetime);
        if (!call.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = call.Error;
            await EmitSnapshotAsync();
            throw new InvalidOperationException(call.Error);
        }
        ControlResponse response = call.Response
                                   ?? throw new InvalidOperationException("插件没有返回自动游玩配置。");
        if (!response.Success || response.Data == null)
            throw new InvalidOperationException(response.Message ?? "当前无法读取自动游玩配置。");
        if (response.Status != null) _status = response.Status;
        ObserveStatusTransitions(_status);
        return response;
    }

    private async Task<JToken> StartAutomationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_selectedEditorInstanceId))
            throw new InvalidOperationException("Unity Editor 连接仅提供 QA 运行控制；自动游玩请连接 Player 构建。");
        RunControlAvailability availability = RunControlAvailability.From(_trusted, _status);
        if (!availability.CanStart)
            throw new InvalidOperationException(BuildUnavailableAutomationMessage("开始"));

        AutomationRunOptions options = await BuildAutomationRunOptionsAsync();
        return await SendAutomationControlAsync("start", options);
    }

    private async Task<AutomationRunOptions> BuildAutomationRunOptionsAsync()
    {
        AutomationRunOptions options = new()
        {
            Mode = _settings.GameMode,
            GameSpeedControlVersion = AutoPlayerGameSpeed.CurrentOptionsVersion,
            OverrideGameSpeed = _settings.OverrideGameSpeed,
            SpeedState = Math.Clamp(_settings.SpeedState, 0, 2),
            MaxRunMinutes = Math.Clamp(_settings.MaxRunMinutes, 5, 480),
            ContinueExistingProfile = _settings.ContinueExistingProfile,
            SkipStory = _settings.SkipStory,
            DecisionPriority = Enum.IsDefined(_settings.DecisionPriority)
                ? _settings.DecisionPriority
                : AutomationDecisionPriority.CatapultPoints
        };
        if (_settings.ContinueExistingProfile) return options;

        ControlResponse setup = await QueryAutomationSetupCoreAsync();
        JArray modes = setup.Data?["modes"] as JArray ?? new JArray();
        JObject? selectedMode = modes.OfType<JObject>().FirstOrDefault(item =>
            ParseAutomationMode(item.Value<string>("mode")) == _settings.GameMode);
        if (selectedMode?.Value<bool?>("available") != true)
        {
            string reason = selectedMode?.Value<string>("reason") ?? "当前游戏没有提供该模式的可玩入口。";
            throw new InvalidOperationException(reason);
        }

        if (_settings.GameMode == AutomationGameMode.Common)
        {
            JObject[] characters = (setup.Data?["characters"] as JArray)?.OfType<JObject>().ToArray()
                                   ?? Array.Empty<JObject>();
            JObject? character = characters.FirstOrDefault(item =>
                                     item.Value<int?>("cfgIndex") == _settings.CharacterCfgIndex)
                                 ?? characters.FirstOrDefault();
            if (character == null)
                throw new InvalidOperationException("当前游戏没有已解锁且可开始新游戏的角色。");
            options.CharacterIndex = character.Value<int?>("runtimeIndex") ?? 0;
            options.DifficultyIndex = character.Value<int?>("difficultyIndex") ?? 0;
            options.SuperModuleIndex = character.Value<int?>("superModuleIndex") ?? 0;
            int cfgIndex = character.Value<int?>("cfgIndex") ?? -1;
            if (_settings.CharacterCfgIndex != cfgIndex)
            {
                _settings.CharacterCfgIndex = cfgIndex;
                _settingsStore.Save(_settings);
            }
        }
        return options;
    }

    private async Task<JToken> SendAutomationControlAsync(string command, AutomationRunOptions? options)
    {
        if (!string.IsNullOrWhiteSpace(_selectedEditorInstanceId))
            throw new InvalidOperationException("Unity Editor 连接仅提供 QA 运行控制；自动游玩请连接 Player 构建。");
        if (!_trusted || _session == null)
            throw new InvalidOperationException("尚未与当前游戏建立安全连接。");

        RunControlAvailability availability = RunControlAvailability.From(true, _status);
        bool allowed = command switch
        {
            "start" => availability.CanStart,
            "pause" => availability.CanPause,
            "resume" => availability.CanResume,
            "stop" => availability.CanStop,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException(BuildUnavailableAutomationMessage(command));

        PipeCallResult call = command switch
        {
            "start" => await _pipeClient.StartAsync(_session, options!, _lifetime),
            "pause" => await _pipeClient.PauseAsync(_session, _lifetime),
            "resume" => await _pipeClient.ResumeAsync(_session, _lifetime),
            "stop" => await _pipeClient.StopAsync(_session, _lifetime),
            _ => throw new InvalidOperationException("不支持的自动游玩命令。")
        };
        if (!call.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = call.Error;
            await EmitSnapshotAsync();
            throw new InvalidOperationException(call.Error);
        }
        if (call.Response?.Status != null) _status = call.Response.Status;
        ObserveStatusTransitions(_status);
        AddLog(call.Response?.Success == true ? "success" : "error", call.Response?.Message ?? "自动游玩命令没有返回结果。");
        await EmitSnapshotAsync();
        return Serialize(call.Response ?? new ControlResponse { Success = false, Message = "插件没有返回响应。" });
    }

    private string BuildUnavailableAutomationMessage(string command)
    {
        if (!_trusted) return "尚未与当前游戏建立安全连接。";
        if (_status?.NeedsProcessRestart == true) return "当前游戏进程需要重启后才能开始新的自动游玩。";
        if (_status?.BaseGodModeEnabled == true || _status?.MapSkipEnabled == true)
            return "请先关闭基地无敌和地图节点自由跳转，再开始自动游玩。";
        return $"当前运行状态不允许{command}自动游玩。";
    }

    private static AutomationGameMode ParseAutomationMode(string? value) =>
        string.Equals(value, "random", StringComparison.OrdinalIgnoreCase)
            ? AutomationGameMode.Random
            : AutomationGameMode.Common;

    private async Task<JToken> CheckUpdatesAsync()
    {
        await CheckUpdatesCoreAsync(announce: true);
        return Serialize(_updateStatus!);
    }

    private async Task CheckUpdatesCoreAsync(bool announce)
    {
        ManagerUpdateStatus status = await _updates.CheckAsync(_settings, _lifetime);
        _updateStatus = status;
        if (announce || status.UpdateAvailable) AddLog(status.Success ? "info" : "warn", status.Message);
        await EmitSnapshotAsync();
    }

    private JToken InspectUpdateProcesses()
    {
        int[] processIds = FindUpdateGameProcesses();
        return Serialize(new { gameRunning = processIds.Length > 0, processIds });
    }

    private async Task<JToken> CloseGameForUpdateAsync()
    {
        GameInstallValidation game = RequireGame();
        IReadOnlyList<IUpdateGameProcess> processes = GameUpdateShutdownCoordinator.FindRunning(game.ExecutablePath);
        try
        {
            GameUpdateShutdownResult result = await _gameUpdateShutdown.RequestCloseAndWaitAsync(
                processes,
                TimeSpan.FromSeconds(30),
                _lifetime);
            AddLog(result.Success ? "success" : "error", result.Message);
            return Serialize(result);
        }
        finally
        {
            foreach (IUpdateGameProcess process in processes) process.Dispose();
        }
    }

    private async Task<JToken> StartUpdateAsync(int desktopProcessId)
    {
        int? gameProcessId = FindUpdateGameProcesses().Cast<int?>().FirstOrDefault();
        (bool success, string message) = await _updates.StartApplyAsync(
            _settings,
            gameProcessId,
            desktopProcessId,
            _lifetime);
        if (!success) throw new InvalidOperationException(message);
        AddLog("info", message);
        _ = _emit("updateStarted", new { message });
        return Serialize(new { success, message });
    }

    private JToken OpenEvidenceDirectory()
    {
        string? path = _status?.EvidenceDirectory;
        if (string.IsNullOrWhiteSpace(path)) path = _status?.ArtifactDirectory;
        if (string.IsNullOrWhiteSpace(path)) path = _hello?.ArtifactRoot;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            throw new InvalidOperationException("当前没有可打开的证据目录。");
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.GetFullPath(path) }, UseShellExecute = false });
        return Serialize(new { path });
    }

    private JToken OpenSaveBackupDirectory()
    {
        string path = _saveBackups.EnsureBackupRoot(_settings.GameRoot);
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            ArgumentList = { path },
            UseShellExecute = false
        });
        return Serialize(new { path });
    }

    private JToken ListSaveBackups()
    {
        string gameRoot = _game?.GameRoot ?? _settings.GameRoot;
        IReadOnlyList<SaveBackupEntry> backups = _saveBackups.ListBackups(gameRoot, _lifetime);
        IReadOnlyList<StarredSaveEntry> starred = _saveBackups.ListStarredSaves(_lifetime);
        return Serialize(new
        {
            backups,
            starred,
            status = _saveBackups.Snapshot(
                _settings.AutomaticSaveBackupEnabled,
                _settings.MaximumSaveBackups)
        });
    }

    private JToken StarSaveBackup(string backupId, string? name)
    {
        string gameRoot = _game?.GameRoot ?? _settings.GameRoot;
        StarredSaveEntry starred = _saveBackups.StarBackup(gameRoot, backupId, name, _lifetime);
        AddLog("success", $"已把 {backupId} 保存为星标存档「{starred.Name}」，它不会被自动清理。", emit: false);
        return Serialize(new
        {
            success = true,
            starred,
            backups = _saveBackups.ListBackups(gameRoot, _lifetime),
            starredSaves = _saveBackups.ListStarredSaves(_lifetime)
        });
    }

    private JToken StarActiveSave(string? name)
    {
        GameInstallValidation game = RequireGame();
        string activeSaveRoot = _status?.ActivationMode == AutoPlayerActivationMode.ResidentPlayer
            ? _status.ActiveSaveRoot
            : string.Empty;
        if (string.IsNullOrWhiteSpace(activeSaveRoot))
            throw new InvalidOperationException("当前没有正在使用的玩家存档，无法立即创建星标存档。");
        StarredSaveEntry starred = _saveBackups.StarActiveSave(
            game.GameRoot,
            name,
            activeSaveRoot,
            _status?.CurrentChapter ?? 0,
            0,
            _lifetime);
        AddLog("success", $"已把当前存档保存为星标存档「{starred.Name}」，它不会被自动清理。", emit: false);
        return Serialize(new
        {
            success = true,
            starred,
            backups = _saveBackups.ListBackups(game.GameRoot, _lifetime),
            starredSaves = _saveBackups.ListStarredSaves(_lifetime)
        });
    }

    private JToken RenameStarredSave(string starredId, string? name)
    {
        StarredSaveEntry starred = _saveBackups.RenameStarred(starredId, name);
        return Serialize(new
        {
            success = true,
            starred,
            starredSaves = _saveBackups.ListStarredSaves(_lifetime)
        });
    }

    private JToken DeleteStarredSave(string starredId)
    {
        _saveBackups.DeleteStarred(starredId);
        AddLog("backup", $"已删除星标存档 {starredId}。", emit: false);
        return Serialize(new
        {
            success = true,
            starredSaves = _saveBackups.ListStarredSaves(_lifetime)
        });
    }

    private JToken OpenStarredSaveDirectory()
    {
        string path = _saveBackups.EnsureStarredRoot();
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            ArgumentList = { path },
            UseShellExecute = false
        });
        return Serialize(new { path });
    }

    private async Task<JToken> RestoreSaveBackupAsync(string backupId)
    {
        EnsureRestoreSupportedOnCurrentTarget();
        GameInstallValidation game = RequireGame();
        string activeSaveRoot = _status?.ActivationMode == AutoPlayerActivationMode.ResidentPlayer
            ? _status.ActiveSaveRoot
            : string.Empty;
        SaveRestorePlan plan = _saveBackups.CreateRestorePlan(game.GameRoot, backupId, activeSaveRoot);
        return await RestorePlanAsync(plan, game);
    }

    private async Task<JToken> RestoreStarredSaveAsync(string starredId)
    {
        EnsureRestoreSupportedOnCurrentTarget();
        GameInstallValidation game = RequireGame();
        string activeSaveRoot = _status?.ActivationMode == AutoPlayerActivationMode.ResidentPlayer
            ? _status.ActiveSaveRoot
            : string.Empty;
        SaveRestorePlan plan = _saveBackups.CreateStarredRestorePlan(game.GameRoot, starredId, activeSaveRoot);
        return await RestorePlanAsync(plan, game);
    }

    private void EnsureRestoreSupportedOnCurrentTarget()
    {
        if (string.IsNullOrWhiteSpace(_selectedEditorInstanceId)) return;
        throw new InvalidOperationException(
            "Unity Editor 连接下不能一键读档：读档会覆盖真实存档，而且无法自动关闭 Play Mode 再重启。"
            + "请改用 Player 连接读档，或退出 Play Mode 后手动替换存档。");
    }

    private async Task<JToken> RestorePlanAsync(SaveRestorePlan plan, GameInstallValidation game)
    {        IReadOnlyList<IUpdateGameProcess> processes = GameUpdateShutdownCoordinator.FindRunning(game.ExecutablePath);
        try
        {
            GameUpdateShutdownResult shutdown = await _gameUpdateShutdown.RequestCloseAndWaitAsync(
                processes,
                TimeSpan.FromSeconds(30),
                _lifetime);
            if (!shutdown.Success) throw new InvalidOperationException(shutdown.Message.Replace("更新", "读档", StringComparison.Ordinal));
        }
        finally
        {
            foreach (IUpdateGameProcess process in processes) process.Dispose();
        }

        ResetSession();
        SaveRestoreResult restored = await _saveBackups.RestoreAsync(plan, _lifetime);
        bool gameRestarted = false;
        string message = restored.Message;
        if (_settings.RestartGameAfterRestore)
        {
            try
            {
                LaunchGame();
                gameRestarted = true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                message = $"已恢复 {restored.BackupId}，但游戏未能自动启动：{exception.Message}";
            }
        }
        else
        {
            message = $"已恢复 {restored.BackupId}，按当前设置没有重启游戏。";
        }

        AddLog(gameRestarted ? "success" : "warn", message);
        await EmitSnapshotAsync();
        return Serialize(new
        {
            success = true,
            restored.BackupId,
            restored.TargetDirectory,
            gameRestarted,
            message,
            backups = _saveBackups.ListBackups(game.GameRoot, _lifetime),
            starredSaves = _saveBackups.ListStarredSaves(_lifetime)
        });
    }

    private async Task ObserveSaveBackupsAsync(AutoPlayerStatus? status)
    {
        try
        {
            string? message = await _saveBackups.ObserveAsync(
                status,
                _settings,
                _game?.GameRoot ?? _settings.GameRoot,
                _lifetime);
            if (!string.IsNullOrWhiteSpace(message)) AddLog("backup", message, emit: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog("warn", "自动备份暂时无法完成：" + exception.Message, emit: false);
        }
    }

    private JToken ClearLogs()
    {
        _logs.Clear();
        _logSequence++;
        _ = EmitSnapshotAsync();
        return Serialize(new { success = true });
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(850));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            if (!await _operationGate.WaitAsync(0, cancellationToken)) continue;
            try
            {
                await PollOnceAsync();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AddLog("error", "后台连接检查失败：" + exception.Message);
            }
            finally
            {
                _operationGate.Release();
            }
        }
    }

    private async Task PollOnceAsync()
    {
        // 游戏目录被移动/删除（换新版本构建）后，缓存的验证结果会让界面一直显示“已验证”，
        // 而存档、插件和备份都还指着旧目录。这里主动失效并提示重新选择。
        if (_game != null && !Directory.Exists(_game.GameRoot))
        {
            AddLog("warn", "原来选择的游戏目录已不存在，请重新选择游戏目录。");
            _game = null;
            _pluginStatus = null;
            ResetSession();
            _connectionLabel = "等待选择游戏";
            _connectionReason = "原游戏目录已被移动或删除。";
            await EmitPollSnapshotIfChangedAsync();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_selectedEditorInstanceId))
        {
            await PollEditorAsync();
            if (_trusted && _editorTrustedInstance != null)
            {
                await EnsureDefaultCheatEnabledAsync();
                await ApplyGameHotkeysAsync();
                await ApplyCatalogPoolModeAsync();
                await ApplyPersistentCheatsAsync();
            }
            await EmitPollSnapshotIfChangedAsync();
            return;
        }

        if (_game == null || _pluginStatus?.State != PluginState.Enabled)
        {
            if (_game == null)
            {
                _connectionLabel = "等待选择游戏";
            }
            else
            {
                _connectionLabel = "插件未启用";
                _connectionReason = string.Empty;
            }
            if (_trusted || _hello != null || _status != null)
            {
                InvalidateTrust();
                if (_session != null) _session.ProcessId = null;
            }
            await EmitPollSnapshotIfChangedAsync();
            return;
        }

        PrepareInstalledSession(selectProfile: false, replaceExisting: false);
        if (_session == null)
        {
            await EmitPollSnapshotIfChangedAsync();
            return;
        }
        IReadOnlyList<int> processes = FindRunningGameProcesses(_game.ExecutablePath);
        if (processes.Count != 1)
        {
            if (processes.Count > 1)
            {
                _connectionLabel = "检测到多个游戏进程";
                _connectionReason = "请只保留一个相同目录的 Skyspine 进程。";
            }
            else
            {
                _connectionLabel = "等待游戏连接";
                _connectionReason = string.Empty;
            }
            InvalidateTrust();
            _session.ProcessId = null;
            await EmitPollSnapshotIfChangedAsync();
            return;
        }

        if (_session.ProcessId != processes[0])
        {
            InvalidateTrust();
            BindProcess(processes[0]);
        }

        foreach (string line in _logTail.ReadAvailable(120)) AddLog("game", line, emit: false);
        // 未勾选 Development Build 的游戏包不会在游戏内显示报错，插件单独落了这份失败现场。
        foreach (string line in _gameErrorTail.ReadAvailable(120))
        {
            AddLog("error", line.StartsWith('[') ? "游戏包报错 " + line : "　" + line, emit: false);
        }

        await PollPipeSessionAsync();
        await EmitPollSnapshotIfChangedAsync();
    }

    private async Task PollEditorAsync()
    {
        _editorInstances = _editorBridgeRegistry.ListInstances();
        if (!_editorBridgeRegistry.TryGetTrusted(
                _selectedEditorInstanceId,
                out TrustedEditorBridgeInstance instance,
                out _))
        {
            // 编译/域重载期间 Editor Bridge 会短暂停止心跳；同一 PID 重载后会以 editor-<pid> 重新登记。
            // 这里保留选中的实例等待自动重连，只有用户显式断开、改选目标或切换工程时才清空。
            if (_editorMissingSinceUtc == null)
            {
                _editorMissingSinceUtc = DateTime.UtcNow;
                AddLog("warn", "Unity Editor Bridge 暂时不可用（可能正在编译或域重载），正在等待其恢复后自动重连。", emit: false);
            }
            InvalidateTrust();
            _editorConnection = new EditorBridgeConnectionResult
            {
                InstanceId = _selectedEditorInstanceId,
                Message = "Unity Editor Bridge 正在重新加载或已断开。"
            };
            _connectionLabel = "等待 Unity Editor Bridge";
            _connectionReason = _editorConnection.Message;
            return;
        }

        _editorMissingSinceUtc = null;
        EditorBridgeConnectionResult connection = await _editorBridgeClient.ConnectAsync(instance, _lifetime);
        _editorConnection = connection;
        if (!connection.Success)
        {
            InvalidateTrust();
            _connectionLabel = "Unity Editor Bridge 无响应";
            _connectionReason = connection.Message;
            return;
        }

        bool sessionChanged = _editorTrustedInstance == null
                              || !string.Equals(_editorTrustedInstance.Token, instance.Token, StringComparison.Ordinal)
                              || !string.Equals(_editorTrustedInstance.AssemblySha256, instance.AssemblySha256, StringComparison.OrdinalIgnoreCase);
        _editorTrustedInstance = instance;
        if (sessionChanged)
        {
            _status = null;
            ResetCheatApplicationMarkers();
            ResetCheatObservation();
        }
        if (!connection.RuntimeReady)
        {
            InvalidateTrust();
            _connectionLabel = "Editor 已连接 · 未进入 Play Mode";
            _connectionReason = connection.Message;
            return;
        }

        bool wasTrusted = _trusted;
        try
        {
            TrustEditor(instance, connection);
        }
        catch (InvalidOperationException exception)
        {
            InvalidateTrust();
            _connectionLabel = "Unity Editor 安全验证未通过";
            _connectionReason = exception.Message;
            return;
        }
        if (sessionChanged || !wasTrusted)
            AddLog("safe", "Editor Bridge、Unity 进程和 Assembly-CSharp 指纹已经交叉验证。", emit: false);
        // 每次轮询都把 Play Mode 里正在写的存档根与章-关写回状态：自动备份服务只认这三项。
        if (_status != null) connection.ApplyRunStatus(_status);
        ObserveStatusTransitions(_status);
    }

    private async Task PollPipeSessionAsync()
    {
        if (_session == null) return;
        PipeCallResult call = !_trusted || _hello == null
            ? await _pipeClient.HelloAsync(_session, _lifetime)
            : await _pipeClient.StatusAsync(_session, _lifetime);
        if (!call.TransportSuccess)
        {
            bool wasTrusted = _trusted;
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = call.Error;
            if (wasTrusted || _pollConnectedLastTime) AddLog("warn", "插件连接已中断，正在自动重新握手。");
            _pollConnectedLastTime = false;
            return;
        }

        ControlResponse response = call.Response!;
        if (!response.Success)
        {
            InvalidateTrust();
            _connectionLabel = "插件拒绝连接";
            _connectionReason = response.Message;
            return;
        }

        if (response.Hello != null && !_trusted)
        {
            if (!ValidateHello(response.Hello, out string error))
            {
                _connectionLabel = "安全验证未通过";
                _connectionReason = error;
                return;
            }

            _hello = response.Hello;
            _trusted = true;
            _session.ProcessId = _hello.GameProcessId;
            _session.ProcessInstanceId = _hello.ProcessInstanceId;
            _connectionLabel = "游戏已安全连接";
            _connectionReason = string.Empty;
            if (!_pollConnectedLastTime) AddLog("safe", "插件、游戏进程路径和程序集指纹已经交叉验证。");
            _pollConnectedLastTime = true;
        }
        if (response.Status != null) _status = response.Status;
        ObserveStatusTransitions(_status);
        await ObserveSaveBackupsAsync(_status);
        await EnsureDefaultCheatEnabledAsync();
        await ApplyGameHotkeysAsync();
        await ApplyCatalogPoolModeAsync();
        await ApplyPersistentCheatsAsync();
    }

    private async Task EnsureDefaultCheatEnabledAsync()
    {
        if (IsEditorCheatChannel) return;
        if (!_trusted || _session == null || DateTime.UtcNow < _nextAutomaticCheatEnableUtc) return;
        // 心跳超时或手动关闭后插件会自行关闭作弊；不能再被已经过期的 hello 标志挡住自动重开。
        bool available = _status != null ? _status.CheatAvailable : _hello?.CheatAvailable == true;
        bool authorized = _status != null ? _status.CheatSessionAuthorized : _hello?.CheatSessionAuthorized == true;
        bool enabled = _status != null ? _status.CheatModeEnabled : _hello?.CheatModeEnabled == true;
        if (!available || !authorized || enabled) return;

        _nextAutomaticCheatEnableUtc = DateTime.UtcNow.AddSeconds(5);
        PipeCallResult call = await _pipeClient.SendCheatAsync(
            _session,
            CheatCommands.SetEnabled,
            new JObject { ["enabled"] = true },
            _lifetime);
        if (!call.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = call.Error;
            return;
        }

        ControlResponse response = call.Response!;
        if (response.Status != null) _status = response.Status;
        ObserveStatusTransitions(_status);
        if (response.Success)
        {
            if (_hello != null) _hello.CheatModeEnabled = true;
            _lastAutomaticCheatEnableError = string.Empty;
            _lastObservedCheatModeEnabled = true;
            ResetCheatApplicationMarkers();
            AddLog("cheat", "作弊功能已按默认设置自动开启。", emit: false);
            return;
        }

        if (!string.Equals(_lastAutomaticCheatEnableError, response.Message, StringComparison.Ordinal))
        {
            _lastAutomaticCheatEnableError = response.Message;
            AddLog("warn", "作弊功能暂时无法自动开启：" + response.Message, emit: false);
        }
    }

    private void RefreshPluginStatus()
    {
        _pluginStatus = _game == null ? null : _installer.GetStatus(_game.GameRoot);
    }

    /// <summary>把持久化的游戏内快捷键设置镜像到插件或 Editor；失败清标记并每 5 秒重试。</summary>
    private async Task ApplyGameHotkeysAsync()
    {
        if (!TryResolveCheatTarget() || !CheatModeIsEnabled)
        {
            _hotkeyApply.Clear();
            return;
        }

        bool desiredEnabled = _settings.GameHotkeysEnabled;
        string desired = desiredEnabled ? "enabled" : "disabled";
        if (!_hotkeyApply.NeedsApply(desired, DateTime.UtcNow)) return;

        (bool TransportSuccess, ControlResponse? Response, string Error) delivery = await SendCheatToTargetAsync(
            CheatCommands.SetHotkeysEnabled,
            new JObject { ["enabled"] = desiredEnabled });
        if (!delivery.TransportSuccess)
        {
            _hotkeyApply.RecordFailure(DateTime.UtcNow);
            _connectionLabel = "等待插件响应";
            _connectionReason = delivery.Error;
            return;
        }

        ControlResponse response = delivery.Response!;
        if (response.Status != null) _status = response.Status;
        if (!response.Success)
        {
            _hotkeyApply.RecordFailure(DateTime.UtcNow);
            if (!string.Equals(_lastHotkeyApplyError, response.Message, StringComparison.Ordinal))
            {
                _lastHotkeyApplyError = response.Message;
                AddLog("warn", "游戏内快捷键设置未生效：" + response.Message, emit: false);
            }
            return;
        }

        _hotkeyApply.RecordSuccess(desired);
        _lastHotkeyApplyError = string.Empty;
        AddLog(
            "cheat",
            desiredEnabled
                ? "游戏内快捷键已启用：F 清除场上敌人，F1 结束当前波次。"
                : "游戏内快捷键已停用。",
            emit: false);
    }

    /// <summary>把持久化的获取池模式镜像到插件或 Editor；失败清标记并每 5 秒重试。</summary>
    private async Task ApplyCatalogPoolModeAsync()
    {
        if (!TryResolveCheatTarget() || !CheatModeIsEnabled)
        {
            _catalogPoolApply.Clear();
            return;
        }

        string desired = CheatCatalogPoolModes.Normalize(_settings.CatalogPoolMode);
        _settings.CatalogPoolMode = desired;
        if (!_catalogPoolApply.NeedsApply(desired, DateTime.UtcNow)) return;

        (bool TransportSuccess, ControlResponse? Response, string Error) delivery = await SendCheatToTargetAsync(
            CheatCommands.SetCatalogPoolMode,
            new JObject { ["mode"] = desired });
        if (!delivery.TransportSuccess)
        {
            _catalogPoolApply.RecordFailure(DateTime.UtcNow);
            _connectionLabel = "等待插件响应";
            _connectionReason = delivery.Error;
            return;
        }

        ControlResponse response = delivery.Response!;
        if (response.Status != null) _status = response.Status;
        if (!response.Success)
        {
            _catalogPoolApply.RecordFailure(DateTime.UtcNow);
            if (!string.Equals(_lastCatalogPoolApplyError, response.Message, StringComparison.Ordinal))
            {
                _lastCatalogPoolApplyError = response.Message;
                AddLog("warn", "获取池设置未生效：" + response.Message, emit: false);
            }
            return;
        }

        _catalogPoolApply.RecordSuccess(desired);
        _lastCatalogPoolApplyError = string.Empty;
        AddLog(
            "cheat",
            string.Equals(desired, CheatCatalogPoolModes.Configured, StringComparison.Ordinal)
                ? "作弊目录已切换为游戏配置池。"
                : "作弊目录已切换为全部池。",
            emit: false);
    }

    /// <summary>
    /// 每轮按实时状态对账常驻作弊项：目标开启但运行状态未生效就重发，已生效才记为已应用。
    /// 部分项只有进入对局才生效，失败后按节流重试，同一错误只记录一次。
    /// </summary>
    private async Task ApplyPersistentCheatsAsync()
    {
        if (!TryResolveCheatTarget() || !CheatModeIsEnabled)
        {
            _persistentCheatsApplied.Clear();
            _rewardChestBypassAppliedState = null;
            _enemyHitFlashAppliedSeconds = null;
            _nextEnemyHitFlashApplyUtc = default;
            _gameSpeedApplied = false;
            _observedTimeSpeedOverrideActive = null;
            _observedTimeSpeed = null;
            _nextGameSpeedApplyUtc = default;
            _nextRewardChestBypassApplyUtc = default;
            _nextPersistentCheatApplyUtc = default;
            return;
        }

        await ApplyRewardChestBypassAsync();
        await ApplyEnemyHitFlashAsync();
        await ApplyGameSpeedAsync();
        if (!TryResolveCheatTarget()) return;

        IReadOnlyList<string> desired = _settings.NormalizePersistentCheats();
        List<(string Option, string Command, string Label, JObject Arguments)> pending = new();
        foreach (string option in desired)
        {
            if (IsPersistentCheatApplied(_status, option))
            {
                _persistentCheatsApplied.Add(option);
                _persistentCheatErrors.Remove(option);
                continue;
            }

            switch (option)
            {
                case "baseGodMode":
                    pending.Add((option, CheatCommands.SetBaseGodMode, "基地无敌", new JObject { ["enabled"] = true }));
                    break;
                case "mapSkipEnabled":
                    pending.Add((option, CheatCommands.SetMapSkipEnabled, "地图自由跳转", new JObject { ["enabled"] = true }));
                    break;
                case "enemyIdsVisible":
                    pending.Add((option, CheatCommands.SetEnemyIdOverlay, "显示敌人 ID", new JObject { ["visible"] = true }));
                    break;
                default:
                    pending.Add((option, CheatCommands.SetEnemyBuffOverlay, "显示 Buff", new JObject { ["visible"] = true }));
                    break;
            }
        }

        if (pending.Count == 0 || DateTime.UtcNow < _nextPersistentCheatApplyUtc) return;

        _nextPersistentCheatApplyUtc = DateTime.UtcNow.AddSeconds(10);
        foreach ((string option, string command, string label, JObject arguments) in pending)
        {
            (bool TransportSuccess, ControlResponse? Response, string Error) delivery =
                await SendCheatToTargetAsync(command, arguments);
            if (!delivery.TransportSuccess)
            {
                InvalidateTrust();
                _connectionLabel = "等待插件响应";
                _connectionReason = delivery.Error;
                return;
            }

            ControlResponse response = delivery.Response!;
            if (response.Status != null) _status = response.Status;
            if (!response.Success)
            {
                _persistentCheatsApplied.Remove(option);
                if (!_persistentCheatErrors.TryGetValue(option, out string? previous)
                    || !string.Equals(previous, response.Message, StringComparison.Ordinal))
                {
                    _persistentCheatErrors[option] = response.Message;
                    AddLog("warn", "常驻作弊项「" + label + "」暂未生效：" + response.Message, emit: false);
                }

                continue;
            }

            _persistentCheatErrors.Remove(option);
            MarkPersistentCheatApplied(_status, option);
            _persistentCheatsApplied.Add(option);
            AddLog("cheat", "常驻作弊项已恢复：" + label + "。", emit: false);
        }
    }

    /// <summary>持久开关：连接游戏后把战斗页的“不领奖励也能选关”下发到插件或 Editor。</summary>
    private async Task ApplyRewardChestBypassAsync()
    {
        if (!TryResolveCheatTarget()) return;
        if (_status?.RunState is AutoPlayerRunState.Running or AutoPlayerRunState.Paused) return;

        bool desired = _settings.RewardChestBypassEnabled;
        if (_status != null)
        {
            if (_status.RewardChestBypassEnabled == desired)
            {
                _rewardChestBypassAppliedState = desired;
                return;
            }
        }
        else if (_rewardChestBypassAppliedState == desired)
        {
            return;
        }

        if (DateTime.UtcNow < _nextRewardChestBypassApplyUtc) return;

        (bool TransportSuccess, ControlResponse? Response, string Error) delivery =
            await SendCheatToTargetAsync(
                CheatCommands.SkipRewardChests,
                new JObject { ["enabled"] = desired });
        if (!delivery.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = delivery.Error;
            _nextRewardChestBypassApplyUtc = DateTime.UtcNow.AddSeconds(10);
            return;
        }

        ControlResponse response = delivery.Response!;
        if (response.Status != null) _status = response.Status;
        if (!response.Success)
        {
            _nextRewardChestBypassApplyUtc = DateTime.UtcNow.AddSeconds(10);
            AddLog("warn", "「不领奖励也能选关」暂未生效：" + response.Message, emit: false);
            return;
        }

        if (_status != null) _status.RewardChestBypassEnabled = desired;
        _rewardChestBypassAppliedState = desired;
        AddLog("cheat", desired ? "「不领奖励也能选关」已开启。" : "「不领奖励也能选关」已关闭。", emit: false);
    }

    /// <summary>持久设置：把怪物受击闪白时长下发到插件或 Editor；只影响表现，不标记作弊。</summary>
    private async Task ApplyEnemyHitFlashAsync()
    {
        if (!TryResolveCheatTarget()) return;
        float desired = _settings.EnemyHitFlashSeconds;
        if (_status != null)
        {
            if (Math.Abs(_status.EnemyHitFlashSeconds - desired) <= 0.001f)
            {
                _enemyHitFlashAppliedSeconds = desired;
                return;
            }
        }
        else if (_enemyHitFlashAppliedSeconds.HasValue &&
                 Math.Abs(_enemyHitFlashAppliedSeconds.Value - desired) <= 0.001f)
        {
            return;
        }

        if (DateTime.UtcNow < _nextEnemyHitFlashApplyUtc) return;

        (bool TransportSuccess, ControlResponse? Response, string Error) delivery =
            await SendCheatToTargetAsync(
                CheatCommands.SetEnemyHitFlashSeconds,
                new JObject { ["seconds"] = desired });
        if (!delivery.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = delivery.Error;
            _nextEnemyHitFlashApplyUtc = DateTime.UtcNow.AddSeconds(10);
            return;
        }

        ControlResponse response = delivery.Response!;
        if (response.Status != null) _status = response.Status;
        if (!response.Success)
        {
            _nextEnemyHitFlashApplyUtc = DateTime.UtcNow.AddSeconds(10);
            AddLog("warn", "受击闪白时长暂未生效：" + response.Message, emit: false);
            return;
        }

        if (_status != null) _status.EnemyHitFlashSeconds = desired;
        _enemyHitFlashAppliedSeconds = desired;
        AddLog("cheat", $"受击闪白时长已设为 {desired:0.##} 秒。", emit: false);
    }

    /// <summary>持久设置：把工具接管的时间倍率下发到插件或 Editor；关闭时把速度交还给游戏。</summary>
    private async Task ApplyGameSpeedAsync()
    {
        if (!TryResolveCheatTarget()) return;
        bool desiredOverride = _settings.GameSpeedOverrideEnabled;
        float desiredValue = Math.Clamp(_settings.GameSpeedValue, 0.05f, 20f);
        bool applied = _observedTimeSpeedOverrideActive.HasValue
            ? IsGameSpeedSatisfied(desiredOverride, desiredValue, _observedTimeSpeedOverrideActive, _observedTimeSpeed)
            : _gameSpeedApplied
              && _gameSpeedAppliedOverride == desiredOverride
              && (!desiredOverride || Math.Abs(_gameSpeedAppliedValue - desiredValue) <= 0.0001f);
        if (applied) return;

        if (DateTime.UtcNow < _nextGameSpeedApplyUtc) return;

        JObject arguments = desiredOverride
            ? new JObject { ["speed"] = desiredValue }
            : new JObject { ["followGame"] = true };
        (bool TransportSuccess, ControlResponse? Response, string Error) delivery =
            await SendCheatToTargetAsync(CheatCommands.SetTimeSpeed, arguments);
        if (!delivery.TransportSuccess)
        {
            InvalidateTrust();
            _connectionLabel = "等待插件响应";
            _connectionReason = delivery.Error;
            _nextGameSpeedApplyUtc = DateTime.UtcNow.AddSeconds(10);
            return;
        }

        ControlResponse response = delivery.Response!;
        if (response.Status != null) _status = response.Status;
        if (!response.Success)
        {
            _gameSpeedApplied = false;
            _nextGameSpeedApplyUtc = DateTime.UtcNow.AddSeconds(10);
            AddLog("warn", "游戏速度暂未生效：" + response.Message, emit: false);
            return;
        }

        _gameSpeedApplied = true;
        _gameSpeedAppliedOverride = desiredOverride;
        _gameSpeedAppliedValue = desiredValue;
        ObserveCheatData(response.Data);
        bool confirmed = !_observedTimeSpeedOverrideActive.HasValue
                         || IsGameSpeedSatisfied(desiredOverride, desiredValue, _observedTimeSpeedOverrideActive, _observedTimeSpeed);
        _nextGameSpeedApplyUtc = confirmed ? default : DateTime.UtcNow.AddSeconds(5);
        AddLog(
            "cheat",
            desiredOverride ? $"游戏速度已设为 {desiredValue:0.###} 倍。" : "游戏速度已交还给游戏。",
            emit: false);
    }

    /// <summary>当前是否通过 Unity Editor Bridge 控制游戏。</summary>
    private bool IsEditorCheatChannel => !string.IsNullOrWhiteSpace(_selectedEditorInstanceId);

    /// <summary>当前作弊通道是否已建立经过验证的下发目标。</summary>
    private bool TryResolveCheatTarget() =>
        IsEditorCheatChannel
            ? _trusted && _editorTrustedInstance != null
            : _trusted && _session != null;

    /// <summary>当前通道的作弊模式是否已启用。Editor 运行时在进入 Play Mode 时即启用。</summary>
    private bool CheatModeIsEnabled =>
        IsEditorCheatChannel
            ? _status?.CheatModeEnabled != false
            : _status != null
                ? _status.CheatModeEnabled
                : _hello?.CheatModeEnabled == true;

    /// <summary>把一条作弊命令下发到当前通道（Player 插件或 Unity Editor Bridge）。</summary>
    private async Task<(bool TransportSuccess, ControlResponse? Response, string Error)> SendCheatToTargetAsync(
        string command,
        JObject arguments)
    {
        if (IsEditorCheatChannel)
        {
            if (!_trusted || _editorTrustedInstance == null)
                return (false, null, "尚未与 Unity Editor 建立安全连接。");
            PipeCallResult editorCall = await _editorBridgeClient.SendCheatAsync(
                _editorTrustedInstance,
                command,
                arguments,
                _lifetime);
            if (!editorCall.TransportSuccess) return (false, null, editorCall.Error);
            ControlResponse editorResponse = editorCall.Response!;
            if (editorResponse.Data != null) ApplyEditorState(editorResponse.Data);
            editorResponse.Status ??= _status;
            if (editorResponse.Status != null) _status = editorResponse.Status;
            return (true, editorResponse, string.Empty);
        }

        if (!_trusted || _session == null) return (false, null, "尚未与当前游戏建立安全连接。");
        PipeCallResult call = await _pipeClient.SendCheatAsync(_session, command, arguments, _lifetime);
        if (call.TransportSuccess) ObserveCheatData(call.Response?.Data);
        return (call.TransportSuccess, call.Response, call.Error);
    }

    /// <summary>通道、会话或场景变化后清空已下发的作弊设置标记，等待重新下发。</summary>
    private void ResetCheatApplicationMarkers()
    {
        _hotkeyApply.Clear();
        _lastHotkeyApplyError = string.Empty;
        _catalogPoolApply.Clear();
        _lastCatalogPoolApplyError = string.Empty;
        _persistentCheatsApplied.Clear();
        _rewardChestBypassAppliedState = null;
        _enemyHitFlashAppliedSeconds = null;
        _nextEnemyHitFlashApplyUtc = default;
        _gameSpeedApplied = false;
        _observedTimeSpeedOverrideActive = null;
        _observedTimeSpeed = null;
        _nextGameSpeedApplyUtc = default;
        _nextRewardChestBypassApplyUtc = default;
        _persistentCheatErrors.Clear();
        _nextPersistentCheatApplyUtc = default;
    }

    /// <summary>场景名或作弊开关从开启变为关闭时，需要重新下发全部作弊设置。</summary>
    internal static bool HasCheatResetSignal(
        bool cheatModeWasEnabled,
        bool cheatModeEnabled,
        string observedScene,
        string currentScene,
        int observedSceneHandle = 0,
        int sceneHandle = 0)
    {
        if (cheatModeWasEnabled && !cheatModeEnabled) return true;
        if (observedSceneHandle != 0 && sceneHandle != 0 && observedSceneHandle != sceneHandle)
            return true;
        return !string.IsNullOrEmpty(observedScene)
            && !string.IsNullOrEmpty(currentScene)
            && !string.Equals(observedScene, currentScene, StringComparison.Ordinal);
    }

    /// <summary>观察运行状态里的场景与作弊开关，只在真正发生变化时清一次标记。</summary>
    private void ObserveStatusTransitions(AutoPlayerStatus? status)
    {
        if (status == null) return;
        string scene = status.Scene ?? string.Empty;
        if (HasCheatResetSignal(
                _lastObservedCheatModeEnabled == true,
                status.CheatModeEnabled,
                _observedScene,
                scene,
                _observedSceneHandle,
                status.SceneHandle))
        {
            ResetCheatApplicationMarkers();
            ResetTransientCheatStatus(status);
        }
        if (!string.IsNullOrEmpty(scene)) _observedScene = scene;
        if (status.SceneHandle != 0) _observedSceneHandle = status.SceneHandle;
        _lastObservedCheatModeEnabled = status.CheatModeEnabled;
    }

    /// <summary>插件或 Editor 在场景切换、关闭作弊时会还原这些瞬态项，Host 侧缓存同步失效。</summary>
    private static void ResetTransientCheatStatus(AutoPlayerStatus status)
    {
        status.BaseGodModeEnabled = false;
        status.MapSkipEnabled = false;
        status.EnemyIdsVisible = false;
        status.EnemyBuffsVisible = false;
        status.RewardChestBypassEnabled = false;
        status.EnemyHitFlashSeconds = 0.5f;
    }

    /// <summary>记录插件或 Editor 命令返回里的时间倍率实时值。</summary>
    private void ObserveCheatData(JObject? data)
    {
        if (data == null) return;
        bool? overrideActive = data.Value<bool?>("timeSpeedOverride") ?? data.Value<bool?>("overrideActive");
        if (overrideActive.HasValue) _observedTimeSpeedOverrideActive = overrideActive;
        if (data["timeSpeed"] != null) _observedTimeSpeed = data.Value<float?>("timeSpeed");
    }

    /// <summary>清空场景与作弊开关的观察基线，新会话的首帧不应被误判为场景切换。</summary>
    private void ResetCheatObservation()
    {
        _observedScene = string.Empty;
        _observedSceneHandle = 0;
        _lastObservedCheatModeEnabled = null;
    }

    /// <summary>目标覆盖需倍率一致，未覆盖需确认 override=false 才视为已应用。</summary>
    internal static bool IsGameSpeedSatisfied(
        bool overrideEnabled,
        float value,
        bool? observedOverride,
        float? observedSpeed)
    {
        if (!observedOverride.HasValue) return false;
        if (!overrideEnabled) return observedOverride.Value == false;
        return observedOverride.Value
            && observedSpeed.HasValue
            && Math.Abs(observedSpeed.Value - value) <= 0.0001f;
    }

    /// <summary>常驻作弊项以实时运行状态为准，而不是只信 Host 的已应用集合。</summary>
    internal static bool IsPersistentCheatApplied(AutoPlayerStatus? status, string option) => option switch
    {
        "baseGodMode" => status?.BaseGodModeEnabled == true,
        "mapSkipEnabled" => status?.MapSkipEnabled == true,
        "enemyIdsVisible" => status?.EnemyIdsVisible == true,
        "enemyBuffsVisible" => status?.EnemyBuffsVisible == true,
        _ => false
    };

    /// <summary>Editor 的命令回包不带完整状态；下发成功后按目标值更新 Host 侧缓存，后续以 Editor 回包/场景重置为准。</summary>
    private static void MarkPersistentCheatApplied(AutoPlayerStatus? status, string option)
    {
        if (status == null) return;
        switch (option)
        {
            case "baseGodMode":
                status.BaseGodModeEnabled = true;
                break;
            case "mapSkipEnabled":
                status.MapSkipEnabled = true;
                break;
            case "enemyIdsVisible":
                status.EnemyIdsVisible = true;
                break;
            case "enemyBuffsVisible":
                status.EnemyBuffsVisible = true;
                break;
        }
    }

    private void PrepareInstalledSession(bool selectProfile, bool replaceExisting = true)
    {
        if (_game == null) return;
        if (!replaceExisting && _session != null) return;
        ActivationSession next = _installedSessions.Ensure(_game, _settings.ProfileName, selectProfile);
        if (_session != null
            && string.Equals(_session.Ticket.PipeName, next.Ticket.PipeName, StringComparison.Ordinal)
            && string.Equals(_session.Ticket.Token, next.Ticket.Token, StringComparison.Ordinal)) return;
        AdoptSession(next);
    }

    private void AdoptSession(ActivationSession session, bool includeExistingLog = false)
    {
        _session = session;
        _hello = null;
        _status = null;
        _trusted = false;
        _pollConnectedLastTime = false;
        _nextAutomaticCheatEnableUtc = default;
        _lastAutomaticCheatEnableError = string.Empty;
        ResetCheatApplicationMarkers();
        ResetCheatObservation();
        _logTail.Reset(session.LogPath, startAtEnd: !includeExistingLog);
        _gameErrorTail.Reset(GameErrorLogPath(session), startAtEnd: !includeExistingLog);
    }

    /// <summary>
    /// 插件把游戏进程的报错写在 artifact 根目录下的 game-errors.log。
    /// 未勾选 Development Build 的游戏不会在游戏内显示这些错误，也不会写进 Player.log。
    /// </summary>
    private static string GameErrorLogPath(ActivationSession session) =>
        Path.Combine(
            Path.GetDirectoryName(session.LogPath) ?? string.Empty,
            Protocol.GameErrorLogFileName);

    private void BindProcess(int processId)
    {
        if (_session == null || _game == null) return;
        _session.ProcessId = processId;
        _session.ProcessStartTimeUtc = TryGetGameProcessStartTimeUtc(processId, _game.ExecutablePath, out DateTime started)
            ? started
            : null;
        _session.ProcessInstanceId = string.Empty;
    }

    private void TrustEditor(TrustedEditorBridgeInstance instance, EditorBridgeConnectionResult connection)
    {
        if (!ValidateGameProcess(instance.ProcessId, instance.UnityExecutablePath, out string processError))
            throw new InvalidOperationException(processError);
        if (connection.ProcessId != instance.ProcessId
            || !string.Equals(connection.InstanceId, instance.InstanceId, StringComparison.Ordinal)
            || !string.Equals(connection.AssemblySha256, instance.AssemblySha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Editor Bridge 状态与本机实例登记不一致。");
        }

        _session = null;
        _hello = null;
        _trusted = true;
        _pollConnectedLastTime = true;
        _connectionLabel = "Unity Editor Play Mode 已安全连接";
        _connectionReason = string.Empty;
        _status ??= new AutoPlayerStatus
        {
            PluginVersion = ManagerProductInfo.Version,
            ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
            RunState = AutoPlayerRunState.Standby,
            Stage = AutomationStage.WaitingForGame,
            ProductName = "Loopstructor2 Editor",
            ProductIdentityValid = true,
            FingerprintAccepted = true,
            RuntimeContractAvailable = true,
            CheatSessionAuthorized = true,
            CheatAvailable = true,
            CheatModeEnabled = true,
            ArtifactDirectory = instance.ArtifactRoot,
            EvidenceDirectory = instance.ArtifactRoot,
            StartedAtUtc = DateTime.UtcNow
        };
        _status.Scene = connection.SceneName;
        _status.GameVersion = instance.GameVersion;
        _status.UnityVersion = instance.UnityVersion;
        _status.AssemblySha256 = instance.AssemblySha256;
        _status.StageDetail = "Unity Editor Play Mode QA 运行控制已就绪。";
        _status.LastMessage = connection.Message;
    }

    private void ApplyEditorState(JObject data)
    {
        ObserveCheatData(data);
        if (_status == null) return;
        // 只有完整状态回包（带 available）里的 enabled 才表示作弊模式开关；
        // 奖励箱旁路等命令也会返回 enabled，不能误判成作弊模式被关闭。
        if (data["available"] != null && data.Value<bool?>("enabled") is bool enabled)
            _status.CheatModeEnabled = enabled;
        if (data.Value<bool?>("enemyIdsVisible") is bool enemyIds) _status.EnemyIdsVisible = enemyIds;
        if (data.Value<bool?>("enemyBuffsVisible") is bool enemyBuffs) _status.EnemyBuffsVisible = enemyBuffs;
        if (data.Value<float?>("enemyHitFlashSeconds") is float enemyHitFlash)
            _status.EnemyHitFlashSeconds = enemyHitFlash;
        if (data.Value<bool?>("baseGodMode") is bool baseGodMode) _status.BaseGodModeEnabled = baseGodMode;
        else if (data["actual"] != null && data.Value<bool?>("requested") is bool requestedBaseGod)
            _status.BaseGodModeEnabled = requestedBaseGod;
        if (data.Value<bool?>("mapSkipEnabled") is bool mapSkip) _status.MapSkipEnabled = mapSkip;
        if (data.Value<bool?>("rewardChestBypassEnabled") is bool rewardChestBypass)
            _status.RewardChestBypassEnabled = rewardChestBypass;
        if (data.Value<int?>("gameLanguage") is int gameLanguage) _status.GameLanguage = gameLanguage;
        if (data["languages"] != null && data.Value<int?>("current") is int currentLanguage)
            _status.GameLanguage = currentLanguage;
    }

    private void ResetSession()
    {
        _session = null;
        _hello = null;
        _status = null;
        _trusted = false;
        _pollConnectedLastTime = false;
        _nextAutomaticCheatEnableUtc = default;
        _lastAutomaticCheatEnableError = string.Empty;
        ResetCheatApplicationMarkers();
        ResetCheatObservation();
        _connectionLabel = "等待游戏连接";
        _connectionReason = string.Empty;
    }

    private void ClearEditorTarget()
    {
        _selectedEditorInstanceId = string.Empty;
        _editorTrustedInstance = null;
        _editorConnection = null;
        _editorMissingSinceUtc = null;
        _status = null;
        ResetCheatApplicationMarkers();
        ResetCheatObservation();
    }

    private void InvalidateTrust()
    {
        _trusted = false;
        _hello = null;
        _status = null;
        ResetCheatObservation();
        ResetCheatApplicationMarkers();
        if (_session != null) _session.ProcessInstanceId = string.Empty;
    }

    private bool ValidateHello(BridgeHello hello, out string error)
    {
        if (_game == null || _session == null)
        {
            error = "Host 当前没有经过验证的游戏会话。";
            return false;
        }
        if (hello.ProtocolVersion != Protocol.CurrentVersion)
        {
            error = $"插件协议不兼容：Host v{Protocol.CurrentVersion}，插件 v{hello.ProtocolVersion}。";
            return false;
        }
        if (!Guid.TryParseExact(hello.ProcessInstanceId, "N", out _))
        {
            error = "插件未返回有效的进程实例标识。";
            return false;
        }
        if (!ValidateGameProcess(hello.GameProcessId, _game.ExecutablePath, out error)) return false;
        if (!string.Equals(hello.AssemblySha256, _game.AssemblySha256, StringComparison.OrdinalIgnoreCase)
            || !hello.ProductIdentityValid || !hello.FingerprintAccepted)
        {
            error = "插件报告的产品身份或程序集指纹与所选游戏不一致。";
            return false;
        }
        if (!hello.RuntimeContractAvailable)
        {
            error = "当前游戏缺少插件需要的运行时成员。";
            return false;
        }
        if (hello.ActivationMode != AutoPlayerActivationMode.ResidentPlayer
            || !AutoPlayerSafetyGate.IsReady(
                AutoPlayerActivationMode.ResidentPlayer,
                hello.SaveIsolationApplied,
                hello.SaveIsolationVerified,
                hello.PlatformWritesBlocked,
                hello.GameArtifactsRedirected))
        {
            error = "玩家模式安全门禁未通过。";
            return false;
        }
        if (!SamePath(hello.ProfileRoot, _session.Ticket.ProfileRoot)
            || !SamePath(hello.ArtifactRoot, _session.Ticket.ArtifactRoot))
        {
            error = "插件使用的状态目录不属于当前本机控制注册。";
            return false;
        }
        if (hello.CheatSessionAuthorized != _session.Ticket.CheatModeAllowed
            || hello.CheatSessionAuthorized && hello.CheatProtocolVersion != Protocol.CheatCurrentVersion)
        {
            error = "作弊控制授权或协议与本机注册不一致。";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private object BuildSnapshot() => new
    {
        protocolVersion = DesktopHostProtocol.CurrentVersion,
        version = ManagerProductInfo.Version,
        settings = _settings,
        game = _game,
        plugin = _pluginStatus,
        editorProject = _editorProject,
        editorInstances = _editorInstances,
        editorConnection = _editorConnection,
        connection = new
        {
            trusted = _trusted,
            label = _connectionLabel,
            reason = _connectionReason,
            processId = _editorTrustedInstance?.ProcessId ?? _session?.ProcessId,
            target = !string.IsNullOrWhiteSpace(_selectedEditorInstanceId) ? "editor" : _game != null ? "player" : "none",
            cheatAvailable = _status != null ? _status.CheatAvailable : _hello?.CheatAvailable == true,
            autoplayActive = _status?.RunState is AutoPlayerRunState.Running or AutoPlayerRunState.Paused
        },
        hello = _hello,
        status = _status,
        saveBackups = _saveBackups.Snapshot(
            _settings.AutomaticSaveBackupEnabled,
            _settings.MaximumSaveBackups),
        update = _updateStatus,
        logs = _logs
    };

    private async Task EmitSnapshotAsync() => await _emit("snapshot", BuildSnapshot());

    /// <summary>轮询路径的快照出口：关键状态变化立即推送，其余最多每 2 秒刷新一次。</summary>
    private async Task EmitPollSnapshotIfChangedAsync()
    {
        if (_pollSnapshotGate.ShouldEmit(BuildPollSnapshotSignature(), DateTime.UtcNow))
            await EmitSnapshotAsync();
    }

    private string BuildPollSnapshotSignature()
    {
        SaveBackupStatus backups = _saveBackups.Snapshot(
            _settings.AutomaticSaveBackupEnabled,
            _settings.MaximumSaveBackups);
        StringBuilder signature = new(512);
        signature.Append("trusted=").Append(_trusted)
            .Append(";label=").Append(_connectionLabel)
            .Append(";reason=").Append(_connectionReason)
            .Append(";process=").Append(_editorTrustedInstance?.ProcessId ?? _session?.ProcessId)
            .Append(";target=").Append(_selectedEditorInstanceId)
            .Append(";hello=").Append(_hello != null)
            .Append(";game=").Append(_game?.GameRoot)
            .Append(";plugin=").Append(_pluginStatus == null
                ? string.Empty
                : $"{_pluginStatus.State}|{_pluginStatus.PluginVersion}|{_pluginStatus.Detail}")
            .Append(";editorProject=").Append(_editorProject == null
                ? string.Empty
                : $"{_editorProject.Valid}|{_editorProject.Path}|{_editorProject.BridgeInstalled}|{_editorProject.Message}")
            .Append(";editorConnection=").Append(_editorConnection == null
                ? string.Empty
                : $"{_editorConnection.Success}|{_editorConnection.Message}|{_editorConnection.InstanceId}|{_editorConnection.RuntimeReady}|{_editorConnection.Mode}|{_editorConnection.SceneName}|{_editorConnection.RunStatusReady}")
            .Append(";editorInstances=").Append(string.Join(",", _editorInstances
                .OrderBy(instance => instance.InstanceId, StringComparer.Ordinal)
                .Select(instance => $"{instance.InstanceId}:{instance.Mode}:{instance.RuntimeReady}:{instance.SceneName}:{instance.ProjectPath}")))
            .Append(";backup=").Append($"{backups.Enabled}|{backups.MaximumBackups}|{backups.BackupCount}|{backups.BackupRoot}|{backups.LatestBackup}|{backups.LastMessage}|{backups.LastBackupUtc:O}|{backups.Pending}|{backups.Busy}")
            .Append(";update=").Append(_updateStatus == null
                ? string.Empty
                : $"{_updateStatus.Success}|{_updateStatus.UpdateAvailable}|{_updateStatus.CurrentVersion}|{_updateStatus.LatestVersion}|{_updateStatus.Message}")
            .Append(";logs=").Append(_logSequence)
            .Append(";status=").Append(DescribePollStatus(_status));
        return signature.ToString();
    }

    /// <summary>轮询快照里需要立即反映的状态；FPS、时间线和逐条行动消息交给定时刷新。</summary>
    internal static string DescribePollStatus(AutoPlayerStatus? status)
    {
        if (status == null) return string.Empty;
        return string.Join("|", new object?[]
        {
            status.RunState,
            status.Stage,
            status.StageDetail,
            status.Outcome,
            status.Scene,
            status.NeedsProcessRestart,
            status.ConsecutiveFailures,
            status.WavesStarted,
            status.WavesCompleted,
            status.CurrentMapStage,
            status.CurrentMapLayer,
            status.CurrentFlowChapter,
            status.ActiveSaveRoot,
            status.CheatSessionAuthorized,
            status.CheatAvailable,
            status.CheatModeEnabled,
            status.CheatUsed,
            status.CheatActionCount,
            status.EnemyIdsVisible,
            status.EnemyBuffsVisible,
            status.EnemyHitFlashSeconds.ToString("R", CultureInfo.InvariantCulture),
            status.BaseGodModeEnabled,
            status.MapSkipEnabled,
            status.RewardChestBypassEnabled,
            status.GameLanguage,
            status.RunIntegrity,
            status.CheatAvailabilityReason
        });
    }

    private void AddLog(string level, string message, bool emit = true)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _logs.Add(new HostLogEntry(DateTime.UtcNow, level, message.Trim()));
        if (_logs.Count > MaximumLogEntries) _logs.RemoveRange(0, _logs.Count - MaximumLogEntries);
        _logSequence++;
        if (emit) _ = _emit("log", _logs[^1]);
    }

    private int[] FindUpdateGameProcesses() => _game == null
        ? Array.Empty<int>()
        : FindRunningGameProcesses(_game.ExecutablePath).ToArray();

    private static IReadOnlyList<int> FindRunningGameProcesses(string executablePath)
    {
        List<int> result = new();
        if (string.IsNullOrWhiteSpace(executablePath)) return result;
        string expected = Path.GetFullPath(executablePath);
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected)))
        {
            using (process)
            {
                try
                {
                    if (!process.HasExited && SamePath(process.MainModule?.FileName ?? string.Empty, expected))
                        result.Add(process.Id);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
                {
                }
            }
        }
        result.Sort();
        return result;
    }

    internal static bool ValidateGameProcess(int processId, string expectedExecutable, out string error)
    {
        if (processId <= 0)
        {
            error = "插件游戏进程 PID 无效。";
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited || !SamePath(process.MainModule?.FileName ?? string.Empty, expectedExecutable))
            {
                error = "插件进程不属于当前选择的游戏目录。";
                return false;
            }
            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            error = "无法验证插件游戏进程：" + exception.Message;
            return false;
        }
    }

    internal static bool TryGetGameProcessStartTimeUtc(int processId, string expectedExecutable, out DateTime started)
    {
        started = default;
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited || !SamePath(process.MainModule?.FileName ?? string.Empty, expectedExecutable)) return false;
            started = process.StartTime.ToUniversalTime();
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private void InlineVerifiedCatalogIcons(JObject data)
    {
        string root = _editorTrustedInstance?.ArtifactRoot ?? _hello?.ArtifactRoot ?? string.Empty;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        foreach (JObject item in data.DescendantsAndSelf().OfType<JObject>())
        {
            string relative = item.Value<string>("iconFile") ?? string.Empty;
            string expectedHash = item.Value<string>("iconSha256") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || expectedHash.Length != 64) continue;
            try
            {
                string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                string candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relative));
                string relativeCheck = Path.GetRelativePath(normalizedRoot, candidate);
                if (Path.IsPathRooted(relativeCheck) || relativeCheck.StartsWith("..", StringComparison.Ordinal)) continue;
                FileInfo file = new(candidate);
                if (!file.Exists || file.Length is <= 0 or > 4 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                byte[] bytes = File.ReadAllBytes(candidate);
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expectedHash), SHA256.HashData(bytes))) continue;
                item["iconDataUrl"] = "data:image/png;base64," + Convert.ToBase64String(bytes);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
            }
        }
    }

    private GameInstallValidation RequireGame() => _game ?? throw new InvalidOperationException("请先选择并验证游戏目录。");

    private string RequireEditorProject() => _editorProject is { Valid: true }
        ? _editorProject.Path
        : throw new InvalidOperationException("请先选择并验证 Unity 工程。");

    private static string RequiredString(JObject? parameters, string name)
    {
        string value = parameters?.Value<string>(name)?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"缺少参数：{name}")
            : value;
    }

    private static string? OptionalString(JObject? parameters, string name)
    {
        string value = parameters?.Value<string>(name)?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static JToken Serialize(object value) => JToken.FromObject(value, CamelSerializer);
    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "未知版本" : value;
    private static string ShortHash(string value) => value.Length <= 18 ? value : value[..10] + "..." + value[^6..];
    private static bool SamePath(string left, string right)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _pollLifetime.Cancel();
        if (_pollTask != null)
        {
            try { await _pollTask; }
            catch (OperationCanceledException) { }
        }
        _pollLifetime.Dispose();
        _operationGate.Dispose();
    }
}

/// <summary>
/// 单条作弊设置的同步状态：只有下发成功才视为已应用；失败清标记并在 5 秒后重试。
/// </summary>
internal sealed class CheatSettingApplyTracker
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
    private bool _applied;
    private string _desired = string.Empty;
    private DateTime _nextAttemptUtc = DateTime.MinValue;

    public bool NeedsApply(string desired, DateTime nowUtc)
    {
        if (_applied && string.Equals(_desired, desired, StringComparison.Ordinal)) return false;
        return nowUtc >= _nextAttemptUtc;
    }

    public void RecordSuccess(string desired)
    {
        _applied = true;
        _desired = desired;
        _nextAttemptUtc = DateTime.MinValue;
    }

    public void RecordFailure(DateTime nowUtc)
    {
        _applied = false;
        _nextAttemptUtc = nowUtc.Add(RetryInterval);
    }

    public void Clear()
    {
        _applied = false;
        _desired = string.Empty;
        _nextAttemptUtc = DateTime.MinValue;
    }
}

/// <summary>
/// 轮询快照节流：关键状态变化立即推送，只有 FPS、时间线等易变数据时最多每 2 秒刷新一次。
/// </summary>
internal sealed class PollSnapshotGate
{
    public static readonly TimeSpan MaximumQuietInterval = TimeSpan.FromSeconds(2);
    private string _signature = string.Empty;
    private bool _hasEmitted;
    private DateTime _lastEmitUtc = DateTime.MinValue;

    public bool ShouldEmit(string signature, DateTime nowUtc)
    {
        if (!_hasEmitted
            || !string.Equals(_signature, signature, StringComparison.Ordinal)
            || nowUtc - _lastEmitUtc >= MaximumQuietInterval)
        {
            _signature = signature;
            _lastEmitUtc = nowUtc;
            _hasEmitted = true;
            return true;
        }
        return false;
    }
}
