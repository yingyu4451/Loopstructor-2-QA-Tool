using System.Reflection;
using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Host;
using Loopstructor.AutoPlayer.Manager.Models;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：Host 轮询快照节流、场景/作弊重置后的状态对账，以及 Editor 域重载期间的连接保留。
/// 这些行为不依赖真实游戏进程，避免缺少 Host 集成测试夹具时出现回归盲区。
/// </summary>
public sealed class DesktopHostEngineSyncTests
{
    [Fact]
    public void PollSnapshotGate_RefreshesUnchangedStateAtTwoSecondInterval()
    {
        PollSnapshotGate gate = new();
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(gate.ShouldEmit("same", start));
        Assert.False(gate.ShouldEmit("same", start.AddSeconds(1.999)));
        Assert.True(gate.ShouldEmit("same", start.AddSeconds(2)));
        Assert.False(gate.ShouldEmit("same", start.AddSeconds(3)));
    }

    [Fact]
    public void PollSnapshotGate_EmitsImmediatelyWhenCriticalStateChanges()
    {
        PollSnapshotGate gate = new();
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(gate.ShouldEmit("connected|running", start));
        Assert.False(gate.ShouldEmit("connected|running", start.AddMilliseconds(850)));
        Assert.True(gate.ShouldEmit("connected|paused", start.AddMilliseconds(1700)));
        Assert.False(gate.ShouldEmit("connected|paused", start.AddMilliseconds(2550)));
        Assert.True(gate.ShouldEmit("connected|paused", start.AddSeconds(3.7)));
    }

    [Fact]
    public void CheatSettingApplyTracker_MarksAppliedOnlyAfterSuccessAndRetriesAfterFailure()
    {
        CheatSettingApplyTracker tracker = new();
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(tracker.NeedsApply("enabled", now));
        tracker.RecordSuccess("enabled");
        Assert.False(tracker.NeedsApply("enabled", now.AddMinutes(1)));
        Assert.True(tracker.NeedsApply("disabled", now.AddMinutes(1)));

        tracker.RecordFailure(now);
        Assert.False(tracker.NeedsApply("disabled", now.AddSeconds(4)));
        Assert.True(tracker.NeedsApply("disabled", now.AddSeconds(5)));

        tracker.RecordSuccess("disabled");
        Assert.False(tracker.NeedsApply("disabled", now.AddSeconds(5)));
        tracker.Clear();
        Assert.True(tracker.NeedsApply("disabled", now.AddSeconds(5)));
    }

