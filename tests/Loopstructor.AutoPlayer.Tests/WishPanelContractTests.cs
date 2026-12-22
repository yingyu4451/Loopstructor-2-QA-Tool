using Loopstructor.AutoPlayer.Core;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 工具直接打开游戏内 WishPanel，用于检查结算前的愿望单界面；
/// 面板由 UIManager 的 WishPanel 资源键创建，关闭按钮默认只收起面板，
/// 选择胜利/失败分支时再继续展示对应结算预览。
/// </summary>
public sealed class WishPanelContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";
    private const string Command = "cheat.openWishPanel";

    [Fact]
    public void Command_IsAUIOnlyCommandAndStaysBlockedDuringAutomation()
    {
        Assert.Equal(Command, CheatCommands.OpenWishPanel);
        Assert.Contains(Command, CheatCommands.All);
        Assert.False(CheatCommands.IsMutationCommand(Command));
        // 打开全屏面板会打断自动游玩，但不需要写作弊标记。
        Assert.False(CheatCommands.IsAutoPlayObservationCommand(Command));
    }

    [Theory]
    [InlineData(null, true, "")]
    [InlineData("", true, "")]
    [InlineData("none", true, "")]
    [InlineData("win", true, "win")]
    [InlineData("LOSE", true, "lose")]
    [InlineData("draw", false, "")]
    public void WishOutcome_NormalizesSupportedBranches(string? value, bool valid, string expected)
    {
        Assert.Equal(valid, CheatWishPanelOutcomes.TryNormalize(value, out string outcome));
        Assert.Equal(expected, outcome);
    }

    [Fact]
    public void Controller_DispatchesAndTicksTheWishPanelOpen()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        MethodDefinition executeCore = RequireMethod(controller, "ExecuteCore");
        MethodDefinition tick = RequireMethod(controller, "Tick");

        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "OpenWishPanel"));
        Assert.Contains(Calls(tick), IsCall(BridgeType, "TickWishPanelOpen"));
    }

    [Fact]
    public void Bridge_UsesTheWishPanelKeyAndBindsTheCloseAction()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");
        MethodDefinition open = RequireMethod(bridge, "OpenWishPanel");
        MethodDefinition openViaManager = RequireMethod(bridge, "TryOpenWishPanelViaManager");
        MethodDefinition openSelf = RequireMethod(bridge, "TryOpenWishPanelSelf");
        MethodDefinition bindClose = RequireMethod(bridge, "BindWishPanelCloseAction");

        Assert.Contains("MetroTD.UISystem.WishPanel", LoadedStrings(initialize));
        Assert.Contains("MetroTD.UISystem.SettlementUI", LoadedStrings(initialize));
        Assert.Contains("ActFramework_ByHZR.UI.UIManager", LoadedStrings(initialize));
        Assert.Contains("WishPanel", LoadedStrings(openViaManager));
        Assert.Contains("OpenSelf", LoadedStrings(openSelf));
        Assert.Contains("IsOpen", LoadedStrings(RequireMethod(bridge, "IsWishPanelOpen")));
        Assert.Contains("m_continueToSettlement", LoadedStrings(bindClose));
        Assert.Contains("ShowFlowSettlement", LoadedStrings(RequireMethod(bridge, "ContinueWishPanelAfterClose")));
        Assert.Contains(Calls(open), IsCall(BridgeType, "TryOpenWishPanelViaManager"));
        Assert.Contains(Calls(open), IsCall(BridgeType, "BindWishPanelCloseAction"));
        Assert.Contains(Calls(open), IsCall(BridgeType, "IsWishPanelOpen"));

        string source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.Plugin",
            "CheatRuntimeBridge.cs"));
        Assert.Contains("string.Equals(method.Name, \"OpenUI\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Bridge_WishPreviewNeverCallsProductionSettlementEntries()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition continueAfterClose = RequireMethod(bridge, "ContinueWishPanelAfterClose");
        MethodDefinition preview = RequireMethod(bridge, "TryShowClassicSettlementPreview");
        MethodDefinition hookReturn = RequireMethod(bridge, "HookSettlementPreviewReturn");
        MethodDefinition hookReturnButton = RequireMethod(bridge, "HookSettlementPreviewReturnButton");

        foreach (MethodDefinition method in new[] { continueAfterClose, preview })
        {
            Assert.DoesNotContain("SettlementWin", LoadedStrings(method));
            Assert.DoesNotContain("SettlementLose", LoadedStrings(method));
            Assert.DoesNotContain(
                Calls(method),
                call => call.Name is "SettlementWin" or "SettlementLose");
        }

        // 胜利/失败预览必须直接走 ShowResult，跳过 SaveLegacyResultAsync / TryAutoSendResultOnce。
        Assert.Contains("ShowResult", LoadedStrings(preview));
        Assert.Contains("AutoSpawnTotalData", LoadedStrings(preview));
        Assert.Contains(Calls(continueAfterClose), IsCall(BridgeType, "TryShowClassicSettlementPreview"));
        Assert.Contains(Calls(continueAfterClose), IsCall(BridgeType, "HookSettlementPreviewReturn"));

        // 预览返回按钮必须移除游戏自己的 ReturnMenu，只关闭面板，不确认结算或切换场景。
        Assert.Contains(Calls(hookReturn), IsCall(BridgeType, "HookSettlementPreviewReturnButton"));
        Assert.Contains("ReturnMenu", LoadedStrings(hookReturnButton));
        // CloseSelf 在关闭回调的闭包方法里（编译器生成嵌套类型）。
        Assert.Contains("CloseSelf", StringsIncludingNested(bridge));
        Assert.Contains(Calls(hookReturnButton), call => call.Name == "RemoveListener");
        Assert.Contains(Calls(hookReturnButton), call => call.Name == "AddListener");
    }

    [Fact]
    public void EditorBridge_DispatchesAndTicksTheWishPanelOpen()
    {
        string editorBridge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));

        Assert.Contains("CheatCommands.OpenWishPanel => m_bridge.OpenWishPanel(arguments)", editorBridge, StringComparison.Ordinal);
        Assert.Contains("m_bridge.TickWishPanelOpen()", editorBridge, StringComparison.Ordinal);
    }

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static TypeDefinition RequireType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.Types.Single(type => type.FullName == fullName);

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static IEnumerable<string> LoadedStrings(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static IEnumerable<string> StringsIncludingNested(TypeDefinition type) =>
        type.Methods
            .Where(method => method.HasBody)
            .SelectMany(LoadedStrings)
            .Concat(type.NestedTypes.SelectMany(StringsIncludingNested));

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Loopstructor.AutoPlayer.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
