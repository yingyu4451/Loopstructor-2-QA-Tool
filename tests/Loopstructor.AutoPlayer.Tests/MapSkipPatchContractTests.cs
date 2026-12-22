using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class MapSkipPatchContractTests
{
    private const string PatchType = "Loopstructor.AutoPlayer.Plugin.MapSkipPatch";
    private const string VisibilityPolicyType = "Loopstructor.AutoPlayer.Core.MapJumpVisibilityPolicy";

    [Fact]
    public void Tick_UsesFutureOnlyVisibilityPolicy()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition patch = assembly.MainModule.Types.Single(type => type.FullName == PatchType);

        Assert.DoesNotContain(patch.Methods, method => method.Name == "RevealAllLoadedNodes");
        Assert.Contains(Calls(RequireMethod(patch, "Tick")), IsCall(PatchType, "RevealFutureLoadedNodes"));
        Assert.Contains(
            Calls(RequireMethod(patch, "RevealFutureLoadedNodes")),
            IsCall(VisibilityPolicyType, "ShouldExposeForFreeJump"));
        Assert.Contains(
            Calls(RequireMethod(patch, "TryResolveCurrentProgressLayer")),
            IsCall(VisibilityPolicyType, "ResolveCurrentLayer"));
    }

    [Fact]
    public void Tick_ThrottlesPureRefreshButHandlesPendingTargetsImmediately()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition patch = assembly.MainModule.Types.Single(type => type.FullName == PatchType);
        Instruction[] instructions = RequireMethod(patch, "Tick").Body.Instructions.ToArray();

        int pendingRead = Array.FindIndex(
            instructions,
            instruction => instruction.OpCode.Code == Code.Ldsflda &&
                           instruction.Operand is FieldReference field &&
                           field.Name == "_pendingTarget");
        int timeCall = Array.FindIndex(
            instructions,
            instruction => instruction.Operand is MethodReference call &&
                           call.DeclaringType.FullName == "UnityEngine.Time" &&
                           call.Name == "get_realtimeSinceStartup");
        int nextRefreshRead = Array.FindIndex(
            instructions,
            instruction => instruction.OpCode.Code == Code.Ldsfld &&
                           instruction.Operand is FieldReference field &&
                           field.Name == "_nextRevealAt");
        int nextRefreshStore = Array.FindIndex(
            instructions,
            instruction => instruction.OpCode.Code == Code.Stsfld &&
                           instruction.Operand is FieldReference field &&
                           field.Name == "_nextRevealAt");

        Assert.True(pendingRead >= 0 && pendingRead < timeCall,
            "Tick must read the pending jump target before the refresh throttle so pending jumps stay immediate.");
        Assert.True(timeCall >= 0 && timeCall < nextRefreshRead && nextRefreshRead < nextRefreshStore,
            "Pure reachability refresh must be throttled by a timestamp.");

        FieldDefinition interval = patch.Fields.Single(field => field.Name == "RevealRefreshIntervalSeconds");
        Assert.True(interval.HasConstant);
        float seconds = Convert.ToSingle(interval.Constant);
        Assert.InRange(seconds, 0.05f, 0.25f);
    }

    [Fact]
    public void RevealFutureLoadedNodes_UsesTheCachedCanReadyProperty()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition patch = assembly.MainModule.Types.Single(type => type.FullName == PatchType);
        MethodDefinition reveal = RequireMethod(patch, "RevealFutureLoadedNodes");
        Instruction[] instructions = reveal.Body.Instructions.ToArray();

        Assert.Contains(
            patch.Fields,
            field => field.Name == "_canReadyProperty"
                     && field.FieldType.FullName == "System.Reflection.PropertyInfo"
                     && field.IsStatic);
        Assert.Contains(
            RequireMethod(patch, "Install").Body.Instructions,
            instruction => instruction.OpCode.Code == Code.Stsfld &&
                           instruction.Operand is FieldReference field &&
                           field.Name == "_canReadyProperty");
        Assert.Contains(
            instructions,
            instruction => instruction.OpCode.Code == Code.Ldsfld &&
                           instruction.Operand is FieldReference field &&
                           field.Name == "_canReadyProperty");
        Assert.DoesNotContain(Calls(reveal), IsCall("HarmonyLib.AccessTools", "Property"));
        Assert.DoesNotContain(
            Calls(reveal),
            call => call.DeclaringType.FullName == "System.Type" && call.Name == "GetProperty");
    }

    [Fact]
    public void SingletonAndMemberLookups_ReuseCachedAccessors()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition patch = assembly.MainModule.Types.Single(type => type.FullName == PatchType);

        Assert.Contains(patch.Fields, field => field.Name == "SingletonAccessors");
        Assert.Contains(patch.Fields, field => field.Name == "MemberAccessors");
        Assert.DoesNotContain(
            Calls(RequireMethod(patch, "TryGetSingleton")),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
        Assert.DoesNotContain(
            Calls(RequireMethod(patch, "GetMember")),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
        Assert.Contains(
            Calls(RequireMethod(patch, "GetSingletonAccessor")),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
        Assert.Contains(
            Calls(RequireMethod(patch, "GetMemberAccessor")),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
    }

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;
}
