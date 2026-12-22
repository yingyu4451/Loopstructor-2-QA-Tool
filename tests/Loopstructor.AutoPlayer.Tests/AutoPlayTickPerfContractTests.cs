using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：AutoPlayController.Tick 每帧读取 Scene.name（Unity 每次都分配新字符串）两次；
/// ObserveActiveScene 和 Tick 的 NewGameScene 判断各读一次。修复为 scene.handle 优先、
/// 仅在变化时读取 name，并在 Tick 中复用已缓存的 _scene。另外不兼容构建必须在 save probe /
/// stage progress 等每秒常驻工作前直接返回。
/// </summary>
public sealed class AutoPlayTickPerfContractTests
{
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.AutoPlayController";
    private const string SavePatchType = "Loopstructor.AutoPlayer.Plugin.SaveIsolationPatch";
    private const string SceneType = "UnityEngine.SceneManagement.Scene";

    [Fact]
    public void ObserveActiveScene_ComparesHandleBeforeReadingTheSceneName()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition observe = RequireMethod(RequireType(assembly, ControllerType), "ObserveActiveScene");
        Instruction[] instructions = observe.Body.Instructions.ToArray();

        int getHandle = FindCall(instructions, SceneType, "get_handle");
        int firstStoredHandleRead = FindField(instructions, Code.Ldfld, "_sceneHandle", getHandle + 1);
        int getName = FindCall(instructions, SceneType, "get_name", getHandle + 1);
        int sceneHandleStore = FindField(instructions, Code.Stfld, "_sceneHandle", Math.Max(0, getName) + 1);

        Assert.True(getHandle >= 0, "ObserveActiveScene must read the scene handle.");
        Assert.True(firstStoredHandleRead > getHandle,
            "ObserveActiveScene must compare the active scene handle before reading Scene.name.");
        Assert.True(getName > firstStoredHandleRead,
            "Scene.name may only be read after the handle comparison.");
        Assert.True(sceneHandleStore > getName,
            "The scene-change cleanup must still store the new handle.");
    }

    [Fact]
    public void Tick_ReusesTheCachedSceneNameInsteadOfReadingSceneNameAgain()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition tick = RequireMethod(RequireType(assembly, ControllerType), "Tick");
        Instruction[] instructions = tick.Body.Instructions.ToArray();

        Assert.Equal(-1, FindCall(instructions, SceneType, "get_name"));
        int sceneLoad = FindField(instructions, Code.Ldfld, "_scene", 0);
        int newGameSceneLiteral = Array.FindIndex(
            instructions,
            instruction => instruction.OpCode.Code == Code.Ldstr &&
                           Equals(instruction.Operand, "NewGameScene"));
        Assert.True(sceneLoad >= 0, "Tick must use the cached _scene string.");
        Assert.True(newGameSceneLiteral > sceneLoad,
            "The NewGameScene check must use the cached _scene instead of a fresh Scene.name string.");
    }

    [Fact]
    public void Tick_ReturnsBeforePerSecondWorkWhenCompatibilityCheckFailed()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition tick = RequireMethod(RequireType(assembly, ControllerType), "Tick");
        Instruction[] instructions = tick.Body.Instructions.ToArray();

        int freshnessStore = FindFieldByName(instructions, Code.Stfld, "_freshFullWaveQueryIssued");
        int compatibilityRead = FindField(instructions, Code.Ldfld, "_compatibilityError", 0);
        int emptyCheck = FindCall(instructions, "System.String", "IsNullOrEmpty", compatibilityRead + 1);
        int earlyReturn = FindCode(instructions, Code.Ret, emptyCheck + 1);
        int saveResolve = FindCall(instructions, SavePatchType, "TryResolveRuntimeSaveFolder", 0);
        int mapProgress = FindCall(instructions, ControllerType, "ObserveMapProgress", 0);

        Assert.True(freshnessStore >= 0, "Tick must keep resetting the fresh full-wave query flag.");
        Assert.True(compatibilityRead > freshnessStore && emptyCheck > compatibilityRead,
            "Tick must check _compatibilityError at the top.");
        Assert.True(earlyReturn > emptyCheck,
            "An incompatible build must return before the save probe and stage progress work.");
        Assert.True(saveResolve > earlyReturn,
            "The save-root probe must be skipped on incompatible builds.");
        Assert.True(mapProgress > earlyReturn,
            "Map/stage progress probing must be skipped on incompatible builds.");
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

    private static int FindField(
        IReadOnlyList<Instruction> instructions,
        Code code,
        string fieldName,
        int startIndex = 0)
    {
        for (int index = Math.Max(0, startIndex); index < instructions.Count; index++)
        {
            if (instructions[index].OpCode.Code == code &&
                instructions[index].Operand is FieldReference field &&
                field.Name == fieldName)
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindFieldByName(
        IReadOnlyList<Instruction> instructions,
        Code code,
        string fieldName) => FindField(instructions, code, fieldName, 0);

    private static int FindCode(IReadOnlyList<Instruction> instructions, Code code, int startIndex = 0)
    {
        for (int index = Math.Max(0, startIndex); index < instructions.Count; index++)
        {
            if (instructions[index].OpCode.Code == code) return index;
        }

        return -1;
    }
}
