using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Reflection;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 新版白盒事件触发器：目录查询与强制开组都通过反射调用游戏运行时，
/// 这里固化命令注册、双端分发与关键门禁，防止后续改版悄悄丢掉某条路径。
/// </summary>
public sealed class RunEventTriggerContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";

    [Fact]
    public void Controller_DispatchesRunEventQueryAndTrigger()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition executeCore = RequireMethod(RequireType(assembly, ControllerType), "ExecuteCore");

        Assert.Contains("cheat.queryrunevents", LoadedStrings(executeCore));
        Assert.Contains("cheat.triggerrunevent", LoadedStrings(executeCore));
        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "QueryRunEvents"));
        Assert.Contains(Calls(executeCore), IsCall(BridgeType, "TriggerRunEvent"));
    }

    [Fact]
    public void RuntimeQuery_BuildsCatalogFromRunConfigAndLoadedLibraries()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition query = RequireMethod(bridge, "QueryRunEvents");
        MethodDefinition collect = RequireMethod(bridge, "CollectRunEventLibraries");
        string[] queryStrings = LoadedStrings(query).ToArray();
        string[] collectStrings = LoadedStrings(collect).ToArray();

        Assert.Contains("inRun", queryStrings);
        Assert.Contains("runEventActive", queryStrings);
        Assert.Contains("panelOpen", queryStrings);
        Assert.Contains("libraries", queryStrings);
        Assert.Contains("MetroTD.GameModeSystem.Whitebox.RunModeRuntime", queryStrings);
        Assert.Contains("MetroTD.GameModeSystem.SO_RunEventLibraryCfg", queryStrings);

        Assert.Contains("normalStage", collectStrings);
        Assert.Contains("tutorialStage", collectStrings);
        Assert.Contains("loopStage", collectStrings);
        Assert.Contains(Calls(collect), call => call.Name == "FindObjectsOfTypeAll");
    }

    [Fact]
    public void RuntimeQuery_ExposesChineseAssetNameForGroups()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition buildGroup = RequireMethod(bridge, "BuildRunEventGroupState");
        MethodDefinition resolveName = RequireMethod(bridge, "ResolveRunEventGroupName");
        string[] resolveStrings = LoadedStrings(resolveName).ToArray();

        Assert.Contains(Calls(buildGroup), IsCall(BridgeType, "ResolveRunEventGroupName"));
        Assert.Contains("name", LoadedStrings(buildGroup));
        Assert.Contains("SO_", resolveStrings);
        Assert.Contains("事件组", resolveStrings);
        Assert.Contains("组", resolveStrings);
    }

    [Fact]
    public void RuntimeQuery_IncludesFlowRescueGroupsAndFallsBackToEventTitle()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition query = RequireMethod(bridge, "QueryRunEvents");
        MethodDefinition trigger = RequireMethod(bridge, "TriggerRunEvent");
        MethodDefinition findGroup = RequireMethod(bridge, "FindRunEventGroup");
        MethodDefinition collectFlowGroups = RequireMethod(bridge, "CollectRunEventFlowGroups");
        MethodDefinition resolveName = RequireMethod(bridge, "ResolveRunEventGroupName");
        string[] collectStrings = LoadedStrings(collectFlowGroups).ToArray();
        string[] resolveStrings = LoadedStrings(resolveName).ToArray();

        Assert.Contains(Calls(query), IsCall(BridgeType, "CollectRunEventFlowGroups"));
        Assert.Contains(Calls(trigger), IsCall(BridgeType, "FindRunEventGroup"));
        Assert.Contains(Calls(findGroup), IsCall(BridgeType, "CollectRunEventFlowGroups"));
        Assert.Contains("Entry", collectStrings);
        Assert.Contains("m_entry", collectStrings);
        Assert.Contains("flowConfig", collectStrings);
        Assert.Contains("eventGroups", collectStrings);
        Assert.Contains(Calls(resolveName), IsCall(BridgeType, "ResolveLocalizedText"));
        Assert.Contains("events", resolveStrings);
        Assert.Contains("title", resolveStrings);
    }

    [Fact]
    public void RuntimeTrigger_ValidatesNodeAndGroupBeforeStartingFlow()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition trigger = RequireMethod(bridge, "TriggerRunEvent");
        string[] strings = LoadedStrings(trigger).ToArray();

        Assert.Contains("RUN_NOT_ACTIVE", strings);
        Assert.Contains("RUN_EVENT_ACTIVE", strings);
        Assert.Contains("EVENT_NODE_NOT_SELECTED", strings);
        Assert.Contains("direct", strings);
        Assert.Contains(Calls(trigger), call => call.Name == "StartForcedRunEvent");
        Assert.Contains("EVENT_NODE_NOT_READY", strings);
        Assert.Contains("WAVE_IN_PROGRESS", strings);
        Assert.Contains("EVENT_GROUP_LIMIT_REACHED", strings);
        Assert.Contains("EVENT_LIBRARY_NOT_FOUND", strings);
        Assert.Contains("EVENT_GROUP_NOT_FOUND", strings);
        Assert.Contains("EVENT_PANEL_BUSY", strings);
        Assert.Contains("EVENT_PANEL_NOT_READY", strings);
        Assert.Contains("EVENT_CAMERA_MISSING", strings);
        Assert.Contains("EVENT_INLINE_CHOICE_PENDING", strings);
        Assert.Contains("runEventSnapshot", strings);
        Assert.Contains("libraryId", strings);
        Assert.Contains("groupId", strings);
        Assert.Contains("Begin", strings);
        Assert.Contains("ValidateGraph", strings);
        Assert.Contains("CanEnterEventGroup", strings);
        Assert.Contains("EventFlow", strings);
        Assert.Contains(Calls(trigger), call => call.Name == "AddComponent");
    }

    [Fact]
    public void Runtime_ResolvesRunEventTypesLazilySoOlderBuildsKeepOtherCheats()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");
        MethodDefinition contract = RequireMethod(bridge, "ValidateRuntimeContract");

        Assert.DoesNotContain("RunEventFlowController", LoadedStrings(initialize));
        Assert.DoesNotContain("RunEventFlowController", LoadedStrings(contract));
        Assert.DoesNotContain("SO_RunEventLibraryCfg", LoadedStrings(contract));
    }

    [Fact]
    public void Runtime_DirectTrigger_UsesASandboxFlowWithCompletionSuppression()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition start = RequireMethod(bridge, "StartForcedRunEvent");
        string[] strings = LoadedStrings(start).ToArray();

        Assert.Contains("EVENT_DIRECT_PATCH_FAILED", strings);
        Assert.Contains("EVENT_DIRECT_BATTLE_UNSUPPORTED", strings);
        Assert.Contains("SwitchGroup", strings);
        // LevelNodeEnum 在游戏程序集里没有命名空间，必须从 LevelNodeData 字段类型解析，不能按名字硬找。
        Assert.Contains("levelNodeEnum", strings);
        Assert.DoesNotContain("MetroTD.RoomSystem.LevelNodeEnum", strings);
        Assert.Contains("m_uiLock", strings);
        Assert.DoesNotContain("MetroTD.Tutorial.DefaultUIInteraction", strings);
        Assert.Contains(Calls(start), call => call.DeclaringType.Name == "ForcedRunEventPatch");
        Assert.Contains(Calls(start), call => call.Name == "SetFieldDeep");

        TypeDefinition patch = RequireType(assembly, "Loopstructor.AutoPlayer.Plugin.ForcedRunEventPatch");
        string[] patchStrings = patch.Methods
            .Where(method => method.HasBody)
            .SelectMany(LoadedStrings)
            .ToArray();
        Assert.Contains("RestoreRunEventState", patchStrings);
        Assert.Contains("CompleteRunEventWithRewards", patchStrings);
        Assert.Contains("CompleteRunEventLayer", patchStrings);
        Assert.Contains("PrepareBattle", patchStrings);
    }

    [Fact]
    public void RuntimeQuery_ExposesWhetherDirectTriggeringIsAvailable()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition query = RequireMethod(bridge, "QueryRunEvents");

        Assert.Contains("direct", LoadedStrings(query));
        Assert.Contains(Calls(query), call => call.DeclaringType.Name == "ForcedRunEventPatch" && call.Name == "TryInstall");
    }

    [Fact]
    public void Runtime_DiagnosticsCaptureTheSwallowedVehicleSwapException()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        TypeDefinition diagnostics = RequireType(assembly, "Loopstructor.AutoPlayer.Plugin.VehicleSwapDiagnostics");
        string[] strings = diagnostics.Methods
            .Concat(diagnostics.NestedTypes.SelectMany(type => type.Methods))
            .Where(method => method.HasBody)
            .SelectMany(LoadedStrings)
            .ToArray();

        Assert.Contains("BasicVehicleComponent.OnInit", strings);
        Assert.Contains("VehicleController.RemoveBasicRazorComponent", strings);
        Assert.Contains("TryReplaceVehicleComponentWithSnapshot", strings);
        Assert.Contains("vehicle-swap-diagnostic.log", strings);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");
        Assert.Contains(Calls(initialize), call => call.Name == "EnsureInstalled");
        Assert.True(
            IsEveryCallGatedByParameter(initialize, call => call.Name == "EnsureInstalled", 2),
            "启动补丁必须只在兼容性合同通过时安装。");
        Assert.Contains(Calls(RequireMethod(bridge, "TriggerRunEvent")), call => call.Name == "EnsureInstalled");
    }

    [Fact]
    public void Runtime_FlowRescueGroups_SetFlowOverrideFromTheirSource()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition findGroup = RequireMethod(bridge, "FindRunEventGroup");
        MethodDefinition trigger = RequireMethod(bridge, "TriggerRunEvent");
        MethodDefinition direct = RequireMethod(bridge, "StartForcedRunEvent");

        ParameterDefinition flowOverride = Assert.Single(
            findGroup.Parameters,
            parameter => parameter.Name == "flowOverride");
        Assert.True(flowOverride.IsOut);
        Assert.True(
            flowOverride.ParameterType is ByReferenceType byReference
            && byReference.ElementType.FullName == "System.Boolean");

        Assert.Contains(
            direct.Parameters,
            parameter => parameter.Name == "flowOverride"
                         && parameter.ParameterType.FullName == "System.Boolean");
        AssertFlowOverrideIsNotHardcodedFalse(trigger);
        AssertFlowOverrideIsNotHardcodedFalse(direct);

        // 含内部战斗的组只能在真实地图事件节点上开启；直接触发仍须拒绝。
        Assert.Contains(Calls(direct), IsCall(BridgeType, "RunEventGroupHasBattleFlow"));
        Assert.DoesNotContain(Calls(trigger), IsCall(BridgeType, "RunEventGroupHasBattleFlow"));
    }

    [Fact]
    public void Runtime_FailedManualStart_CleansUpFlowHostRuntimeStateAndNodeSnapshot()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition trigger = RequireMethod(bridge, "TriggerRunEvent");
        MethodDefinition cleanup = RequireMethod(bridge, "CleanupFailedRunEventFlow");
        Instruction[] instructions = trigger.Body.Instructions.ToArray();
        int faultIndex = Array.FindIndex(
            instructions,
            instruction => instruction.OpCode.Code == Code.Ldstr
                           && (string?)instruction.Operand == "RUN_EVENT_START_FAULTED");
        Assert.True(faultIndex > 0);
        int cleanupBeforeFault = -1;
        for (int index = 0; index < faultIndex; index++)
        {
            if (instructions[index].Operand is MethodReference call
                && call.Name == "CleanupFailedRunEventFlow")
            {
                cleanupBeforeFault = index;
                break;
            }
        }
        Assert.True(
            cleanupBeforeFault >= 0,
            "流程状态不是 Interactive 时必须先清理再返回 RUN_EVENT_START_FAULTED。");
        Assert.True(
            Calls(trigger).Count(call => call.Name == "CleanupFailedRunEventFlow") >= 2,
            "状态异常返回分支与 catch 异常分支都必须执行清理。");

        Assert.Contains("CancelFlow", LoadedStrings(cleanup));
        Assert.Contains(Calls(cleanup), IsCall(BridgeType, "TrySetRunEventFlow"));
        Assert.Contains(Calls(cleanup), IsCall(BridgeType, "TryRestoreNodeSnapshot"));
        Assert.Contains(
            Calls(cleanup),
            call => call.DeclaringType.FullName == "UnityEngine.Object" && call.Name == "Destroy");
    }

    [Fact]
    public void Runtime_FlowGroupLookup_ReportsFlowSourceAndPrefersLibraryGroups()
    {
        Assembly plugin = Assembly.Load("Loopstructor.AutoPlayer.Plugin");
        Type bridge = plugin.GetType(BridgeType, throwOnError: true)!;
        MethodInfo find = bridge.GetMethod(
            "FindRunEventGroup",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        FakeRunEventGroup flowGroup = new() { groupId = "rescue" };
        FakeRunEventGroup libraryGroup = new() { groupId = "rescue" };
        FakeRunEventLibrary library = new();
        library.groups.Add(libraryGroup);
        FakeFlowEntry entry = new();
        entry.flowConfig.eventGroups.Add(flowGroup);

        object?[] fromLibrary =
        {
            library, "rescue", new FakeSessionWithEntry(entry), false
        };
        Assert.Same(libraryGroup, find.Invoke(null, fromLibrary));
        Assert.False((bool)fromLibrary[3]!);

        library.groups.Clear();
        object?[] fromFlow =
        {
            library, "rescue", new FakeSessionWithEntry(entry), false
        };
        Assert.Same(flowGroup, find.Invoke(null, fromFlow));
        Assert.True((bool)fromFlow[3]!);

        // 旧构建只有 m_entry 私有字段时也要能读到流程救援组。
        object?[] fromBackingField =
        {
            library, "rescue", new FakeSessionWithEntryField(entry), false
        };
        Assert.Same(flowGroup, find.Invoke(null, fromBackingField));
        Assert.True((bool)fromBackingField[3]!);
    }

    [Fact]
    public void Runtime_StartupPatches_AreGatedByBaseContractAcceptance()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");
        Assert.Equal(3, initialize.Parameters.Count);
        Assert.Equal("allowRuntimePatches", initialize.Parameters[2].Name);
        Assert.Equal("System.Boolean", initialize.Parameters[2].ParameterType.FullName);
        Assert.True(initialize.Parameters[2].HasConstant);
        Assert.IsType<bool>(initialize.Parameters[2].Constant);
        Assert.True((bool)initialize.Parameters[2].Constant!);

        Assert.True(
            IsEveryCallGatedByParameter(
                initialize,
                call => call.DeclaringType.Name == "VehicleSwapDiagnostics" && call.Name == "EnsureInstalled",
                2),
            "车辆替换诊断补丁必须受兼容性门禁控制。");
        Assert.True(
            IsEveryCallGatedByParameter(
                initialize,
                call => call.DeclaringType.Name == "RewardChestBypassPatch" && call.Name == "TryInstall",
                2),
            "奖励箱选关补丁必须受兼容性门禁控制。");
        Assert.True(
            IsEveryCallGatedByParameter(
                initialize,
                call => call.DeclaringType.Name == "EnemyHitFlashPatch" && call.Name == "TryInstall",
                2),
            "受击闪白补丁必须受兼容性门禁控制。");
        Assert.True(
            IsEveryCallGatedByParameter(
                initialize,
                call => call.DeclaringType.Name == "SpawnPointCaptureInputPatch" && call.Name == "Register",
                2),
            "生成点捕获输入回调必须受兼容性门禁控制。");

        MethodDefinition ctor = RequireMethod(RequireType(assembly, ControllerType), ".ctor");
        Instruction[] ctorInstructions = ctor.Body.Instructions.ToArray();
        int initializeCall = Array.FindIndex(
            ctorInstructions,
            instruction => instruction.Operand is MethodReference call
                           && call.DeclaringType.FullName == BridgeType
                           && call.Name == "Initialize");
        Assert.True(initializeCall > 0);
        Assert.Contains(
            ctorInstructions.Take(initializeCall),
            instruction => instruction.OpCode.Code == Code.Ldfld
                           && instruction.Operand is FieldReference field
                           && field.Name == "_baseContractAccepted");

        string editorSource = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));
        // Editor 运行时未传门禁参数，沿用允许安装补丁的默认行为。
        Assert.Contains("m_bridge.Initialize(artifactRoot);", editorSource, StringComparison.Ordinal);
    }

    [Fact]
    public void EditorBridge_ExposesTheSameRunEventCommands()
    {
        string editorBridge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));

        Assert.Contains(
            "CheatCommands.TriggerRunEvent => m_bridge.TriggerRunEvent(arguments)",
            editorBridge,
            StringComparison.Ordinal);
        Assert.Contains(
            "CheatCommands.QueryRunEvents => m_bridge.QueryRunEvents()",
            editorBridge,
            StringComparison.Ordinal);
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
            .Where(instruction => instruction.OpCode.Code
                is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static IEnumerable<string> LoadedStrings(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static void AssertFlowOverrideIsNotHardcodedFalse(MethodDefinition method)
    {
        Instruction[] instructions = method.Body.Instructions.ToArray();
        bool found = false;
        for (int index = 0; index < instructions.Length; index++)
        {
            if (instructions[index].OpCode.Code != Code.Ldstr
                || (string?)instructions[index].Operand != "flowOverride")
            {
                continue;
            }

            found = true;
            Assert.True(index + 1 < instructions.Length);
            Assert.NotEqual(Code.Ldc_I4_0, instructions[index + 1].OpCode.Code);
        }

        Assert.True(found, "Expected flowOverride assignment in " + method.Name + ".");
    }

    private static bool IsEveryCallGatedByParameter(
        MethodDefinition method,
        Predicate<MethodReference> predicate,
        int parameterIndex)
    {
        // Instance methods shift argument slots by one (ldarg.0 is 'this').
        int ilArgumentIndex = method.HasThis ? parameterIndex + 1 : parameterIndex;
        Instruction[] instructions = method.Body.Instructions.ToArray();
        Dictionary<Instruction, int> indices = new();
        for (int index = 0; index < instructions.Length; index++)
        {
            indices[instructions[index]] = index;
        }

        bool found = false;
        for (int index = 0; index < instructions.Length; index++)
        {
            if (instructions[index].Operand is not MethodReference call || !predicate(call)) continue;
            found = true;
            bool gated = false;
            for (int previous = index - 1; previous >= 1; previous--)
            {
                Instruction branch = instructions[previous];
                if (branch.OpCode.FlowControl != FlowControl.Cond_Branch) continue;
                bool loadsParameter = false;
                for (int condition = previous - 1; condition >= 0 && condition >= previous - 8; condition--)
                {
                    Instruction instruction = instructions[condition];
                    if (LoadsArgument(instruction, ilArgumentIndex))
                    {
                        loadsParameter = true;
                        break;
                    }

                    if (condition != previous - 1 &&
                        instruction.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return)
                    {
                        break;
                    }
                }

                if (!loadsParameter) continue;
                if (branch.Operand is Instruction target
                    && indices.TryGetValue(target, out int targetIndex)
                    && (targetIndex > index
                        || (targetIndex > previous + 1 && targetIndex <= index)))
                {
                    gated = true;
                    break;
                }
            }

            if (!gated) return false;
        }

        return found;
    }

    private static bool LoadsArgument(Instruction instruction, int parameterIndex) =>
        instruction.OpCode.Code switch
        {
            Code.Ldarg_0 => parameterIndex == 0,
            Code.Ldarg_1 => parameterIndex == 1,
            Code.Ldarg_2 => parameterIndex == 2,
            Code.Ldarg_3 => parameterIndex == 3,
            Code.Ldarg_S or Code.Ldarg => instruction.Operand is ParameterDefinition parameter
                && parameter.Index == parameterIndex,
            _ => false
        };

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;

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

    private sealed class FakeRunEventGroup
    {
        public string groupId { get; set; } = string.Empty;
    }

    private sealed class FakeRunEventLibrary
    {
        public List<FakeRunEventGroup> groups { get; set; } = new();
    }

    private sealed class FakeFlowConfig
    {
        public List<FakeRunEventGroup> eventGroups { get; set; } = new();
    }

    private sealed class FakeFlowEntry
    {
        public FakeFlowConfig flowConfig { get; set; } = new();
    }

    private sealed class FakeSessionWithEntry
    {
        public FakeSessionWithEntry(FakeFlowEntry entry) => Entry = entry;

        public FakeFlowEntry Entry { get; }
    }

    private sealed class FakeSessionWithEntryField
    {
        public FakeSessionWithEntryField(FakeFlowEntry entry) => m_entry = entry;

        private readonly FakeFlowEntry m_entry;
        public FakeFlowEntry EntrySnapshot => m_entry;
    }
}
