using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Loopstructor.AutoPlayer.Plugin;

internal sealed class RuntimeBridge
{
    private const double SlowCommandThresholdMs = 33.0;
    private static readonly RuntimeTypeNameCache TypeNameCache = new(
        ResolveTypeAcrossAssemblies,
        () => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond,
        (long)TimeSpan.FromSeconds(2).TotalMilliseconds);
    private static readonly object HudStageContractSync = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo> LabelTextPropertyCache = new();
    private static HudStageMembers? s_hudStageMembers;
    private static readonly object MapProgressContractSync = new();
    private static readonly ConcurrentDictionary<Type, PositionYMembers> PositionYMemberCache = new();
    private static MapSpawnerMembers? s_mapSpawnerMembers;
    private static MapUiMembers? s_mapUiMembers;
    private readonly Dictionary<string, MethodInfo> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly LiveEnemyThreatReader _liveEnemyThreatReader = new();
    private Type? _resultType;
    private FieldInfo? _resultSuccess;
    private FieldInfo? _resultMessage;
    private FieldInfo? _resultData;
    private FieldInfo? _resultSuggestion;
    private PropertyInfo? _waveControllerInstance;
    private PropertyInfo? _waveIsInWaving;
    private FieldInfo? _waveRemainingEnemies;
    private PropertyInfo? _gameControllerInstance;
    private PropertyInfo? _gameIsOver;
    private PropertyInfo? _waveFunctionOptionFlowInstance;
    private PropertyInfo? _waveFunctionOptionFlowHasPendingFlow;
    private PropertyInfo? _waveFunctionOptionFlowDescription;
    private PropertyInfo? _roomMapUiInstance;
    private Animator? _roomMapAnimator;
    private MethodInfo? _layerProgressMethod;
    private bool _layerProgressResolutionFailed;
    private PropertyInfo? _settlementUiInstance;
    private MethodInfo? _settlementUiAgain;

