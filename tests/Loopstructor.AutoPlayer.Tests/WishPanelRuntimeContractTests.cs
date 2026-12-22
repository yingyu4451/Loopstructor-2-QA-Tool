using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 用假 WishPanel/UIManager 验证桥接的打开、等待与关闭回调绑定路径，
/// 不依赖正在运行的游戏进程。
/// </summary>
public sealed class WishPanelRuntimeContractTests : IDisposable
{
    private const string BridgeTypeName = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    public WishPanelRuntimeContractTests()
    {
        FakeWishPanel.Instance = null;
        FakeUiManager.Current = null;
        FakeSettlementUI.Instance = null;
        FakeRunModeRuntime.Instance = null;
        FakeRunModeRuntime.Active = false;
    }

    public void Dispose()
    {
        FakeWishPanel.Instance = null;
        FakeUiManager.Current = null;
        FakeSettlementUI.Instance = null;
        FakeRunModeRuntime.Instance = null;
        FakeRunModeRuntime.Active = false;
    }

    [Fact]
    public void OpenWishPanel_OpensExistingClosedPanelAndBindsCloseAction()
    {
        (object bridge, Type bridgeType) = CreateBridge();
        FakeWishPanel panel = new();
        FakeWishPanel.Instance = panel;

        object result = InvokeOpen(bridge, bridgeType);

        Assert.True(Success(result));
        Assert.Equal(1, panel.OpenSelfCalls);
        Assert.NotNull(panel.ContinueAction);
    }

    [Fact]
    public void OpenWishPanel_KeepsTheRealSettlementAction()
    {
        (object bridge, Type bridgeType) = CreateBridge();
        FakeWishPanel panel = new() { Opened = true };
        Action settlement = () => { };
        panel.SetContinueAction(settlement);
        FakeWishPanel.Instance = panel;

        object result = InvokeOpen(bridge, bridgeType);

        Assert.True(Success(result));
        Assert.Same(settlement, panel.ContinueAction);
    }

