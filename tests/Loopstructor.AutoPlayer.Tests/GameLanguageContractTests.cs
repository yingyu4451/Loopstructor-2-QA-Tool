using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 游戏语言切换调用游戏自带的 GuiSettingSaveHandler.ChangeLanguage，
/// 语言列表来自 SO_LocalizationTextCfg 的启用配置；Player 与 Editor 共用同一桥接。
/// </summary>
public sealed class GameLanguageContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";

    [Fact]
    public void Controller_DispatchesLanguageCommandsAndReportsCurrentValue()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        MethodDefinition executeCore = RequireMethod(controller, "ExecuteCore");

        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "QueryGameLanguages"));
        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "SetGameLanguage"));
        Assert.Contains("gameLanguage", LoadedStrings(RequireMethod(controller, "BuildStateData")));
    }

    [Fact]
    public void Bridge_UsesGameSettingHandlerAndEnabledLanguageConfiguration()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");

        Assert.Contains("MetroTD.SaveHandler.GuiSettingSaveHandler", LoadedStrings(initialize));
        Assert.Contains("MetroTD.UISystem.SO_LocalizationTextCfg", LoadedStrings(initialize));
        Assert.Contains("MetroTD.Localization.Language", LoadedStrings(initialize));

        MethodDefinition read = RequireMethod(bridge, "ReadGameLanguage");
        Assert.Contains("SettingInfo", LoadedStrings(read));
        Assert.Contains("language", LoadedStrings(read));

        MethodDefinition collect = RequireMethod(bridge, "TryCollectConfiguredLanguages");
        Assert.Contains("CollectEnabledLanguages", LoadedStrings(collect));
        Assert.Contains(Calls(collect), call => call.Name == "Invoke");

        MethodDefinition set = RequireMethod(bridge, "SetGameLanguage");
        Assert.Contains("ChangeLanguage", LoadedStrings(set));
        Assert.Contains(Calls(set), call => call.DeclaringType.FullName == "System.Enum" && call.Name == "IsDefined");
        Assert.Contains(Calls(set), call => call.Name == "Invoke");
        Assert.Contains(Calls(set), IsCall(BridgeType, "ReadGameLanguage"));
        Assert.Contains(Calls(set), IsCall(BridgeType, "BuildGameLanguageData"));

        MethodDefinition query = RequireMethod(bridge, "QueryGameLanguages");
        Assert.Contains(Calls(query), IsCall(BridgeType, "TryReadGameLanguages"));
        Assert.Contains(Calls(query), IsCall(BridgeType, "BuildGameLanguageData"));
    }

    [Fact]
    public void LanguageMetadata_UsesStableLocaleCodesAndNativeNames()
    {
        Type bridge = LoadRuntimeBridgeType();
        System.Reflection.MethodInfo code = Assert.Single(
            bridge.GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static),
            method => method.Name == "GameLanguageCode");
        System.Reflection.MethodInfo nativeName = Assert.Single(
            bridge.GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static),
            method => method.Name == "GameLanguageNativeName");

        Dictionary<string, string> expectedCodes = new(StringComparer.Ordinal)
        {
            ["SimplifiedChinese"] = "zh",
            ["TraditionalChinese"] = "zh-Hant",
            ["English"] = "en-US",
            ["Japanese"] = "ja-JP",
            ["French"] = "fr",
            ["German"] = "de",
            ["Korean"] = "ko",
            ["Portuguese"] = "pt",
            ["Spanish"] = "es"
        };
        foreach ((string language, string expectedCode) in expectedCodes)
        {
            Assert.Equal(expectedCode, code.Invoke(null, new object[] { language }));
        }

        Assert.Equal("简体中文", nativeName.Invoke(null, new object[] { "SimplifiedChinese" }));
        Assert.Equal("English", nativeName.Invoke(null, new object[] { "English" }));
        Assert.Equal("日本語", nativeName.Invoke(null, new object[] { "Japanese" }));
        Assert.Equal("Français", nativeName.Invoke(null, new object[] { "French" }));
        Assert.Equal("Język polski", nativeName.Invoke(null, new object[] { "Polish" }));
    }

    [Fact]
    public void EditorBridge_DispatchesLanguageCommandsAndReportsCurrentValue()
    {
        string editorBridge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));

        Assert.Contains("CheatCommands.QueryGameLanguages", editorBridge, StringComparison.Ordinal);
        Assert.Contains("m_bridge.QueryGameLanguages()", editorBridge, StringComparison.Ordinal);
        Assert.Contains("CheatCommands.SetGameLanguage => m_bridge.SetGameLanguage(arguments)", editorBridge, StringComparison.Ordinal);
        Assert.Contains("[\"gameLanguage\"]", editorBridge, StringComparison.Ordinal);
    }

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static Type LoadRuntimeBridgeType()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        System.Reflection.Assembly assembly = System.Reflection.Assembly.LoadFrom(path);
        return assembly.GetType(BridgeType, throwOnError: true)!;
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
