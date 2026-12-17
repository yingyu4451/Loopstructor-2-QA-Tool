using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 无人机等召唤行为自带一套独立参数（如伤害、弹射次数），不能只修改战车黑板。
/// 这里锁定：对象属性页读取召唤行为的参数；修改时按行为实例定位并同步当前召唤物。
/// </summary>
public sealed class SummonAttributeContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    [Fact]
    public void VehicleAttributes_IncludeSummonBehaviourParameters()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition build = RequireMethod(bridge, "BuildEditableAttributes");
        MethodDefinition append = RequireMethod(bridge, "AppendSummonAttributes");
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");

        Assert.Contains(Calls(build), IsCall(BridgeType, "AppendSummonAttributes"));
        Assert.Contains(Calls(append), IsCall(BridgeType, "ReadSummonBehaviours"));
        Assert.Contains(Calls(append), IsCall(BridgeType, "TryReadParameter"));
        Assert.Contains("parameters", LoadedStrings(append));
        Assert.Contains("summon:", LoadedStrings(append));
        Assert.Contains("groupLabel", LoadedStrings(append));
        Assert.Contains("召唤物属性", LoadedStrings(append));
        Assert.Contains("召唤物 · ", LoadedStrings(append));
        Assert.Contains("MetroTD.BattleSystem.AttackBehaviour", LoadedStrings(initialize));
        Assert.Contains("MetroTD.BattleSystem.BasicAgentCreatorBehaviour", LoadedStrings(initialize));
    }

    [Fact]
    public void ModifyVehicle_RoutesSummonParameterIdsAndPropagatesToActiveSummons()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition modify = RequireMethod(bridge, "ModifyObjectAttribute");
        MethodDefinition summonModify = RequireMethod(bridge, "ModifySummonAttribute");
        MethodDefinition propagate = RequireMethod(bridge, "PropagateSummonParameter");

        Assert.Contains(Calls(modify), IsCall(BridgeType, "TryParseSummonAttributeId"));
        Assert.Contains(Calls(modify), IsCall(BridgeType, "ModifySummonAttribute"));
        Assert.Contains("summon:", LoadedStrings(RequireMethod(bridge, "TryParseSummonAttributeId")));
        Assert.Contains("parameters", LoadedStrings(summonModify));
        Assert.Contains(Calls(summonModify), IsCall(BridgeType, "SetParameterBaseValue"));
        Assert.Contains(Calls(summonModify), IsCall(BridgeType, "PropagateSummonParameter"));
        Assert.Contains("affectedSummons", LoadedStrings(summonModify));
        Assert.Contains("OriginBattleSystems", LoadedStrings(propagate));
        Assert.Contains(Calls(propagate), IsCall("UnityEngine.Resources", "FindObjectsOfTypeAll"));
        Assert.Contains(Calls(propagate), IsCall(BridgeType, "FindBlackboardParameter"));
        Assert.Contains(Calls(propagate), IsCall(BridgeType, "SetParameterBaseValue"));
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
}