    [Fact]
    public void OpenWishPanel_WaitsForManagerCreationThenBindsCloseAction()
    {
        (object bridge, Type bridgeType) = CreateBridge();
        FakeUiManager manager = new();
        FakeUiManager.Current = manager;

        object result = InvokeOpen(bridge, bridgeType);

        Assert.True(Success(result));
        Assert.Equal(1, manager.OpenUiCalls);
        Assert.Equal("WishPanel", manager.LastKey);
        Assert.True((bool)Data(result)["pending"]!);

        FakeWishPanel panel = new() { Opened = true };
        FakeWishPanel.Instance = panel;
        bridgeType.GetMethod("TickWishPanelOpen", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .Invoke(bridge, null);

        Assert.NotNull(panel.ContinueAction);
    }

    [Theory]
    [InlineData("win", true)]
    [InlineData("lose", false)]
    public void OpenWishPanel_WithOutcome_ContinuesToMatchingSettlementPreviewWithoutProductionSettlement(
        string outcome,
        bool isWin)
    {
        (object bridge, Type bridgeType) = CreateBridge(typeof(FakeSettlementUI));
        FakeWishPanel panel = new();
        FakeWishPanel.Instance = panel;
        FakeSettlementUI settlement = new();
        FakeSettlementUI.Instance = settlement;

        object result = InvokeOpen(bridge, bridgeType, new JObject { ["outcome"] = outcome });

        Assert.True(Success(result));
        Assert.NotNull(panel.ContinueAction);
        panel.ContinueAction!();
        Assert.Equal(0, settlement.FlowCalls);
        Assert.Equal(0, settlement.WinCalls);
        Assert.Equal(0, settlement.LoseCalls);
        Assert.Equal(0, settlement.SaveCalls);
        Assert.Equal(0, settlement.AutoSendCalls);
        Assert.Equal(1, settlement.ShowResultCalls);
        Assert.Equal(isWin, settlement.LastShowResultWin);
        Assert.False(settlement.LastShowResultFlow);
    }

    [Fact]
    public void OpenWishPanel_ActiveFlowWithoutPendingSettlement_StillUsesPurePreview()
    {
        (object bridge, Type bridgeType) = CreateBridge(typeof(FakeSettlementUI), typeof(FakeRunModeRuntime));
        FakeWishPanel panel = new();
        FakeWishPanel.Instance = panel;
        FakeSettlementUI settlement = new();
        FakeSettlementUI.Instance = settlement;
        FakeRunModeRuntime.Active = true;
        FakeRunModeRuntime.Instance = new FakeRunModeRuntime { AwaitingSettlementReturn = false };

        object result = InvokeOpen(bridge, bridgeType, new JObject { ["outcome"] = "win" });

        Assert.True(Success(result));
        panel.ContinueAction!();
        Assert.Equal(1, settlement.ShowResultCalls);
        Assert.True(settlement.LastShowResultWin);
        Assert.False(settlement.LastShowResultFlow);
        Assert.Equal(0, settlement.WinCalls);
        Assert.Equal(0, settlement.LoseCalls);
        Assert.Equal(0, settlement.SaveCalls);
        Assert.Equal(0, settlement.AutoSendCalls);
        Assert.Equal(0, settlement.FlowCalls);
    }

    [Fact]
    public void OpenWishPanel_WhenSafePreviewEntryIsMissing_WarnsAndNeverRunsProductionSettlement()
    {
        List<string> warnings = new();
        (object bridge, Type bridgeType) = CreateBridge(
            typeof(FakeSettlementUINoPreview),
            warningLogger: warnings.Add);
        FakeWishPanel panel = new();
        FakeWishPanel.Instance = panel;
        FakeSettlementUINoPreview settlement = new();
        FakeSettlementUINoPreview.Instance = settlement;

        object result = InvokeOpen(bridge, bridgeType, new JObject { ["outcome"] = "win" });

        Assert.True(Success(result));
        panel.ContinueAction!();
        Assert.Equal(0, settlement.WinCalls);
        Assert.Equal(0, settlement.LoseCalls);
        Assert.Contains(warnings, warning => warning.Contains("预览", StringComparison.Ordinal));
    }

    [Fact]
    public void OpenWishPanel_PendingFlowSettlement_UsesFlowSettlementEntry()
    {
        (object bridge, Type bridgeType) = CreateBridge(typeof(FakeSettlementUI), typeof(FakeRunModeRuntime));
        FakeWishPanel panel = new();
        FakeWishPanel.Instance = panel;
        FakeSettlementUI settlement = new();
        FakeSettlementUI.Instance = settlement;
        FakeRunModeRuntime.Active = true;
        FakeRunModeRuntime.Instance = new FakeRunModeRuntime { AwaitingSettlementReturn = true };

        object result = InvokeOpen(bridge, bridgeType, new JObject { ["outcome"] = "lose" });

        Assert.True(Success(result));
        panel.ContinueAction!();
        Assert.Equal(1, settlement.FlowCalls);
        Assert.False(settlement.LastFlowWin);
        Assert.Equal(0, settlement.WinCalls);
        Assert.Equal(0, settlement.LoseCalls);
        Assert.Equal(0, settlement.ShowResultCalls);
    }

    [Fact]
    public void OpenWishPanel_RejectsUnknownOutcome()
    {
        (object bridge, Type bridgeType) = CreateBridge();

        object result = InvokeOpen(bridge, bridgeType, new JObject { ["outcome"] = "draw" });

        Assert.False(Success(result));
        Assert.Equal("INVALID_WISHLIST_OUTCOME", result.GetType().GetProperty("ErrorCode")!.GetValue(result));
        Assert.Equal(0, FakeUiManager.Current?.OpenUiCalls ?? 0);
    }

    private static (object Bridge, Type Type) CreateBridge(
        Type? settlementType = null,
        Type? runModeRuntimeType = null,
        Action<string>? warningLogger = null)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        System.Reflection.Assembly assembly = System.Reflection.Assembly.LoadFrom(path);
        Type bridgeType = assembly.GetType(BridgeTypeName, throwOnError: true)!;
        object bridge = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(bridgeType);
        bridgeType.GetField("<IsAvailable>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bridge, true);
        bridgeType.GetField("_wishPanelType", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bridge, typeof(FakeWishPanel));
        bridgeType.GetField("_uiManagerType", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bridge, typeof(FakeUiManager));
        bridgeType.GetField("_settlementUiType", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bridge, settlementType);
        bridgeType.GetField("_runModeRuntimeType", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bridge, runModeRuntimeType);
        if (warningLogger != null)
        {
            bridgeType.GetField("_warningLogger", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(bridge, warningLogger);
        }
        return (bridge, bridgeType);
    }

    private static object InvokeOpen(object bridge, Type bridgeType, JObject? arguments = null) =>
        bridgeType.GetMethod("OpenWishPanel", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .Invoke(bridge, new object?[] { arguments ?? new JObject() })!;

    private static bool Success(object result) =>
        (bool)result.GetType().GetProperty("Success")!.GetValue(result)!;

    private static JObject Data(object result) =>
        (JObject)result.GetType().GetProperty("Data")!.GetValue(result)!;

    private abstract class FakeWishPanelBase
    {
        public bool Opened { get; set; }
        public int OpenSelfCalls { get; private set; }

        public void OpenSelf()
        {
            OpenSelfCalls++;
            Opened = true;
        }

        public bool IsOpen() => Opened;
    }

    private sealed class FakeWishPanel : FakeWishPanelBase
    {
        public static FakeWishPanel? Instance { get; set; }

        private Action? m_continueToSettlement;

        public Action? ContinueAction => m_continueToSettlement;

        public void SetContinueAction(Action action) => m_continueToSettlement = action;
    }

    private sealed class FakeUiManager
    {
        public static FakeUiManager? Current { get; set; }

        public int OpenUiCalls { get; private set; }
        public string? LastKey { get; private set; }

        public void OpenUI(string key, Action<object>? openAction)
        {
            OpenUiCalls++;
            LastKey = key;
        }
    }

    private sealed class FakeSettlementUI
    {
        public static FakeSettlementUI? Instance { get; set; }
        public int WinCalls { get; private set; }
        public int LoseCalls { get; private set; }
        public int FlowCalls { get; private set; }
        public int SaveCalls { get; private set; }
        public int AutoSendCalls { get; private set; }
        public int ShowResultCalls { get; private set; }
        public bool LastFlowWin { get; private set; }
        public bool LastShowResultWin { get; private set; }
        public bool LastShowResultFlow { get; private set; }

        public void SettlementWin() => WinCalls++;
        public void SettlementLose() => LoseCalls++;

        public void ShowFlowSettlement(bool isWin)
        {
            FlowCalls++;
            LastFlowWin = isWin;
        }

        public void SaveLegacyResult() => SaveCalls++;
        public void TryAutoSendResultOnce() => AutoSendCalls++;

        // 与游戏 SettlementUI.ShowSettlement 一样有 11 个参数；预览必须直接调用它而跳过
        // SettlementWin/Lose 中的保存、上传与结算确认副作用。
        private void ShowResult(
            bool isWin,
            object? relics,
            object? illustrationPrefab,
            object? portraitSprite,
            object? characterDialogues,
            object? statistics,
            object? legacyDialogue = null,
            bool isFlowSettlement = false,
            Guid classicRunId = default,
            object? characterName = null,
            string? characterFallbackName = null)
        {
            ShowResultCalls++;
            LastShowResultWin = isWin;
            LastShowResultFlow = isFlowSettlement;
        }
    }

    private sealed class FakeSettlementUINoPreview
    {
        public static FakeSettlementUINoPreview? Instance { get; set; }
        public int WinCalls { get; private set; }
        public int LoseCalls { get; private set; }

        public void SettlementWin() => WinCalls++;
        public void SettlementLose() => LoseCalls++;
    }

    private sealed class FakeRunModeRuntime
    {
        public static bool Active { get; set; }
        public static FakeRunModeRuntime? Instance { get; set; }
        public bool AwaitingSettlementReturn { get; set; }
    }
}
