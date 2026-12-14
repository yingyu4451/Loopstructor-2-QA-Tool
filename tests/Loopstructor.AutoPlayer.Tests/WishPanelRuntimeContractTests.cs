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
    }

    public void Dispose()
    {
        FakeWishPanel.Instance = null;
        FakeUiManager.Current = null;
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

    private static (object Bridge, Type Type) CreateBridge()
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
        return (bridge, bridgeType);
    }

    private static object InvokeOpen(object bridge, Type bridgeType) =>
        bridgeType.GetMethod("OpenWishPanel", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .Invoke(bridge, null)!;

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
}
