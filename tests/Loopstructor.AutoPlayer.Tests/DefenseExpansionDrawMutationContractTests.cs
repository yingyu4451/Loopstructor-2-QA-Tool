using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：额外闭环的拖线扩建（drawRailPath）必须和插点/移动一样经过
/// PendingDefenseMutationGuard 写一次事务。此前用 ExecuteWithResult(optional) 发起写，
/// Pending 被当成失败并 Finish，导致写 guard 从未 armed、下一次扩建可能再次画轨。
/// </summary>
public sealed class DefenseExpansionDrawMutationContractTests
{
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.AutoPlayController";
    private const string GuardType = "Loopstructor.AutoPlayer.Core.PendingDefenseMutationGuard";
    private const string DecisionEngineType = "Loopstructor.AutoPlayer.Core.BattleDecisionEngine";

    [Fact]
    public void DrawExpansion_IssuesOneGuardedStructuralMutation_AndKeepsClearFailurePath()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        TypeDefinition steps = controller.NestedTypes.Single(type => type.Name == "DefenseMaintenanceStep");
        MethodDefinition maintain = RequireMethod(controller, "TryMaintainDefense");
        Instruction[] draw = SwitchCase(maintain, EnumValue(steps, "DrawExpansion"));

        int issue = FindCall(draw, ControllerType, "IssueGuardedDefenseMutation");
        Assert.True(issue >= 0, "DrawExpansion must issue its write through the guarded structural mutation path.");
        Assert.Equal(-1, FindCall(draw, ControllerType, "ExecuteWithResult"));
        Assert.Equal(-1, FindCall(draw, ControllerType, "Execute"));

        int rejection = FindCall(draw, ControllerType, "RememberRejectedDefenseExpansionPath", issue + 1);
        int verifyStore = FindEnumFieldStore(
            draw,
            "_defenseMaintenanceStep",
            EnumValue(steps, "VerifyExpansionRail"),
            issue + 1);
        int guardReset = FindCall(draw, GuardType, "Reset", issue + 1);

