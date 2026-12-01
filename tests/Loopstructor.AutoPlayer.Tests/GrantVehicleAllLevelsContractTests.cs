using Loopstructor.AutoPlayer.Core;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// “获取全部星级”必须按当前战车 family 枚举等级，并逐级复用现有获取战车入口；
/// 这里锁定命令白名单、Player/Editor 分发和等级聚合结果字段。
/// </summary>
public sealed class GrantVehicleAllLevelsContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";
    private const string Command = "cheat.grantVehicleAllLevels";

    [Fact]
    public void Command_IsRegisteredAsAnAuditedMutation()
    {
        Assert.Contains(Command, CheatCommands.All);
        Assert.True(CheatCommands.IsMutationCommand(Command));
        Assert.False(CheatCommands.IsAutoPlayObservationCommand(Command));
    }

    [Fact]
    public void Controller_DispatchesTheAllLevelsMutation()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition executeCore = RequireMethod(RequireType(assembly, ControllerType), "ExecuteCore");

        Assert.Contains("cheat.grantvehiclealllevels", LoadedStrings(executeCore));
        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "GrantVehicleAllLevels"));
    }

    [Fact]
    public void Bridge_ResolvesFamilyLevelsAndReusesGrantVehicle()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition grant = RequireMethod(RequireType(assembly, BridgeType), "GrantVehicleAllLevels");

        Assert.Contains(Calls(grant), IsCall(BridgeType, "GrantVehicle"));
        Assert.Contains(Calls(grant), IsCall(BridgeType, "VehicleFamily"));
        Assert.Contains("requestedLevels", LoadedStrings(grant));
        Assert.Contains("grantedCount", LoadedStrings(grant));
        Assert.Contains("VEHICLE_LEVELS_MISSING", LoadedStrings(grant));
        Assert.DoesNotContain(Calls(grant), IsCall(BridgeType, "RemoveVehicle"));
    }

    [Fact]
    public void EditorBridge_DispatchesTheAllLevelsMutation()
    {
        string root = FindRepositoryRoot();
        string source = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.EditorBridge.Runtime", "UnityEditorCheatBridge.cs"));
        Assert.Contains("CheatCommands.GrantVehicleAllLevels => m_bridge.GrantVehicleAllLevels(arguments)", source);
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
