using Loopstructor.AutoPlayer.Core;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 受击闪白时长只替换 AISpineMaterialHandler.PlayHit 的 0.5 秒常量，
/// 不改伤害路径；命令属于只读表现调整，自动游玩期间仍可用。
/// </summary>
public sealed class EnemyHitFlashContractTests
{
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";
    private const string PatchType = "Loopstructor.AutoPlayer.Plugin.EnemyHitFlashPatch";
    private const string Command = "cheat.setEnemyHitFlashSeconds";

    [Fact]
    public void Command_IsAVisualObservationCommand()
    {
        Assert.Contains(Command, CheatCommands.All);
        Assert.False(CheatCommands.IsMutationCommand(Command));
        Assert.True(CheatCommands.IsAutoPlayObservationCommand(Command));
    }

    [Fact]
    public void Controller_DispatchesTheFlashDurationCommand()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition executeCore = RequireMethod(RequireType(assembly, ControllerType), "ExecuteCore");

        Assert.Contains("cheat.setenemyhitflashseconds", LoadedStrings(executeCore));
        Assert.Contains(Calls(executeCore), call => call.DeclaringType.FullName == ControllerType &&
                                                    call.Name == "SetEnemyHitFlashSeconds");
    }

    [Fact]
    public void Patch_TargetsPlayHitAndReplacesTheHardcodedDuration()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "EnemyHitFlashPatch.cs"));

        Assert.Contains("AISpineMaterialHandler", source);
        Assert.Contains("PlayHit", source);
        Assert.Contains("DefaultDuration = 0.5f", source);
        Assert.Contains("TranspilePlayHit", source);
        Assert.Contains("SetDuration", source);
        Assert.DoesNotContain("TakeDamage", source);
    }

    [Fact]
    public void EditorBridge_DispatchesAndReportsTheDuration()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.EditorBridge.Runtime", "UnityEditorCheatBridge.cs"));

        Assert.Contains("CheatCommands.SetEnemyHitFlashSeconds => SetEnemyHitFlashSeconds(arguments)", source);
        Assert.Contains("[\"enemyHitFlashSeconds\"] = EnemyHitFlashPatch.Duration", source);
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
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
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
