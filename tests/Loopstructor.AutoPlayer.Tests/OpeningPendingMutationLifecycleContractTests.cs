using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：开局 confirmDisposableGrid 返回 Pending 且没有交互实例身份时，
/// _openingPendingDisposableMutationGuard 会被 armed。此前 Start/Pause/Stop 只检查防线 guard，
/// ApplyStop 会调用 ResumeOrResetOpeningDefensePreparation 使开局准备不再继续对账。
/// 修复后生命周期操作必须拒绝，运行状态保持 Running 并继续只读对账。
/// </summary>
public sealed class OpeningPendingMutationLifecycleContractTests
{
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.AutoPlayController";
    private const string PendingGuardType = "Loopstructor.AutoPlayer.Core.PendingDisposableMutationGuard";
    private const string OutcomeObserverType = "Loopstructor.AutoPlayer.Plugin.GameOutcomeObserver";

    [Theory]
    [InlineData("Start")]
    [InlineData("Pause")]
    [InlineData("Stop")]
    [InlineData("ApplyPause")]
    [InlineData("ApplyStop")]
    public void Lifecycle_RejectsWhileOpeningDisposableMutationIsPending(string methodName)
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition method = RequireMethod(RequireType(assembly, ControllerType), methodName);
        Instruction[] instructions = method.Body.Instructions.ToArray();
        string[] messages = LoadedStrings(instructions).ToArray();

        int pendingGuardReads = instructions.Count(instruction =>
            instruction.Operand is MethodReference call &&
            call.DeclaringType.FullName == PendingGuardType &&
            call.Name == "get_IsArmed");
        Assert.True(
            pendingGuardReads >= 2,
            methodName + " must inspect both the defense and opening pending-disposable guards.");
        Assert.Contains(
            messages,
            message => message.Contains("开局弹射点确认", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ApplyPause")]
    [InlineData("ApplyStop")]
    public void InternalLifecycle_KeepsRunningWhileOpeningMutationIsPending(string methodName)
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition method = RequireMethod(RequireType(assembly, ControllerType), methodName);
        Instruction[] instructions = method.Body.Instructions.ToArray();

        int guardLoad = FindFieldLoad(instructions, "_openingPendingDisposableMutationGuard");
        int armed = FindCall(instructions, PendingGuardType, "get_IsArmed", guardLoad + 1);
        int keepsRunning = FindEnumFieldStore(instructions, "_runState", expectedValue: 1, armed + 1);

        Assert.True(guardLoad >= 0 && armed > guardLoad,
            methodName + " must read the opening pending-disposable guard.");
        Assert.True(keepsRunning > armed,
            methodName + " must keep the run state at Running while the opening write is reconciled.");
    }

    [Fact]
    public void Tick_ReconcilesOpeningPendingMutationBeforeOutcomeSettlement()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition tick = RequireMethod(RequireType(assembly, ControllerType), "Tick");
        Instruction[] instructions = tick.Body.Instructions.ToArray();

        int guardLoad = FindFieldLoad(instructions, "_openingPendingDisposableMutationGuard");
        int armed = FindCall(instructions, PendingGuardType, "get_IsArmed", guardLoad + 1);
        int reconcile = FindCall(
            instructions,
            ControllerType,
            "HandlePendingOpeningDisposableMutation",
            armed + 1);
        int outcome = FindCall(instructions, OutcomeObserverType, "get_Outcome", armed + 1);

        Assert.True(
            guardLoad >= 0 && armed > guardLoad && reconcile > armed,
            "An armed opening write must enter read-only reconciliation inside Tick.");
        Assert.True(
            outcome > reconcile,
            "Opening write reconciliation must run before the outcome/settlement gate.");
        Assert.Contains(
            instructions.Skip(armed + 1).Take(Math.Max(0, reconcile - armed - 1)),
            instruction => instruction.OpCode.Code == Code.Ldstr
                           && instruction.Operand is string message
                           && message.Contains("不会重发写命令", StringComparison.Ordinal));
    }

    [Fact]
    public void ResumeOrResetOpeningDefensePreparation_KeepsPreparationActiveWhileGuardIsArmed()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition method = RequireMethod(
            RequireType(assembly, ControllerType),
            "ResumeOrResetOpeningDefensePreparation");
        Instruction[] instructions = method.Body.Instructions.ToArray();

        int armed = FindCall(instructions, PendingGuardType, "get_IsArmed");
        int activeStore = FindFieldStore(instructions, "_openingDefensePreparationActive", armed + 1);

        Assert.True(armed >= 0, "The reset path must inspect the opening pending-disposable guard.");
        Assert.True(activeStore > armed,
            "The opening preparation must remain active while the write-once ledger is armed.");
    }

    [Fact]
    public void Start_RejectsWhilePaused()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition start = RequireMethod(RequireType(assembly, ControllerType), "Start");

        Assert.Contains(
            LoadedStrings(start.Body.Instructions).ToArray(),
            message => message.Contains("已暂停", StringComparison.Ordinal));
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

    private static IEnumerable<string> LoadedStrings(IEnumerable<Instruction> instructions) =>
        instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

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

    private static int FindFieldLoad(IReadOnlyList<Instruction> instructions, string fieldName)
    {
        for (int index = 0; index < instructions.Count; index++)
        {
            if (instructions[index].OpCode.Code == Code.Ldfld &&
                instructions[index].Operand is FieldReference field &&
                field.Name == fieldName)
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindFieldStore(IReadOnlyList<Instruction> instructions, string fieldName, int startIndex = 0)
    {
        for (int index = Math.Max(0, startIndex); index < instructions.Count; index++)
        {
            if (instructions[index].OpCode.Code == Code.Stfld &&
                instructions[index].Operand is FieldReference field &&
                field.Name == fieldName)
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