    [Fact]
    public void DescribePollStatus_IgnoresVolatileFpsTimelineAndActionNoise()
    {
        AutoPlayerStatus baseline = CreateStatus();
        baseline.CurrentFps = 60;
        baseline.OnePercentLowFps = 40;
        baseline.FrameTimeP99Ms = 16;
        baseline.Timeline = new[] { new TimelineEvent { Message = "第一轮", TimestampUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) } };
        baseline.LastMessage = "已选择节点";
        baseline.LastCommand = "selectNode";
        baseline.LastActionAtUtc = new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc);
        baseline.LastRuntimeCommandDurationMs = 4;

        AutoPlayerStatus volatileChanged = CreateStatus();
        volatileChanged.CurrentFps = 12;
        volatileChanged.OnePercentLowFps = 8;
        volatileChanged.FrameTimeP99Ms = 80;
        volatileChanged.Timeline = new[] { new TimelineEvent { Message = "第二轮", TimestampUtc = new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc) } };
        volatileChanged.LastMessage = "已结束波次";
        volatileChanged.LastCommand = "endWave";
        volatileChanged.LastActionAtUtc = new DateTime(2026, 1, 1, 0, 0, 9, DateTimeKind.Utc);
        volatileChanged.LastRuntimeCommandDurationMs = 1200;

        Assert.Equal(
            DesktopHostEngine.DescribePollStatus(baseline),
            DesktopHostEngine.DescribePollStatus(volatileChanged));
    }

    [Fact]
    public void DescribePollStatus_ChangesWhenConnectionOrCheatStateChanges()
    {
        AutoPlayerStatus baseline = CreateStatus();
        string expected = DesktopHostEngine.DescribePollStatus(baseline);

        AutoPlayerStatus runState = CreateStatus();
        runState.RunState = AutoPlayerRunState.Running;
        AutoPlayerStatus stage = CreateStatus();
        stage.Stage = AutomationStage.Battle;
        AutoPlayerStatus detail = CreateStatus();
        detail.StageDetail = "正在切换到下一关";
        AutoPlayerStatus scene = CreateStatus();
        scene.Scene = "BattleScene";
        AutoPlayerStatus cheatMode = CreateStatus();
        cheatMode.CheatModeEnabled = false;
        AutoPlayerStatus enemyIds = CreateStatus();
        enemyIds.EnemyIdsVisible = true;
        AutoPlayerStatus baseGod = CreateStatus();
        baseGod.BaseGodModeEnabled = true;
        AutoPlayerStatus mapSkip = CreateStatus();
        mapSkip.MapSkipEnabled = true;
        AutoPlayerStatus rewardBypass = CreateStatus();
        rewardBypass.RewardChestBypassEnabled = true;
        AutoPlayerStatus hitFlash = CreateStatus();
        hitFlash.EnemyHitFlashSeconds = 1.25f;
        AutoPlayerStatus gameLanguage = CreateStatus();
        gameLanguage.GameLanguage = 3;

        foreach (AutoPlayerStatus changed in new[]
                 {
                     runState, stage, detail, scene, cheatMode,
                     enemyIds, baseGod, mapSkip, rewardBypass, hitFlash, gameLanguage
                 })
        {
            Assert.NotEqual(expected, DesktopHostEngine.DescribePollStatus(changed));
        }
    }

    [Fact]
    public void CheatResyncSignal_TriggersOnSceneSwitchOrCheatDisableOnly()
    {
        Assert.False(DesktopHostEngine.HasCheatResetSignal(false, true, string.Empty, "NewGameScene"));
        Assert.False(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", "NewGameScene"));
        Assert.True(DesktopHostEngine.HasCheatResetSignal(true, false, "NewGameScene", "NewGameScene"));
        Assert.True(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", "BattleScene"));
        Assert.False(DesktopHostEngine.HasCheatResetSignal(true, true, string.Empty, "BattleScene"));
        Assert.False(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", string.Empty));
        // 同名场景重载时名称不变，但实例句柄变化；常驻作弊项/游戏速度必须重新下发。
        Assert.True(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", "NewGameScene", 101, 202));
        Assert.False(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", "NewGameScene", 101, 101));
        Assert.False(DesktopHostEngine.HasCheatResetSignal(true, true, "NewGameScene", "NewGameScene", 0, 202));
    }

    [Fact]
    public void PersistentCheatReconciliation_ReadsLiveStatusInsteadOfCachedMarkers()
    {
        AutoPlayerStatus status = new()
        {
            BaseGodModeEnabled = true,
            MapSkipEnabled = false,
            EnemyIdsVisible = true,
            EnemyBuffsVisible = false
        };

        Assert.True(DesktopHostEngine.IsPersistentCheatApplied(status, "baseGodMode"));
        Assert.False(DesktopHostEngine.IsPersistentCheatApplied(status, "mapSkipEnabled"));
        Assert.True(DesktopHostEngine.IsPersistentCheatApplied(status, "enemyIdsVisible"));
        Assert.False(DesktopHostEngine.IsPersistentCheatApplied(status, "enemyBuffsVisible"));
        Assert.False(DesktopHostEngine.IsPersistentCheatApplied(null, "baseGodMode"));
    }

    [Fact]
    public void GameSpeedReconciliation_RequiresObservedOverrideAndMatchingValue()
    {
        Assert.True(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, true, 3f));
        Assert.True(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, true, 3.00005f));
        Assert.False(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, true, 3.001f));
        Assert.False(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, false, 1f));
        Assert.False(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, true, null));
        Assert.False(DesktopHostEngine.IsGameSpeedSatisfied(true, 3f, null, null));
        Assert.True(DesktopHostEngine.IsGameSpeedSatisfied(false, 3f, false, 1f));
        Assert.False(DesktopHostEngine.IsGameSpeedSatisfied(false, 3f, true, 3f));
    }

    [Fact]
    public async Task PollOnce_ClearsConnectionAndCheatStateWhenGameDirectoryDisappears()
    {
        using TemporaryDirectory temporary = new();
        List<(string Event, object? Payload)> events = new();
        string missingRoot = Path.Combine(temporary.Root, "removed-game");
        await using DesktopHostEngine engine = CreateEngine(Path.Combine(temporary.Root, "data"), events);
        SetField(engine, "_game", new GameInstallValidation
        {
            GameRoot = missingRoot,
            ExecutablePath = Path.Combine(missingRoot, "Skyspine.exe")
        });
        SetField(engine, "_pluginStatus", new PluginInstallStatus { State = PluginState.Enabled });
        SetField(engine, "_trusted", true);
        SetField(engine, "_status", new AutoPlayerStatus
        {
            CheatModeEnabled = true,
            RunState = AutoPlayerRunState.Running
        });
        SetField(engine, "_hello", new BridgeHello { CheatModeEnabled = true });

        await PollOnceAsync(engine);

        JObject snapshot = ReadSnapshot(events);
        AssertJsonNull(snapshot, "game");
        AssertJsonNull(snapshot, "plugin");
        AssertJsonNull(snapshot, "status");
        AssertJsonNull(snapshot, "hello");
        Assert.False(snapshot["connection"]!.Value<bool>("trusted"));
        Assert.Equal("等待选择游戏", snapshot["connection"]!.Value<string>("label"));
        Assert.Equal("原游戏目录已被移动或删除。", snapshot["connection"]!.Value<string>("reason"));
    }

    [Fact]
    public async Task PollOnce_ClearsStaleConnectionWhenPluginIsDisabledAndSkipsUnchangedPoll()
    {
        using TemporaryDirectory temporary = new();
        List<(string Event, object? Payload)> events = new();
        string gameRoot = Path.Combine(temporary.Root, "game");
        Directory.CreateDirectory(gameRoot);
        await using DesktopHostEngine engine = CreateEngine(Path.Combine(temporary.Root, "data"), events);
        SetField(engine, "_game", new GameInstallValidation
        {
            GameRoot = gameRoot,
            ExecutablePath = Path.Combine(gameRoot, "Skyspine.exe")
        });
        SetField(engine, "_pluginStatus", new PluginInstallStatus { State = PluginState.Disabled });
        SetField(engine, "_trusted", true);
        SetField(engine, "_status", new AutoPlayerStatus { CheatModeEnabled = true });
        SetField(engine, "_hello", new BridgeHello { CheatModeEnabled = true });

        await PollOnceAsync(engine);
        await PollOnceAsync(engine);

        JObject snapshot = ReadSnapshot(events);
        Assert.False(snapshot["connection"]!.Value<bool>("trusted"));
        Assert.Equal("插件未启用", snapshot["connection"]!.Value<string>("label"));
        AssertJsonNull(snapshot, "status");
        AssertJsonNull(snapshot, "hello");
    }

    [Fact]
    public async Task PollOnce_WithoutGameSelection_EmitsSnapshotOnceInsteadOfEveryPoll()
    {
        using TemporaryDirectory temporary = new();
        List<(string Event, object? Payload)> events = new();
        await using DesktopHostEngine engine = CreateEngine(Path.Combine(temporary.Root, "data"), events);

        await PollOnceAsync(engine);
        await PollOnceAsync(engine);
        await PollOnceAsync(engine);

        JObject snapshot = ReadSnapshot(events);
        Assert.False(snapshot["connection"]!.Value<bool>("trusted"));
        Assert.Equal("等待选择游戏", snapshot["connection"]!.Value<string>("label"));
    }

    [Fact]
    public async Task PollOnce_KeepsSelectedEditorTargetWhileBridgeReloads()
    {
        using TemporaryDirectory temporary = new();
        List<(string Event, object? Payload)> events = new();
        await using DesktopHostEngine engine = CreateEngine(Path.Combine(temporary.Root, "data"), events);
        SetField(engine, "_selectedEditorInstanceId", "editor-4321");
        SetField(engine, "_editorMissingSinceUtc", (DateTime?)DateTime.UtcNow.AddMinutes(-1));
        SetField(engine, "_trusted", true);
        SetField(engine, "_status", new AutoPlayerStatus { CheatModeEnabled = true });
        SetField(engine, "_editorConnection", new EditorBridgeConnectionResult
        {
            InstanceId = "editor-4321",
            Success = true,
            RuntimeReady = true,
            Message = "Editor 已连接"
        });

        await PollOnceAsync(engine);

        Assert.Equal("editor-4321", GetField<string>(engine, "_selectedEditorInstanceId"));
        Assert.False(GetField<bool>(engine, "_trusted"));
        Assert.Null(GetField<AutoPlayerStatus?>(engine, "_status"));
        JObject snapshot = ReadSnapshot(events);
        Assert.Equal("editor", snapshot["connection"]!.Value<string>("target"));
        Assert.Equal("等待 Unity Editor Bridge", snapshot["connection"]!.Value<string>("label"));
        AssertJsonNull(snapshot, "status");
    }

    [Fact]
    public async Task ApplyEditorState_DoesNotTreatRewardBypassEnabledAsCheatMode()
    {
        using TemporaryDirectory temporary = new();
        List<(string Event, object? Payload)> events = new();
        await using DesktopHostEngine engine = CreateEngine(Path.Combine(temporary.Root, "data"), events);
        AutoPlayerStatus status = new() { CheatModeEnabled = true, RewardChestBypassEnabled = true };
        SetField(engine, "_status", status);

        // 奖励箱旁路命令的回包也有 enabled，但它只表示旁路开关，不是作弊模式。
        InvokePrivate(engine, "ApplyEditorState", new JObject
        {
            ["enabled"] = false,
            ["rewardChestsRemainUnclaimed"] = true
        });
        Assert.True(status.CheatModeEnabled);

        InvokePrivate(engine, "ApplyEditorState", new JObject
        {
            ["available"] = true,
            ["enabled"] = false
        });
        Assert.False(status.CheatModeEnabled);
    }

    private static AutoPlayerStatus CreateStatus() => new()
    {
        RunState = AutoPlayerRunState.Standby,
        Stage = AutomationStage.WaitingForGame,
        StageDetail = "等待连接",
        Scene = "NewGameScene",
        CheatModeEnabled = true,
        EnemyHitFlashSeconds = 0.5f
    };

    private static DesktopHostEngine CreateEngine(
        string dataRoot,
        List<(string Event, object? Payload)> events) =>
        new((name, payload) =>
        {
            events.Add((name, payload));
            return Task.CompletedTask;
        }, CancellationToken.None, dataRoot);

    private static JObject ReadSnapshot(List<(string Event, object? Payload)> events)
    {
        (string Event, object? Payload) entry = Assert.Single(events, item => item.Event == "snapshot");
        return JObject.FromObject(entry.Payload!);
    }

    private static void AssertJsonNull(JObject snapshot, string name)
    {
        JToken? token = snapshot[name];
        Assert.True(token == null || token.Type == JTokenType.Null, name + " 应为空，但实际为 " + token);
    }

    private static async Task PollOnceAsync(DesktopHostEngine engine)
    {
        MethodInfo method = typeof(DesktopHostEngine).GetMethod("PollOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                             ?? throw new InvalidOperationException("找不到 PollOnceAsync。");
        Task task = (Task)(method.Invoke(engine, null)
                           ?? throw new InvalidOperationException("PollOnceAsync 没有返回任务。"));
        await task;
    }

    private static void SetField<T>(DesktopHostEngine engine, string name, T value)
    {
        FieldInfo field = typeof(DesktopHostEngine).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException("找不到字段：" + name);
        field.SetValue(engine, value);
    }

    private static T GetField<T>(DesktopHostEngine engine, string name)
    {
        FieldInfo field = typeof(DesktopHostEngine).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException("找不到字段：" + name);
        return (T)field.GetValue(engine)!;
    }

    private static void InvokePrivate(DesktopHostEngine engine, string name, params object?[] args)
    {
        MethodInfo method = typeof(DesktopHostEngine).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                            ?? throw new InvalidOperationException("找不到方法：" + name);
        method.Invoke(engine, args);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "Loopstructor.HostSync.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
