using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 游戏内 Ctrl+A / Ctrl+D 切换语言依赖 Input System 的 A/D 与 Ctrl 键状态，
/// 并在文本输入框获得焦点时让出按键；Player 与 Editor Play Mode 共用同一语言循环入口。
/// </summary>
public sealed class GameLanguageHotkeyContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";
    private const string ReaderType = "Loopstructor.AutoPlayer.Plugin.GameHotkeyReader";

    [Fact]
    public void Reader_DetectsCtrlAAndDAndIgnoresTextInputFields()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition reader = RequireType(assembly, ReaderType);
        HashSet<string> strings = reader.Methods
            .SelectMany(method => method.Body?.Instructions ?? Enumerable.Empty<Instruction>())
            .Where(instruction => instruction.OpCode == OpCodes.Ldstr)
            .Select(instruction => instruction.Operand as string)
            .Where(value => value != null)
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);

        foreach (string expected in new[]
                 {
                     "aKey", "dKey", "leftCtrlKey", "rightCtrlKey", "isPressed",
                     "wasPressedThisFrame",
                     "UnityEngine.EventSystems.EventSystem",
                     "currentSelectedGameObject",
                     "TMPro.TMP_InputField",
                     "UnityEngine.UI.InputField"
                 })
        {
            Assert.Contains(expected, strings);
        }

        MethodDefinition direction = RequireMethod(reader, "LanguageDirectionThisFrame");
        Assert.Contains(Calls(direction), call =>
            call.DeclaringType.FullName == ReaderType && call.Name == "IsTextInputFocused");
    }

    [Fact]
    public void Bridge_CyclesEnabledLanguagesAndReportsBoundary()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition cycle = RequireMethod(bridge, "CycleGameLanguage");

        Assert.Contains(Calls(cycle), call =>
            call.DeclaringType.FullName == BridgeType && call.Name == "TryReadGameLanguages");
        Assert.Contains(Calls(cycle), call =>
            call.DeclaringType.FullName == BridgeType && call.Name == "SetGameLanguage");
        Assert.Contains("已到达可用语言列表的边界。", LoadedStrings(cycle));
    }

    [Fact]
    public void PlayerAndEditor_PollLanguageShortcutsOutsideFHotkeyGate()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        MethodDefinition tick = RequireMethod(controller, "Tick");
        MethodDefinition languagePoll = RequireMethod(controller, "PollLanguageHotkeys");

        Assert.Contains(Calls(tick), call =>
            call.DeclaringType.FullName == ControllerType && call.Name == "PollLanguageHotkeys");
        Assert.Contains(Calls(languagePoll), call =>
            call.DeclaringType.FullName == ReaderType && call.Name == "LanguageDirectionThisFrame");
        Assert.Contains(Calls(languagePoll), call =>
            call.DeclaringType.FullName == BridgeType && call.Name == "CycleGameLanguage");

        string editorBridge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));
        Assert.Contains("private void PollLanguageHotkeys()", editorBridge, StringComparison.Ordinal);
        Assert.Contains("m_hotkeys.LanguageDirectionThisFrame()", editorBridge, StringComparison.Ordinal);
        Assert.Contains("m_bridge.CycleGameLanguage(", editorBridge, StringComparison.Ordinal);
        Assert.Contains("PollLanguageHotkeys();", editorBridge, StringComparison.Ordinal);
        Assert.Contains("status[\"gameLanguage\"] = m_bridge.GameLanguage", editorBridge, StringComparison.Ordinal);
    }

    [Fact]
    public void PlayerStatus_ReportsObservedGameLanguage()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition autoPlay = RequireType(assembly, "Loopstructor.AutoPlayer.Plugin.AutoPlayController");
        Assert.Contains(autoPlay.Fields, field => field.Name == "_observedGameLanguage");
        Assert.Contains(autoPlay.Methods, method => method.Name == "SetObservedGameLanguage");

        MethodDefinition snapshot = RequireMethod(autoPlay, "Snapshot");
        Assert.Contains(Calls(snapshot), call =>
            call.DeclaringType.FullName == "Loopstructor.AutoPlayer.Core.AutoPlayerStatus" &&
            call.Name == "set_GameLanguage");

        TypeDefinition controller = RequireType(assembly, ControllerType);
        Assert.Contains(Calls(RequireMethod(controller, "RefreshObservedGameLanguage")), call =>
            call.DeclaringType.FullName == "Loopstructor.AutoPlayer.Plugin.AutoPlayController" &&
            call.Name == "SetObservedGameLanguage");
        Assert.Contains(Calls(RequireMethod(controller, "Execute")), call =>
            call.DeclaringType.FullName == ControllerType && call.Name == "RefreshObservedGameLanguage");
        Assert.Contains(Calls(RequireMethod(controller, "Tick")), call =>
            call.DeclaringType.FullName == ControllerType && call.Name == "RefreshObservedGameLanguage");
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
