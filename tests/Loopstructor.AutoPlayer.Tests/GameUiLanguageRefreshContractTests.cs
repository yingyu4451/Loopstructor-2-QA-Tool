using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 工具切换游戏语言后要补刷游戏里没有监听本地化事件的图鉴、普通事件、领取奖励、基地升级和商店界面。
/// 所有目标成员都由反射访问，这里固定字符串与调用时序，避免反射名和游戏版本脱节。
/// </summary>
public sealed class GameUiLanguageRefreshContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string RefreshType = "Loopstructor.AutoPlayer.Plugin.GameUiLanguageRefresh";

    [Fact]
    public void Helper_TargetsGuideAndNormalEventUiContract()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition helper = RequireType(assembly, RefreshType);
        HashSet<string> strings = WithNestedTypes(helper)
            .SelectMany(type => type.Methods)
            .SelectMany(method => method.Body?.Instructions ?? Enumerable.Empty<Instruction>())
            .Where(instruction => instruction.OpCode == OpCodes.Ldstr)
            .Select(instruction => instruction.Operand as string)
            .Where(value => value != null)
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);

        foreach (string expected in new[]
                 {
                     "MetroTD.UISystem.IllustratedGuidePanel",
                     "MetroTD.UISystem.WaveFunctionNormalUI",
                     "MetroTD.UISystem.WaveFunctionNormalOptionButton",
                     "MetroTD.UISystem.WaveFunctionStoryTextUtility",
                     "MetroTD.BattleSystem.BattleAttributeCfg",
                     "MetroTD.AISystem.EnemyMemoryEnum",
                     "MetroTD.RewardSystem.RewardUIPanel",
                     "MetroTD.RewardSystem.RewardManager",
                     "MetroTD.GameModeSystem.Whitebox.RunWhiteboxBaseUI",
                     "MetroTD.DisposableSystem.DisposableManager",
                     "MetroTD.SuperModuleSystem.SuperModuleManager",
                     "MetroTD.InfoSystem.InfoManager",
                     "MetroTD.ShopUI",
                     "MetroTD.ShopOwnedVehiclePanel",
                     "TMPro.TMP_Text",
                     "Febucci.UI.TextAnimator",
                     "Febucci.UI.TextAnimatorPlayer",
                     "m_tabs", "m_title", "m_description", "m_items", "ShowDetails",
                     "m_currentData", "m_eventTitleText", "SetEventTitle",
                     "m_isTypingStory", "CompleteCurrentTyping",
                     "m_runtimeStoryPieceObjects", "m_currentStoryList", "m_currentItemStoryList",
                     "m_currentChooseItem", "m_eventStoryAppendedCount", "m_itemStoryAppendedCount",
                     "m_choiceHistorySpeaker", "m_choiceHistoryFormat",
                     "m_currentStoryTitleColor", "m_currentStoryContentColor",
                     "m_historyStoryTitleColor", "m_historyStoryContentColor", "m_choiceHistoryColor",
                     "m_currentStyledStoryText", "m_currentStyledStoryTitle", "m_currentStyledStoryContent",
                     "RefreshStoryPieceLayout", "RefreshStoryPieceTextLayout",
                     "m_choiceContentRoot", "m_loadedItem", "ApplyText",
                     "m_choiceSubmitted", "m_choiceViewRect", "RefreshChoiceLayoutNextFrame",
                     "offerDisposable", "offerRelic", "offerVehicleType", "Arguments",
                     "GetDisposableData", "GetSuperModuleDisplayName", "GetVehicleDescription",
                     "m_enter", "DisplayedRewards", "UpdateImmediately",
                     "GetPendingLevelRewardSettlements",
                     "m_formalUpgrade", "RefreshFormalUpgrade",
                     "m_hasRenderedShopData", "m_runtimeItems", "RenderShopData",
                     "m_creator", "RefreshVehicles",
                     "m_managedCompletion", "m_managedExecute", "GetLocalizedString", "Build",
                     "TryGetEnemyAttributeData", "enemyAttributeName",
                     "healthMax", "attackDamage", "moveSpeed", "attackDistance"
                 })
        {
            Assert.Contains(expected, strings);
        }
    }

    [Fact]
    public void Refresh_RefreshesRewardsUpgradesAndShopAfterEvents()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition refresh = RequireMethod(RequireType(assembly, RefreshType), "Refresh");
        List<Instruction> instructions = refresh.Body.Instructions.ToList();

        int events = FindHelperCall(instructions, "RefreshNormalEventPanels");
        int rewards = FindHelperCall(instructions, "RefreshRewardPanels");
        int upgrades = FindHelperCall(instructions, "RefreshBaseUpgradePanels");
        int shop = FindHelperCall(instructions, "RefreshShopPanels");

        Assert.True(events >= 0, "Refresh must refresh the normal event panels.");
        Assert.True(rewards > events, "The reward panel must refresh after the normal event panels.");
        Assert.True(upgrades > rewards, "The base upgrade panels must refresh after the reward panel.");
        Assert.True(shop > upgrades, "The shop panels must refresh after the base upgrade panels.");
    }

    [Fact]
    public void NormalEvent_RefreshesOfferArgumentsBeforeStoryAndOptionText()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition panelRefresh = RequireMethod(RequireType(assembly, RefreshType), "RefreshNormalEventPanel");
        List<Instruction> instructions = panelRefresh.Body.Instructions.ToList();

        int arguments = FindHelperCall(instructions, "RefreshNormalEventOfferArguments");
        int story = FindHelperCall(instructions, "RefreshNormalEventStoryText");
        int buttons = FindHelperCall(instructions, "RefreshNormalEventOptionButtons");

        Assert.True(arguments >= 0, "The normal event refresh must rebuild dynamic offer arguments.");
        Assert.True(story > arguments, "Offer arguments must be refreshed before the story history is rebuilt.");
        Assert.True(buttons > story, "Option texts must be generated after offer arguments are refreshed.");
    }

    [Fact]
    public void SetGameLanguage_CapturesGuideBeforeSwitchAndRefreshesAfter()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition set = RequireMethod(bridge, "SetGameLanguage");
        List<Instruction> instructions = set.Body.Instructions.ToList();

        int changeLanguageString = instructions.FindLastIndex(instruction =>
            instruction.OpCode == OpCodes.Ldstr && (string?)instruction.Operand == "ChangeLanguage");
        int capture = instructions.FindIndex(instruction =>
            instruction.Operand is MethodReference method &&
            method.DeclaringType.FullName == RefreshType &&
            method.Name == "Capture");
        int changeLanguageInvoke = instructions.FindIndex(capture + 1, instruction =>
            instruction.Operand is MethodReference method &&
            method.Name == "Invoke" &&
            (method.DeclaringType.FullName == "System.Reflection.MethodInfo" ||
             method.DeclaringType.FullName == "System.Reflection.MethodBase"));
        int refresh = instructions.FindIndex(instruction =>
            instruction.Operand is MethodReference method &&
            method.DeclaringType.FullName == RefreshType &&
            method.Name == "Refresh");

        Assert.True(changeLanguageString >= 0, "SetGameLanguage must resolve ChangeLanguage.");
        Assert.True(capture > changeLanguageString, "Guide state must be captured after resolving ChangeLanguage.");
        Assert.True(changeLanguageInvoke > capture, "Guide state must be captured before ChangeLanguage runs.");
        Assert.True(refresh > changeLanguageInvoke, "The captured guide state must be refreshed after ChangeLanguage.");
    }

    [Fact]
    public void EditorRuntime_CompilesTheSharedLanguageRefreshHelper()
    {
        string csproj = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime.csproj"));

        Assert.Contains("GameUiLanguageRefresh.cs", csproj, StringComparison.Ordinal);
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

    private static int FindHelperCall(List<Instruction> instructions, string methodName) =>
        instructions.FindIndex(instruction =>
            instruction.Operand is MethodReference method &&
            method.DeclaringType.FullName == RefreshType &&
            method.Name == methodName);

    private static IEnumerable<TypeDefinition> WithNestedTypes(TypeDefinition type)
    {
        yield return type;
        foreach (TypeDefinition nested in type.NestedTypes)
        {
            foreach (TypeDefinition child in WithNestedTypes(nested))
                yield return child;
        }
    }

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
