using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// Editor Play Mode 关闭作弊时必须像 Player 的 CheatController 一样取消遗物批处理任务；
/// 否则 Tick 在禁用后直接返回，任务会永远停留在 running，查询状态也无法结束。
/// </summary>
public sealed class EditorCheatRelicTaskContractTests
{
    [Fact]
    public void EditorResetEffects_CancelsBothRelicBatchJobs()
    {
        string source = ReadSource("UnityEditorCheatBridge.cs");
        string reset = ExtractMethodBody(source, "private void ResetEditorEffects()");

        Assert.Contains("m_bridge.CancelGrantAllRelics(", reset, StringComparison.Ordinal);
        Assert.Contains("m_bridge.CancelRemoveAllRelics(", reset, StringComparison.Ordinal);
        Assert.Contains("m_bridge.ResetTransientFeatures();", reset, StringComparison.Ordinal);
    }

    [Fact]
    public void EditorDisablePath_CancelsJobsEvenThoughTickReturnsEarly()
    {
        string source = ReadSource("UnityEditorCheatBridge.cs");
        string execute = ExtractMethodBody(source, "public EditorCheatResponse Execute(string command, JObject arguments)");
        Assert.Contains("if (!m_enabled) ResetEditorEffects();", execute, StringComparison.Ordinal);
        string tick = ExtractMethodBody(source, "public void Tick()");
        Assert.Contains("if (!IsAvailable || !m_enabled) return;", tick, StringComparison.Ordinal);
    }

    [Fact]
    public void PlayerCheatDisable_CancelsTheSameTwoJobs()
    {
        string source = ReadSource("CheatController.cs");
        string setEnabled = ExtractMethodBody(source, "private CheatExecutionResult SetEnabled(bool enabled)");
        Assert.Contains("_runtime.CancelGrantAllRelics(", setEnabled, StringComparison.Ordinal);
        Assert.Contains("_runtime.CancelRemoveAllRelics(", setEnabled, StringComparison.Ordinal);
    }

    [Fact]
    public void Bridge_CancelledRelicJobsReportTerminalStateToQueries()
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
            Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll"));
        TypeDefinition bridge = assembly.MainModule.Types.Single(type =>
            type.FullName == "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge");
        TypeDefinition grantJob = bridge.NestedTypes.Single(type => type.Name == "GrantAllRelicsJob");
        TypeDefinition removeJob = bridge.NestedTypes.Single(type => type.Name == "RelicRemovalJob");

        Assert.Contains(
            Calls(RequireMethod(bridge, "CancelGrantAllRelics")),
            call => call.DeclaringType.Name == "GrantAllRelicsJob" && call.Name == "Cancel");
        Assert.Contains(
            Calls(RequireMethod(bridge, "BuildGrantAllRelicsState")),
            call => call.DeclaringType.Name == "GrantAllRelicsJob" && call.Name == "ToData");
        Assert.Contains("cancelled", LoadedStrings(RequireMethod(grantJob, "Cancel")));

        Assert.Contains(
            Calls(RequireMethod(bridge, "CancelRemoveAllRelics")),
            call => call.DeclaringType.Name == "RelicRemovalJob" && call.Name == "Cancel");
        Assert.Contains(
            Calls(RequireMethod(bridge, "BuildRemoveAllRelicsState")),
            call => call.DeclaringType.Name == "RelicRemovalJob" && call.Name == "ToData");
        Assert.Contains("cancelled", LoadedStrings(RequireMethod(removeJob, "Cancel")));
    }

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static IEnumerable<string> LoadedStrings(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static string ReadSource(string fileName)
    {
        string directory = fileName == "CheatController.cs"
            ? Path.Combine("src", "Loopstructor.AutoPlayer.Plugin")
            : Path.Combine("src", "Loopstructor.AutoPlayer.EditorBridge.Runtime");
        string path = Path.Combine(FindRepositoryRoot(), directory, fileName);
        Assert.True(File.Exists(path), "Source file was not found: " + path);
        return File.ReadAllText(path);
    }

    private static string ExtractMethodBody(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "Method signature was not found: " + signature);
        int brace = source.IndexOf('{', start);
        Assert.True(brace > start, "Method body was not found: " + signature);
        int depth = 0;
        for (int index = brace; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(brace, index - brace + 1);
            }
        }

        throw new InvalidOperationException("Method body was not terminated: " + signature);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Loopstructor.AutoPlayer.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("未找到仓库根目录（Loopstructor.AutoPlayer.sln）。");
    }
}