    private static readonly (string Command, string Type, string Method)[] RequiredContract =
    {
        ("queryState", "GuiGameAutomation.Runtime.GuiGameMcpStateRuntime", "QueryState"),
        ("queryUiInteractables", "GuiGameAutomation.Runtime.GuiGameMcpStateRuntime", "QueryUiInteractables"),
        ("queryFrontend", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "QueryFrontendState"),
        ("openCommonMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "OpenCommonModePanel"),
        ("prepareCommonMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "PrepareCommonMode"),
        ("submitCommonMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "SubmitCommonMode"),
        ("continueGame", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "ContinueGame"),
        ("enterRandomMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "EnterRandomMode"),
        ("queryRandomMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "QueryRandomModeOptions"),
        ("selectRandomVehicle", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "SelectRandomVehicle"),
        ("selectRandomFetter", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "SelectRandomFetter"),
        ("submitRandomMode", "GuiGameAutomation.Runtime.GuiGameMcpStartFlowRuntime", "SubmitRandomMode"),
        ("queryAffordances", "GuiGameAutomation.Runtime.GuiGameMcpAffordanceRuntime", "QueryPlayerAffordances"),
        ("queryWave", "GuiGameAutomation.Runtime.GuiGameMcpAffordanceRuntime", "QueryWaveRuntimeState"),
        ("queryReward", "GuiGameAutomation.Runtime.GuiGameMcpShopRewardRuntime", "QueryRewardState"),
        ("collectRewardObject", "GuiGameAutomation.Runtime.GuiGameMcpShopRewardRuntime", "CollectRewardObject"),
        ("chooseRewardOption", "GuiGameAutomation.Runtime.GuiGameMcpShopRewardRuntime", "ChooseRewardOption"),
        ("skipReward", "GuiGameAutomation.Runtime.GuiGameMcpShopRewardRuntime", "SkipReward"),
        ("closeShop", "GuiGameAutomation.Runtime.GuiGameMcpShopRewardRuntime", "CloseShop"),
        ("queryEventOptions", "GuiGameAutomation.Runtime.GuiGameMcpUiRuntime", "QueryEventOptions"),
        ("uiClick", "GuiGameAutomation.Runtime.GuiGameMcpUiRuntime", "UiClick"),
        ("chooseWaveFunctionOption", "GuiGameAutomation.Runtime.GuiGameMcpUiRuntime", "ChooseWaveFunctionOption"),
        ("submitPopOption", "GuiGameAutomation.Runtime.GuiGameMcpUiRuntime", "SubmitPopOption"),
        ("cancelInputJob", "GuiGameAutomation.Runtime.GuiGameMcpUiRuntime", "CancelInputJob"),
        ("cancelDisposable", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "CancelDisposable"),
        ("queryVehicle", "GuiGameAutomation.Runtime.GuiGameMcpVehicleRuntime", "QueryVehicleState"),
        ("cancelVehicleInteraction", "GuiGameAutomation.Runtime.GuiGameMcpVehicleRuntime", "CancelVehicleInteraction"),
        ("queryMap", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "QueryMapState"),
        ("uiClickMapButton", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "UiClickMapButton"),
        ("selectMapNode", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "SelectMapNode"),
        ("selectSublevel", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "SelectSublevel"),
        ("setTimeSpeed", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "SetTimeSpeed"),
        ("startWave", "GuiGameAutomation.Runtime.GuiGameMcpMapRuntime", "StartWave")
    };

    private static readonly (string Command, string Type, string Method)[] OptionalBattleContract =
    {
        ("queryWaveThreats", "GuiGameAutomation.Runtime.GuiGameMcpWaveThreatRuntime", "QueryWaveThreats"),
        ("queryDisposable", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "QueryDisposableState"),
        ("queryDisposableGridOptions", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "QueryDisposableGridOptions"),
        ("useDisposable", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "UseDisposable"),
        ("confirmDisposableGrid", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "ConfirmDisposableGrid"),
        ("confirmDisposableWorld", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "ConfirmDisposableWorld"),
        ("confirmDisposableTarget", "GuiGameAutomation.Runtime.GuiGameMcpDisposableRuntime", "ConfirmDisposableTarget"),
        ("queryRail", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "QueryRailState"),
        ("queryCatapults", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "QueryCatapults"),
        ("previewRailPath", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "PreviewRailPath"),
        ("drawRailPath", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "DrawRailPath"),
        ("insertPointFromLine", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "InsertPointFromLine"),
        ("deleteLinePoint", "GuiGameAutomation.Runtime.GuiGameMcpLineRuntime", "DeleteLinePoint"),
        ("queryMovableStationState", "GuiGameAutomation.Runtime.GuiGameMcpStationRuntime", "QueryMovableStationState"),
        ("startStationMove", "GuiGameAutomation.Runtime.GuiGameMcpStationRuntime", "StartStationMove"),
        ("confirmStationMoveGrid", "GuiGameAutomation.Runtime.GuiGameMcpStationRuntime", "ConfirmStationMoveGrid")
    };

    public bool IsAvailable { get; private set; }
    public IReadOnlyList<string> MissingMembers { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableCommands => new List<string>(_commands.Keys);
    public string LastCommand { get; private set; } = string.Empty;
    public double LastCommandDurationMs { get; private set; }
    public string MaxCommand { get; private set; } = string.Empty;
    public double MaxCommandDurationMs { get; private set; }
    public int SlowCommandCount { get; private set; }
    public bool WavePulseAvailable =>
        _waveControllerInstance != null &&
        _waveIsInWaving != null &&
        _waveRemainingEnemies != null;

    public void ResetMetrics()
    {
        LastCommand = string.Empty;
        LastCommandDurationMs = 0;
        MaxCommand = string.Empty;
        MaxCommandDurationMs = 0;
        SlowCommandCount = 0;
    }

    public bool Initialize()
    {
        List<string> missing = new();
        _commands.Clear();
        foreach ((string command, string typeName, string methodName) in RequiredContract)
        {
            Type? type = FindType(typeName);
            MethodInfo? method = type?.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(string) },
                null);
            if (method == null)
            {
                missing.Add(typeName + "." + methodName);
                continue;
            }

            _commands[command] = method;
        }

        foreach ((string command, string typeName, string methodName) in OptionalBattleContract)
        {
            Type? type = FindType(typeName);
            MethodInfo? method = type?.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(string) },
                null);
            if (method != null) _commands[command] = method;
        }

        const string resultTypeName = "GuiGameAutomation.Runtime.GuiGameMcpResult";
        _resultType = FindType(resultTypeName);
        _resultSuccess = _resultType?.GetField("success", BindingFlags.Public | BindingFlags.Instance);
        _resultMessage = _resultType?.GetField("message", BindingFlags.Public | BindingFlags.Instance);
        _resultData = _resultType?.GetField("data", BindingFlags.Public | BindingFlags.Instance);
        _resultSuggestion = _resultType?.GetField("suggestion", BindingFlags.Public | BindingFlags.Instance);
        InitializeWavePulseContract();
        InitializeWaveFunctionOptionFlowContract();
        InitializeMapAnimationContract();
        InitializeSettlementRestartContract();
        _liveEnemyThreatReader.Initialize();
        if (!ReflectionContractBinder.TryProbeCapability(
                () => IndependentVehicleRuntimeFallback.IsAvailable,
                "EnergyCatapultTrainCacheService independent-vehicle contract",
                out string independentVehicleMissing))
        {
            missing.Add(independentVehicleMissing);
        }
        if (!ReflectionContractBinder.TryProbeCapability(
                () => DirectUpgradeUiRuntimeFallback.IsAvailable,
                "RebuildUI_DirectUpgradePanel decoration-factory contract",
                out string directUpgradeMissing))
        {
            missing.Add(directUpgradeMissing);
        }
        MissingMembers = missing;
        IsAvailable = missing.Count == 0;
        return IsAvailable;
    }

    public bool HasCommand(string command) =>
        !string.IsNullOrWhiteSpace(command) &&
        (_commands.ContainsKey(command) ||
         string.Equals(command, "queryIndependentVehicleState", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "deployVehicleToEnergyPoint", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "queryDirectUpgradeState", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "selectDirectUpgradeVehicle", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "confirmDirectUpgradeVehicle", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "chooseDirectUpgradeEnchantment", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "confirmDirectUpgradeSettlement", StringComparison.OrdinalIgnoreCase));

    public bool TryGetWavePulse(out bool inWave, out bool gameOver, out int remainingEnemies)
    {
        inWave = false;
        gameOver = false;
        remainingEnemies = -1;
        if (!WavePulseAvailable) return false;

        try
        {
            object? waveController = _waveControllerInstance!.GetValue(null, null);
            if (waveController == null || _waveIsInWaving!.GetValue(waveController, null) is not bool active)
            {
                return false;
            }

            inWave = active;
            if (_waveRemainingEnemies!.GetValue(waveController) is int remaining)
            {
                remainingEnemies = Math.Max(0, remaining);
            }

            object? gameController = _gameControllerInstance?.GetValue(null, null);
            if (gameController != null && _gameIsOver?.GetValue(gameController, null) is bool over)
            {
                gameOver = over;
            }

            return true;
        }
        catch
        {
            inWave = false;
            gameOver = false;
            remainingEnemies = -1;
            return false;
        }
    }

    public bool TryGetWaveFunctionOptionFlow(out bool pending, out string description)
    {
        pending = false;
        description = string.Empty;
        if (_waveFunctionOptionFlowInstance == null ||
            _waveFunctionOptionFlowHasPendingFlow == null ||
            _waveFunctionOptionFlowDescription == null)
        {
            return false;
        }

        try
        {
            object? runtime = _waveFunctionOptionFlowInstance.GetValue(null, null);
            if (runtime == null ||
                _waveFunctionOptionFlowHasPendingFlow.GetValue(runtime, null) is not bool hasPendingFlow)
            {
                return false;
            }

            pending = hasPendingFlow;
            description = _waveFunctionOptionFlowDescription.GetValue(runtime, null) as string ?? string.Empty;
            return true;
        }
        catch
        {
            pending = false;
            description = string.Empty;
            return false;
        }
    }

    public JObject Invoke(string command, JObject? arguments = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        bool mutationInvocationStarted = false;
        try
        {
            if (string.Equals(command, "queryReward", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeLightweightRewardQuery();
            }

            if (string.Equals(command, "selectRandomFetter", StringComparison.OrdinalIgnoreCase) &&
                (arguments?["targetInstanceId"]?.Value<int>() ?? 0) != 0)
            {
                return RandomModeVisibleFetterReader.SelectExact(arguments, out mutationInvocationStarted);
            }

            if (string.Equals(command, "chooseRewardOption", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeLightweightRewardSelection(arguments);
            }

            if (string.Equals(command, "skipReward", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeLightweightRewardSkip(arguments);
            }

            if (string.Equals(command, "collectRewardObject", StringComparison.OrdinalIgnoreCase))
            {
                if (RewardUiRuntimeFallback.TryCollectRewardObject(arguments, out JObject rewardCollection))
                {
                    return rewardCollection;
                }

                return LightweightContractUnavailable(
                    command,
                    "当前无法绑定已注册奖励物及其玩家点击链；已阻止回落到原生全场景扫描命令，请重新查询奖励状态。");
            }

            if (string.Equals(command, "queryIndependentVehicleState", StringComparison.OrdinalIgnoreCase))
            {
                JObject rail = InvokeNative("queryRail", null, false, out _);
                if (rail["success"]?.Value<bool>() == false) return rail;
                JObject vehicle = InvokeNative("queryVehicle", null, false, out _);
                if (vehicle["success"]?.Value<bool>() == false) return vehicle;
                return IndependentVehicleRuntimeFallback.TryBuildState(rail, vehicle, out JObject state)
                    ? state
                    : LightweightContractUnavailable(
                        command,
                        "独立战车容量服务反射契约不可用；无法安全读取容量与 FIFO 等待队列。");
            }

            if (string.Equals(command, "deployVehicleToEnergyPoint", StringComparison.OrdinalIgnoreCase))
            {
                mutationInvocationStarted = true;
                return IndependentVehicleRuntimeFallback.TryDeploy(arguments, out JObject deployment)
                    ? deployment
                    : LightweightContractUnavailable(
                        command,
                        "独立战车投放契约不可用；本次未投放，也不会回落到已废弃调度命令。");
            }

            if (string.Equals(command, "queryDirectUpgradeState", StringComparison.OrdinalIgnoreCase))
            {
                return DirectUpgradeUiRuntimeFallback.TryQuery(out JObject directUpgradeState)
                    ? directUpgradeState
                    : LightweightContractUnavailable(command, "装修厂升级面板反射契约不可用。");
            }

            if (string.Equals(command, "selectDirectUpgradeVehicle", StringComparison.OrdinalIgnoreCase))
            {
                mutationInvocationStarted = true;
                return DirectUpgradeUiRuntimeFallback.TrySelectVehicle(arguments, out JObject selection)
                    ? selection
                    : LightweightContractUnavailable(command, "装修厂选车契约不可用；本次未选择。");
            }

            if (string.Equals(command, "confirmDirectUpgradeVehicle", StringComparison.OrdinalIgnoreCase))
            {
                mutationInvocationStarted = true;
                return DirectUpgradeUiRuntimeFallback.TryConfirmVehicle(arguments, out JObject confirmation)
                    ? confirmation
                    : LightweightContractUnavailable(command, "装修厂升级确认契约不可用；本次未确认。");
            }

            if (string.Equals(command, "chooseDirectUpgradeEnchantment", StringComparison.OrdinalIgnoreCase))
            {
                mutationInvocationStarted = true;
                return DirectUpgradeUiRuntimeFallback.TryChooseEnchantment(arguments, out JObject enchantment)
                    ? enchantment
                    : LightweightContractUnavailable(command, "装修厂附魔选择契约不可用；本次未选择。");
            }

            if (string.Equals(command, "confirmDirectUpgradeSettlement", StringComparison.OrdinalIgnoreCase))
            {
                mutationInvocationStarted = true;
                return DirectUpgradeUiRuntimeFallback.TryConfirmSettlement(arguments, out JObject settlement)
                    ? settlement
                    : LightweightContractUnavailable(command, "装修厂结算确认契约不可用；本次未确认。");
            }

            if (string.Equals(command, "chooseWaveFunctionOption", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeLightweightWaveFunctionSelection(arguments);
            }

            if (string.Equals(command, "queryEventOptions", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeLightweightWaveFunctionQuery(arguments);
            }

            JObject adapted = InvokeNative(command, arguments, IsMutatingCommand(command), out mutationInvocationStarted);
            if (string.Equals(command, "queryWaveThreats", StringComparison.OrdinalIgnoreCase) &&
                adapted["success"]?.Value<bool>() != false)
            {
                bool pulseAvailable = TryGetWavePulse(
                    out bool inWave,
                    out _,
                    out int remainingEnemies);
                _liveEnemyThreatReader.TryEnrich(
                    adapted,
                    pulseAvailable,
                    inWave,
                    remainingEnemies);
            }

            return adapted;
        }
        catch (TargetInvocationException exception)
        {
            Exception inner = exception.InnerException ?? exception;
            string message = "调用自动游玩运行时失败（" + inner.GetType().Name + "）：" + inner.Message;
            return mutationInvocationStarted ? UncertainMutationError(message) : Error(message);
        }
        catch (Exception exception)
        {
            string message = "调用自动游玩运行时失败（" + exception.GetType().Name + "）：" + exception.Message;
            return mutationInvocationStarted ? UncertainMutationError(message) : Error(message);
        }
        finally
        {
            stopwatch.Stop();
            LastCommand = command;
            LastCommandDurationMs = stopwatch.Elapsed.TotalMilliseconds;
            if (LastCommandDurationMs > MaxCommandDurationMs)
            {
                MaxCommand = command;
                MaxCommandDurationMs = LastCommandDurationMs;
            }

            if (LastCommandDurationMs >= SlowCommandThresholdMs)
            {
                SlowCommandCount++;
            }
        }
    }

    public bool TryGetMapProgress(out int stage, out int layer)
    {
        stage = -1;
        layer = -1;
        try
        {
            MapSpawnerMembers? spawnerMembers = TryEnsureMapSpawnerMembers();
            object? spawner = spawnerMembers?.Instance.GetValue(null, null);
            if (spawner == null ||
                spawnerMembers!.CurrentStage.GetValue(spawner, null) is not int currentStage)
            {
                return false;
            }

            stage = currentStage;
            MapUiMembers? mapMembers = TryEnsureMapUiMembers();
            object? map = mapMembers?.Instance.GetValue(null, null);
            if (map != null && mapMembers!.Path.GetValue(map) is IList path && path.Count > 0)
            {
                object? position = path[path.Count - 1];
                if (position != null)
                {
                    PositionYMembers yMembers = ResolvePositionYMembers(position.GetType());
                    object? y = yMembers.Property?.GetValue(position, null) ?? yMembers.Field?.GetValue(position);
                    if (y != null)
                    {
                        layer = Convert.ToInt32(y);
                    }
                }
            }

            return true;
        }
        catch
        {
            stage = -1;
            layer = -1;
            return false;
        }
    }

    private static readonly Regex StageLabelPattern = new(@"^\s*(\d+)\s*-\s*(\d+)\s*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// 当前「章-关」编号（stage 0 起、level 1 起）。优先直接读游戏底部关卡面板上的文字
    /// （「2-2」），与玩家看到的完全一致；面板不可用时退回 GetLayerProgress 的层号换算。
    /// </summary>
    public bool TryGetStageProgress(out int stage, out int level)
    {
        stage = -1;
        level = -1;
        if (TryReadHudStageLabel(out int hudStage, out int hudLevel))
        {
            stage = hudStage;
            level = hudLevel;
            return true;
        }

        if (!TryGetMapProgress(out int _, out int layer)) return false;
        if (!TryGetDisplayProgress(layer, out int displayStage, out int displayLocal)) return false;
        stage = displayStage;
        level = displayLocal + 1;
        return true;
    }

    /// <summary>读取面板上的「章-关」文字；面板未创建或文字还没刷新时返回 false。</summary>
    private bool TryReadHudStageLabel(out int stage, out int level)
    {
        stage = -1;
        level = -1;
        try
        {
            HudStageMembers? members = TryEnsureHudStageMembers();
            if (members == null) return false;

            object? panel = members.Instance.GetValue(null, null);
            if (panel == null) return false;

            object? label = members.RoomText.GetValue(panel);
            if (label == null) return false;

            string? text = ResolveLabelTextProperty(label.GetType())?.GetValue(label) as string;
            if (string.IsNullOrWhiteSpace(text)) return false;

            Match match = StageLabelPattern.Match(text);
            if (!match.Success) return false;

            int parsedStage = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            int parsedLevel = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (parsedStage <= 0 || parsedLevel <= 0) return false;

            stage = parsedStage - 1;
            level = parsedLevel;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 游戏底部关卡面板显示的「章-关」编号。面板用 MultiFunBtn.GetLayerProgress(layer) 把层号
    /// 换算成阶段和段内序号（教学局与流程局规则不同），这里直接复用同一入口，保证工具里的
    /// 章节/关卡与玩家在游戏里看到的一致；面板不可用时退回按 StageStep 切块。
    /// </summary>
    public bool TryGetDisplayProgress(int layer, out int stage, out int local)
    {
        stage = -1;
        local = -1;
        if (layer < 0) return false;

        if (_layerProgressMethod == null && !_layerProgressResolutionFailed)
        {
            Type? panelType = FindType("MetroTD.UISystem.MultiFunBtn");
            _layerProgressMethod = panelType?.GetMethod(
                "GetLayerProgress",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(int), typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() },
                null);
            if (_layerProgressMethod == null) _layerProgressResolutionFailed = true;
        }

        if (_layerProgressMethod != null)
        {
            try
            {
                object?[] arguments = { layer, 0, 0, 0 };
                _layerProgressMethod.Invoke(null, arguments);
                if (arguments[1] is int resolvedStage && arguments[2] is int resolvedLocal
                    && resolvedStage >= 0 && resolvedLocal >= 0)
                {
                    stage = resolvedStage;
                    local = resolvedLocal;
                    return true;
                }
            }
            catch (Exception)
            {
                // 面板还没初始化时退回阶段步长切块。
            }
        }

        int step = 10;
        try
        {
            MapSpawnerMembers? spawnerMembers = TryEnsureMapSpawnerMembers();
            object? spawner = spawnerMembers?.Instance.GetValue(null, null);
            if (spawner != null &&
                spawnerMembers!.StageStep?.GetValue(spawner, null) is int configured &&
                configured > 0)
            {
                step = configured;
            }
        }
        catch (Exception)
        {
            step = 10;
        }

        stage = layer / step;
        local = layer % step;
        return true;
    }

    public bool TryGetMapOpenAnimationProgress(
        out bool openAnimationObserved,
        out bool completed,
        out float normalizedTime)
    {
        openAnimationObserved = false;
        completed = false;
        normalizedTime = 0f;
        if (_roomMapUiInstance == null) return false;

        try
        {
            object? map = _roomMapUiInstance.GetValue(null, null);
            if (map is not Component component ||
                component.gameObject == null ||
                !component.gameObject.activeInHierarchy)
            {
                return false;
            }

            Animator? animator = _roomMapAnimator;
            if (animator == null || animator.gameObject != component.gameObject)
            {
                animator = component.GetComponent<Animator>();
                _roomMapAnimator = animator;
            }
            if (animator == null || !animator.isActiveAndEnabled || animator.layerCount <= 0)
            {
                return false;
            }

            int openStateHash = Animator.StringToHash("Open");
            bool inTransition = animator.IsInTransition(0);
            AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
            bool currentIsOpen = current.IsName("Open") || current.shortNameHash == openStateHash;
            AnimatorStateInfo next = inTransition
                ? animator.GetNextAnimatorStateInfo(0)
                : default;
            bool nextIsOpen = inTransition &&
                              (next.IsName("Open") || next.shortNameHash == openStateHash);

            openAnimationObserved = currentIsOpen || nextIsOpen;
            normalizedTime = nextIsOpen ? next.normalizedTime : current.normalizedTime;
            completed = currentIsOpen && !inTransition && current.normalizedTime >= 1f;
            return true;
        }
        catch
        {
            openAnimationObserved = false;
            completed = false;
            normalizedTime = 0f;
            return false;
        }
    }

    private void InitializeWavePulseContract()
    {
        Type? waveType = FindType("MetroTD.RoomSystem.WaveDurationController");
        _waveControllerInstance = waveType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        _waveIsInWaving = waveType?.GetProperty(
            "isInWaving",
            BindingFlags.Public | BindingFlags.Instance);
        _waveRemainingEnemies = waveType?.GetField(
            "m_lastEnemyCount",
            BindingFlags.NonPublic | BindingFlags.Instance);

        Type? gameType = FindType("MetroTD.GameController");
        _gameControllerInstance = gameType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        _gameIsOver = gameType?.GetProperty(
            "GameIsOver",
            BindingFlags.Public | BindingFlags.Instance);
    }

    private void InitializeWaveFunctionOptionFlowContract()
    {
        Type? runtimeType = FindType("MetroTD.UISystem.WaveFunctionOptionFlowRuntime");
        _waveFunctionOptionFlowInstance = runtimeType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        _waveFunctionOptionFlowHasPendingFlow = runtimeType?.GetProperty(
            "HasPendingFlow",
            BindingFlags.Public | BindingFlags.Instance);
        _waveFunctionOptionFlowDescription = runtimeType?.GetProperty(
            "PendingFlowDescription",
            BindingFlags.Public | BindingFlags.Instance);
    }

    private void InitializeMapAnimationContract()
    {
        _roomMapAnimator = null;
        Type? mapType = FindType("MetroTD.RoomSystem.RoomMapUI");
        _roomMapUiInstance = mapType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
    }

    private void InitializeSettlementRestartContract()
    {
        Type? settlementType = FindType("MetroTD.UISystem.SettlementUI");
        _settlementUiInstance = settlementType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        _settlementUiAgain = settlementType?.GetMethod(
            "Again",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            Type.EmptyTypes,
            null);
    }

    public bool TryRestartAfterDefeat(out string message)
    {
        if (_settlementUiInstance == null || _settlementUiAgain == null)
        {
            InitializeSettlementRestartContract();
        }
        if (_settlementUiInstance == null || _settlementUiAgain == null)
        {
            message = "当前游戏版本暂未提供可读取的原生再来一局入口。";
            return false;
        }

        try
        {
            object? settlement = _settlementUiInstance.GetValue(null, null);
            if (settlement == null || settlement is Component component && !component.gameObject.activeInHierarchy)
            {
                message = "正在等待失败结算页的原生再来一局入口可用。";
                return false;
            }
            _settlementUiAgain.Invoke(settlement, Array.Empty<object>());
            message = "已通过游戏原生再来一局入口开始新局。";
            return true;
        }
        catch (Exception exception)
        {
            Exception actual = exception is TargetInvocationException target && target.InnerException != null
                ? target.InnerException
                : exception;
            message = "原生再来一局入口暂时不可用：" + actual.Message;
            return false;
        }
    }

    private JObject AdaptRuntimeResult(object result)
    {
        if (result is JObject json) return json;
        if (_resultType == null
            || !_resultType.IsInstanceOfType(result)
            || _resultSuccess == null
            || _resultMessage == null
            || _resultData == null
            || _resultSuggestion == null)
        {
            return JObject.FromObject(result);
        }

        return new JObject
        {
            ["success"] = ToJsonToken(_resultSuccess.GetValue(result)),
            ["message"] = ToJsonToken(_resultMessage.GetValue(result)),
            ["data"] = ToJsonToken(_resultData.GetValue(result)),
            ["suggestion"] = ToJsonToken(_resultSuggestion.GetValue(result))
        };
    }

    private JObject InvokeNative(
        string command,
        JObject? arguments,
        bool mutating,
        out bool mutationInvocationStarted)
    {
        mutationInvocationStarted = false;
        if (!_commands.TryGetValue(command, out MethodInfo method))
        {
            return Error("自动游玩命令不可用：" + command);
        }

        string jsonArguments = arguments == null ? "{}" : arguments.ToString(Formatting.None);
        mutationInvocationStarted = mutating;
        object? result = method.Invoke(null, new object[] { jsonArguments });
        if (result == null)
        {
            return mutating
                ? UncertainMutationError("自动游玩写命令已经开始执行，但运行时返回了空结果：" + command)
                : Error("自动游玩运行时返回了空结果：" + command);
        }

        return AdaptRuntimeResult(result);
    }

    internal JObject InvokeNativeCommand(string command, JObject? arguments = null) =>
        InvokeNative(command, arguments, IsMutatingCommand(command), out _);

    private static JToken ToJsonToken(object? value) => value switch
    {
        null => JValue.CreateNull(),
        JToken token => token,
        _ => JToken.FromObject(value)
    };

    public bool IsFrontEndInitializationComplete(out string message)
    {
        const string globalTypeName = "ActFramework_ByHZR.MainLoop.Global";
        Type? globalType = FindType(globalTypeName);
        PropertyInfo? globalInstanceProperty = globalType?.GetProperty(
            "gm",
            BindingFlags.Public | BindingFlags.Static);
        PropertyInfo? sceneInstanceProperty = globalType?.GetProperty(
            "sceneGm",
            BindingFlags.Public | BindingFlags.Static);
        PropertyInfo? isLoadingProperty = globalType?.GetProperty(
            "isLoading",
            BindingFlags.Public | BindingFlags.Instance);
        if (globalInstanceProperty == null || sceneInstanceProperty == null || isLoadingProperty == null)
        {
            message = "正在等待游戏前端就绪契约。";
            return false;
        }

        try
        {
            object? globalInstance = globalInstanceProperty.GetValue(null, null);
            if (globalInstance == null)
            {
                message = "正在等待游戏全局模块实例。";
                return false;
            }

            if (isLoadingProperty.GetValue(globalInstance, null) is not bool isLoading || isLoading)
            {
                message = "正在等待游戏全局模块完成初始化。";
                return false;
            }

            object? sceneInstance = sceneInstanceProperty.GetValue(null, null);
            PropertyInfo? sceneLoadingProperty = sceneInstance?.GetType().GetProperty(
                "isLoading",
                BindingFlags.Public | BindingFlags.Instance);
            if (sceneInstance == null ||
                sceneLoadingProperty?.GetValue(sceneInstance, null) is not bool sceneIsLoading ||
                sceneIsLoading)
            {
                message = "正在等待当前游戏场景完成初始化。";
                return false;
            }

            message = "游戏前端模块已完成初始化。";
            return true;
        }
        catch (Exception exception)
        {
            message = "正在等待可读取的游戏前端状态：" +
                      (exception is TargetInvocationException target && target.InnerException != null
                          ? target.InnerException.Message
                          : exception.Message);
            return false;
        }
    }

    public bool TryDisableCommonModeTutorial(out string message)
    {
        const string panelTypeName = "MetroTD.CharacterSystem.UI.CharacterChooseMainPanel";
        Type? panelType = FindType(panelTypeName);
        FieldInfo? toggleField = panelType?.GetField(
            "tutorToggle",
            BindingFlags.Public | BindingFlags.Instance);
        if (panelType == null || toggleField == null)
        {
            message = "普通模式教程开关契约不可用。";
            return false;
        }

        try
        {
            UnityEngine.Object[] panels = Resources.FindObjectsOfTypeAll(panelType);
            object? panel = panels
                .OfType<Component>()
                .FirstOrDefault(component => component.gameObject.scene.IsValid() && component.gameObject.activeInHierarchy)
                ?? panels.FirstOrDefault();
            object? toggle = panel == null ? null : toggleField.GetValue(panel);
            MethodInfo? setValue = toggle?.GetType().GetMethod(
                "SetValue",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(bool) },
                null);
            PropertyInfo? value = toggle?.GetType().GetProperty(
                "Value",
                BindingFlags.Public | BindingFlags.Instance);
            if (toggle == null || setValue == null || value == null)
            {
                message = "正在等待普通模式教程开关初始化。";
                return false;
            }

            setValue.Invoke(toggle, new object[] { false });
            if (value.GetValue(toggle, null) is not bool enabled || enabled)
            {
                message = "无法验证普通模式教程开关已关闭。";
                return false;
            }

            message = "已关闭普通模式教程开关。";
            return true;
        }
        catch (Exception exception)
        {
            message = "无法关闭普通模式教程开关：" + Unwrap(exception).Message;
            return false;
        }
    }

    public bool TryGetGameMode(out string mode, out string message)
    {
        mode = string.Empty;
        Type? managerType = FindType("GameProgressManager");
        PropertyInfo? instanceProperty = managerType?.GetProperty(
            "Instance",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        PropertyInfo? modeProperty = managerType?.GetProperty(
            "Mode",
            BindingFlags.Public | BindingFlags.Instance);
        if (instanceProperty == null || modeProperty == null)
        {
            message = "游戏模式验证契约不可用。";
            return false;
        }

        try
        {
            object? instance = instanceProperty.GetValue(null, null);
            object? value = instance == null ? null : modeProperty.GetValue(instance, null);
            if (value == null)
            {
                message = "正在等待游戏模式初始化。";
                return false;
            }

            mode = value.ToString() ?? string.Empty;
            message = "当前游戏模式为 " + mode + "。";
            return !string.IsNullOrEmpty(mode);
        }
        catch (Exception exception)
        {
            message = "无法验证当前游戏模式：" + Unwrap(exception).Message;
            return false;
        }
    }

    private static Type? FindType(string fullName) => TypeNameCache.Resolve(fullName);

    private static Type? ResolveTypeAcrossAssemblies(string fullName)
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? type = assembly.GetType(fullName, false);
            if (type != null)
            {
                return type;
            }
        }

        return null;
    }

    private static HudStageMembers? TryEnsureHudStageMembers()
    {
        HudStageMembers? cached = Volatile.Read(ref s_hudStageMembers);
        if (cached != null) return cached;

        lock (HudStageContractSync)
        {
            if (s_hudStageMembers != null) return s_hudStageMembers;

            Type? panelType = FindType("MetroTD.UISystem.MultiFunBtn");
            PropertyInfo? instance = panelType?.GetProperty(
                "Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            FieldInfo? roomText = panelType?.GetField(
                "m_roomText",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (instance == null || roomText == null) return null;

            HudStageMembers members = new(instance, roomText);
            Volatile.Write(ref s_hudStageMembers, members);
            return members;
        }
    }

    private static PropertyInfo? ResolveLabelTextProperty(Type labelType)
    {
        if (LabelTextPropertyCache.TryGetValue(labelType, out PropertyInfo? cached)) return cached;

        PropertyInfo? property = labelType.GetProperty(
            "text",
            BindingFlags.Public | BindingFlags.Instance);
        if (property != null) LabelTextPropertyCache[labelType] = property;
        return property;
    }

    private static MapSpawnerMembers? TryEnsureMapSpawnerMembers()
    {
        MapSpawnerMembers? cached = Volatile.Read(ref s_mapSpawnerMembers);
        if (cached != null) return cached;

        lock (MapProgressContractSync)
        {
            if (s_mapSpawnerMembers != null) return s_mapSpawnerMembers;

            Type? spawnerType = FindType("MetroTD.RoomSystem.RoomMapSpawner");
            if (spawnerType == null) return null;
            PropertyInfo? instance = spawnerType.GetProperty(
                "Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            PropertyInfo? currentStage = spawnerType.GetProperty(
                "CurrentStage",
                BindingFlags.Public | BindingFlags.Instance);
            if (instance == null || currentStage == null) return null;
            PropertyInfo? stageStep = spawnerType.GetProperty(
                "StageStep",
                BindingFlags.Public | BindingFlags.Instance);

            MapSpawnerMembers members = new(instance, currentStage, stageStep);
            Volatile.Write(ref s_mapSpawnerMembers, members);
            return members;
        }
    }

    private static MapUiMembers? TryEnsureMapUiMembers()
    {
        MapUiMembers? cached = Volatile.Read(ref s_mapUiMembers);
        if (cached != null) return cached;

        lock (MapProgressContractSync)
        {
            if (s_mapUiMembers != null) return s_mapUiMembers;

            Type? mapType = FindType("MetroTD.RoomSystem.RoomMapUI");
            if (mapType == null) return null;
            PropertyInfo? instance = mapType.GetProperty(
                "Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            FieldInfo? path = mapType.GetField(
                "path",
                BindingFlags.Public | BindingFlags.Instance);
            if (instance == null || path == null) return null;

            MapUiMembers members = new(instance, path);
            Volatile.Write(ref s_mapUiMembers, members);
            return members;
        }
    }

    private static PositionYMembers ResolvePositionYMembers(Type positionType)
    {
        if (PositionYMemberCache.TryGetValue(positionType, out PositionYMembers? cached)) return cached;

        PropertyInfo? property = positionType.GetProperty(
            "y",
            BindingFlags.Public | BindingFlags.Instance);
        FieldInfo? field = positionType.GetField(
            "y",
            BindingFlags.Public | BindingFlags.Instance);
        PositionYMembers members = new(property, field);
        return PositionYMemberCache.GetOrAdd(positionType, members);
    }

    private sealed class HudStageMembers
    {
        public HudStageMembers(PropertyInfo instance, FieldInfo roomText)
        {
            Instance = instance;
            RoomText = roomText;
        }

        public PropertyInfo Instance { get; }
        public FieldInfo RoomText { get; }
    }

    private sealed class MapSpawnerMembers
    {
        public MapSpawnerMembers(
            PropertyInfo instance,
            PropertyInfo currentStage,
            PropertyInfo? stageStep)
        {
            Instance = instance;
            CurrentStage = currentStage;
            StageStep = stageStep;
        }

        public PropertyInfo Instance { get; }
        public PropertyInfo CurrentStage { get; }
        public PropertyInfo? StageStep { get; }
    }

    private sealed class MapUiMembers
    {
        public MapUiMembers(PropertyInfo instance, FieldInfo path)
        {
            Instance = instance;
            Path = path;
        }

        public PropertyInfo Instance { get; }
        public FieldInfo Path { get; }
    }

    private sealed class PositionYMembers
    {
        public PositionYMembers(PropertyInfo? property, FieldInfo? field)
        {
            Property = property;
            Field = field;
        }

        public PropertyInfo? Property { get; }
        public FieldInfo? Field { get; }
    }

    private static Exception Unwrap(Exception exception) =>
        exception is TargetInvocationException target && target.InnerException != null
            ? target.InnerException
            : exception;

    private static bool IsMutatingCommand(string command) =>
        !command.StartsWith("query", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(command, "previewRailPath", StringComparison.OrdinalIgnoreCase);

    private static JObject InvokeLightweightRewardQuery() =>
        RewardUiRuntimeFallback.TryQueryState(out JObject result)
            ? result
            : LightweightContractUnavailable(
                "queryReward",
                "轻量奖励界面反射契约不可用；已阻止回落到会扫描整个场景的原生 MCP 查询。");

    private static JObject InvokeLightweightRewardSelection(JObject? arguments) =>
        RewardUiRuntimeFallback.TryChooseOption(arguments, out JObject result)
            ? result
            : LightweightContractUnavailable(
                "chooseRewardOption",
                "轻量奖励选择反射契约不可用；本次未点击，并已阻止回落到原生 MCP 写命令。");

    // 游戏 1.237 已移除奖励选择队列与放弃选项，轻量跳过通道不再存在；
    // 这里如实报告不可用，绝不回落到原生写命令。
    private static JObject InvokeLightweightRewardSkip(JObject? arguments) =>
        LightweightContractUnavailable(
            "skipReward",
            "当前游戏版本已移除奖励队列与放弃选项；本次未跳过，请逐项领取或点击全部领取。");

    private static JObject InvokeLightweightWaveFunctionQuery(JObject? arguments)
    {
        string panel = arguments?["panel"]?.Value<string>() ?? string.Empty;
        if (string.Equals(panel, "RepairUI", StringComparison.OrdinalIgnoreCase))
        {
            return RepairUiRuntimeFallback.TryQueryPanelState(out JObject repairState)
                ? repairState
                : LightweightContractUnavailable(
                    "queryEventOptions",
                    "当前无法读取预期的修整面板状态；已阻止回落到原生全场景扫描查询。");
        }

        if (string.Equals(panel, "EventUI", StringComparison.OrdinalIgnoreCase))
        {
            return WaveFunctionUiRuntimeFallback.TryQueryPanelState(out JObject eventState)
                ? eventState
                : LightweightContractUnavailable(
                    "queryEventOptions",
                    "当前无法读取预期的轨神事件面板状态；已阻止回落到原生全场景扫描查询。");
        }

        if (RepairUiRuntimeFallback.TryQueryOptions(out JObject repairOptions))
        {
            return repairOptions;
        }

        if (WaveFunctionUiRuntimeFallback.TryQueryOptions(out JObject eventOptions))
        {
            return eventOptions;
        }

        return LightweightContractUnavailable(
            "queryEventOptions",
            "当前没有可通过轻量契约读取的修整或轨神事件面板；已阻止回落到原生全场景扫描查询。");
    }

    private static JObject InvokeLightweightWaveFunctionSelection(JObject? arguments)
    {
        string panel = arguments?["panel"]?.Value<string>() ?? string.Empty;
        if (string.Equals(panel, "RepairUI", StringComparison.OrdinalIgnoreCase))
        {
            return RepairUiRuntimeFallback.TryChooseOption(arguments, out JObject repairChoice)
                ? repairChoice
                : LightweightContractUnavailable(
                    "chooseWaveFunctionOption",
                    "当前无法绑定活动的修整面板；已阻止按索引回落到原生写命令，请重新查询修整选项。");
        }

        if (string.Equals(panel, "EventUI", StringComparison.Ordinal))
        {
            return WaveFunctionUiRuntimeFallback.TryChooseOption(arguments, out JObject eventChoice)
                ? eventChoice
                : LightweightContractUnavailable(
                    "chooseWaveFunctionOption",
                    "当前无法绑定活动的轨神事件面板；已阻止按索引回落到原生写命令，请重新查询轨神事件选项。");
        }

        return LightweightContractUnavailable(
            "chooseWaveFunctionOption",
            "事件选项写命令缺少有效的 EventUI 或 RepairUI 面板身份；本次未点击，也不会回落到原生索引写入。");
    }

    private static JObject LightweightContractUnavailable(string command, string message) => new()
    {
        ["success"] = false,
        ["message"] = message,
        ["suggestion"] = "当前构建缺少专用轻量契约；已安全停止该操作，不会调用原生全场景扫描实现。",
        ["data"] = new JObject
        {
            ["state"] = new JObject
            {
                ["command"] = command,
                ["contractAvailable"] = false,
                ["nativeFallbackBlocked"] = true,
                ["invocationStarted"] = false
            }
        }
    };

    private static JObject UncertainMutationError(string message) => JObject.FromObject(new
    {
        success = false,
        message,
        suggestion = "写操作的最终状态未知；禁止重放，并优先通过只读状态对账。若无法对账，再重新启动游戏进程。",
        data = new
        {
            state = new
            {
                outcomeUnknown = true,
                needsReconciliation = true,
                uncertaintyOrigin = "bridgeDispatchException",
                invocationStarted = true
            }
        }
    });

    private static JObject Error(string message) => JObject.FromObject(new
    {
        success = false,
        message,
        suggestion = "请确认当前游戏版本包含所需的 GuiGameAutomation.Runtime 契约。",
        data = new { state = new { } }
    });
}

/// <summary>
/// Process-wide cache for game type lookups by full name. Successful lookups are permanent
/// (types never disappear from a loaded assembly); misses are remembered for a short TTL so a
/// type from an assembly loaded later is still discovered without repeating the full
/// AppDomain assembly scan on every frame/second.
/// </summary>
internal sealed class RuntimeTypeNameCache
{
    private sealed class Entry
    {
        public Type? Type;
        public long RetryAtMs;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, Type?> _resolve;
    private readonly Func<long> _clockMs;
    private readonly long _missingRetryMs;

    public RuntimeTypeNameCache(
        Func<string, Type?> resolve,
        Func<long> clockMs,
        long missingRetryMilliseconds)
    {
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
        _missingRetryMs = Math.Max(0L, missingRetryMilliseconds);
    }

    public Type? Resolve(string fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return null;

        if (_entries.TryGetValue(fullName, out Entry? cached))
        {
            if (cached.Type != null) return cached.Type;
            if (_clockMs() < cached.RetryAtMs) return null;
        }

        Type? resolved = _resolve(fullName);
        Entry entry = new() { Type = resolved };
        if (resolved == null)
        {
            entry.RetryAtMs = _clockMs() + _missingRetryMs;
        }

        _entries[fullName] = entry;
        return resolved;
    }
}