        Assert.True(issue < guardReset, "An explicit draw failure must release the structural guard.");
        Assert.True(issue < rejection, "An explicit draw failure must still reject the expansion path.");
        Assert.True(rejection < verifyStore,
            "The pending/success path must advance to VerifyExpansionRail instead of being treated as a failure.");
    }

    [Fact]
    public void DrawExpansion_PendingWriteArmsTheStructuralGuardBeforeInvoking()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        MethodDefinition issue = RequireMethod(controller, "IssueGuardedDefenseMutation");
        Instruction[] instructions = issue.Body.Instructions.ToArray();

        int arm = FindCall(instructions, GuardType, "TryArm");
        int markIssued = FindCall(instructions, GuardType, "MarkInvocationIssued");
        int invoke = FindCall(instructions, "Loopstructor.AutoPlayer.Plugin.RuntimeBridge", "Invoke");
        int classify = FindCall(instructions, "Loopstructor.AutoPlayer.Core.RuntimeResultInspector", "Classify");
        int markUnknown = FindCall(instructions, GuardType, "MarkOutcomeUnknown");

        Assert.True(arm >= 0 && arm < markIssued && markIssued < invoke,
            "The one-shot guard must be armed and marked issued before the runtime write is invoked.");
        Assert.True(invoke < classify && classify < markUnknown,
            "Pending/Unsafe write outcomes must keep the guard armed as outcome-unknown for read-only reconciliation.");
    }

    [Fact]
    public void VerifyExpansionRail_ReconcilesWithoutResending_AndReleasesGuardOnDeterminedOutcome()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition controller = RequireType(assembly, ControllerType);
        TypeDefinition steps = controller.NestedTypes.Single(type => type.Name == "DefenseMaintenanceStep");
        MethodDefinition maintain = RequireMethod(controller, "TryMaintainDefense");
        Instruction[] verify = SwitchCase(maintain, EnumValue(steps, "VerifyExpansionRail"));

        int verification = FindCall(verify, DecisionEngineType, "VerifyDefenseExpansionRail");
        int verifiedReset = FindCall(verify, GuardType, "Reset", verification + 1);
        int nextStepStore = FindEnumFieldStore(
            verify,
            "_defenseMaintenanceStep",
            EnumValue(steps, "VerifyExpansion"),
            verification + 1);
        int armed = FindCall(verify, GuardType, "get_IsArmed");
        int timeout = FindCall(verify, GuardType, "HasTimedOut", Math.Max(0, armed) + 1);

        Assert.True(verification >= 0, "VerifyExpansionRail must reconcile the draw result with a read-only query.");
        Assert.True(verifiedReset > verification,
            "A verified expansion draw must release the structural guard before continuing maintenance.");
        Assert.True(verifiedReset < nextStepStore,
            "The structural guard must be released before VerifyExpansion advances.");
        Assert.True(armed >= 0 && timeout > armed,
            "An unresolved guarded draw must stay read-only and be bounded by the guard timeout.");
        Assert.DoesNotContain(Calls(verify), IsCall(ControllerType, "IssueGuardedDefenseMutation"));
        Assert.DoesNotContain(LoadedStrings(verify), value => value == "drawRailPath");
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

    private static int EnumValue(TypeDefinition enumType, string name) =>
        Convert.ToInt32(enumType.Fields.Single(field => field.Name == name).Constant);

    private static Instruction[] SwitchCase(MethodDefinition method, int enumValue)
    {
        Instruction[] instructions = method.Body.Instructions.ToArray();
        Instruction switchInstruction = instructions.Single(instruction => instruction.OpCode.Code == Code.Switch);
        Instruction[] targets = (Instruction[])switchInstruction.Operand;
        Assert.InRange(enumValue, 0, targets.Length - 1);

        int start = Array.IndexOf(instructions, targets[enumValue]);
        int[] targetIndices = targets.Select(target => Array.IndexOf(instructions, target)).ToArray();
        int end = targetIndices.Where(index => index > start).DefaultIfEmpty(instructions.Length).Min();
        return instructions.Skip(start).Take(end - start).ToArray();
    }

    private static IEnumerable<MethodReference> Calls(IEnumerable<Instruction> instructions) =>
        instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static IEnumerable<string> LoadedStrings(IEnumerable<Instruction> instructions) =>
        instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;

    private static int FindCall(
        IReadOnlyList<Instruction> instructions,
        string declaringType,
        string methodName,
        int startIndex = 0)
    {
        for (int index = Math.Max(0, startIndex); index < instructions.Count; index++)
        {
            if (instructions[index].Operand is MethodReference call &&
                call.DeclaringType.FullName == declaringType &&
                call.Name == methodName)
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindEnumFieldStore(
        IReadOnlyList<Instruction> instructions,
        string fieldName,
        int expectedValue,
        int startIndex = 0)
    {
        for (int index = Math.Max(0, startIndex); index < instructions.Count; index++)
        {
            if (instructions[index].OpCode.Code != Code.Stfld ||
                instructions[index].Operand is not FieldReference field ||
                field.Name != fieldName)
            {
                continue;
            }

            Instruction? valueLoad = PreviousMeaningfulInstruction(instructions, index);
            if (valueLoad != null && TryReadInt32(valueLoad, out int value) && value == expectedValue)
            {
                return index;
            }
        }

        return -1;
    }

    private static Instruction? PreviousMeaningfulInstruction(
        IReadOnlyList<Instruction> instructions,
        int index)
    {
        for (int previous = index - 1; previous >= 0; previous--)
        {
            if (instructions[previous].OpCode.Code != Code.Nop) return instructions[previous];
        }

        return null;
    }

    private static bool TryReadInt32(Instruction instruction, out int value)
    {
        switch (instruction.OpCode.Code)
        {
            case Code.Ldc_I4_M1: value = -1; return true;
            case Code.Ldc_I4_0: value = 0; return true;
            case Code.Ldc_I4_1: value = 1; return true;
            case Code.Ldc_I4_2: value = 2; return true;
            case Code.Ldc_I4_3: value = 3; return true;
            case Code.Ldc_I4_4: value = 4; return true;
            case Code.Ldc_I4_5: value = 5; return true;
            case Code.Ldc_I4_6: value = 6; return true;
            case Code.Ldc_I4_7: value = 7; return true;
            case Code.Ldc_I4_8: value = 8; return true;
            case Code.Ldc_I4_S: value = (sbyte)instruction.Operand; return true;
            case Code.Ldc_I4: value = (int)instruction.Operand; return true;
            default: value = 0; return false;
        }
    }
}
