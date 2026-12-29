using Mono.Cecil;
using Mono.Cecil.Cil;
using Loopstructor.AutoPlayer.Core;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 生成敌人页的目录跟随游戏数据：AIInformationDataSO 的显示信息 + 当前模式 EnemyLevelCfg 的敌人池，
/// 都取不到时才退回敌人配置字典里可安全生成的普通敌人。AI_ID 改名或新增后不能再靠硬编码名单。
/// </summary>
public sealed class GameplayEnemyCatalogContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    [Fact]
    public void Catalog_ReadsGameEnemyDataInsteadOfAHardcodedAiIdList()
    {
        string source = ReadBridgeSource();
        Assert.DoesNotContain("GameplayEnemyIds", source);
        Assert.DoesNotContain("TryParseEnemyId", source);

        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition catalog = RequireMethod(bridge, "SafeEnemyCatalogItems");
        MethodDefinition resolve = RequireMethod(bridge, "ResolveEnemyCatalogValues");
        MethodDefinition mode = RequireMethod(bridge, "CollectCurrentModeEnemyIds");

        Assert.Contains(Calls(catalog), IsCall(BridgeType, "ResolveEnemyCatalogValues"));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "BuildEnemyCatalogItem"));
        Assert.DoesNotContain(Calls(catalog), call => call.Name == "GetValues");
        // 显示信息表（名字/图标）是首选来源，且只保留能解析到敌人预制体的编号。
        Assert.Contains("enemyInformationData", LoadedStrings(resolve));
        Assert.Contains(AllCalls(resolve), IsCall(BridgeType, "TryResolveEnemyPrefab"));
        Assert.Contains(Calls(resolve), IsCall(BridgeType, "CollectCurrentModeEnemyIds"));
        // 当前模式关卡敌人池：EnemyLevelCfg.enemyDataBase / enemyDataBase_adaption。
        Assert.Contains("MetroTD.RoomSystem.LoopstructorMapCfgController", LoadedStrings(mode));
        Assert.Contains("CurrentCfg", LoadedStrings(mode));
        Assert.Contains("GetEnemyCfg", LoadedStrings(mode));
        Assert.Contains("enemyDataBase", LoadedStrings(mode));
        Assert.Contains("enemyDataBase_adaption", LoadedStrings(mode));
        // 敌人配置字典只作为兜底，且沿用可安全生成校验。
        Assert.Contains(Calls(resolve), IsCall(BridgeType, "IsSafeSpawnId"));
        Assert.Contains(Calls(resolve), IsCall(BridgeType, "IsSafeConfiguredEnemy"));
        Assert.Contains("datas", LoadedStrings(resolve));

        string collect = ExtractMethod(source, "CollectConfiguredEnemyIds", "void CollectConfiguredEnemyIds(");
        Assert.Contains("is IDictionary", collect);
        Assert.Contains("is IEnumerable", collect);
        Assert.Contains("CollectConfiguredEnemyIds(entry.Value", collect);
    }

    [Fact]
    public void SpawnGate_AllowsBossesAndPrefabsWithBattleToggleOff()
    {
        string source = ReadBridgeSource();
        string safeSpawn = ExtractMethod(source, "IsSafeSpawnId");
        Assert.DoesNotContain("\"boss\"", safeSpawn);
        Assert.Contains("multisegmentworm", safeSpawn);

        string configured = ExtractMethod(source, "IsSafeConfiguredEnemy");
        Assert.DoesNotContain("IsBoss", configured);
        Assert.DoesNotContain("NeedToBattle", configured);
        Assert.DoesNotContain("colliderOn", configured);
        Assert.DoesNotContain("CanNotBeAttack", configured);
        Assert.DoesNotContain("GodMode", configured);
        Assert.Contains("_battleSystemType", configured);
        Assert.Contains("_damageReceiverType", configured);
    }

    [Fact]
    public void SpawnCommand_NoLongerTellsUsersBossesAreForbidden()
    {
        string source = ReadBridgeSource();
        string spawn = ExtractMethod(source, "SpawnEnemy");

        Assert.DoesNotContain("不允许生成 Boss", spawn);
        Assert.Contains("UNSAFE_ENEMY_TYPE", spawn);
    }

    [Fact]
    public void SpawnPositions_AllowOverlapAndNeverFailForSmallRadii()
    {
        string source = ReadBridgeSource();
        Assert.DoesNotContain("MinimumSpawnSpacing", source);
        Assert.DoesNotContain("minimumSpacing", source);
        Assert.DoesNotContain("无法在所选区域内分散放置", source);
        Assert.DoesNotContain("SPAWN_AREA_TOO_SMALL", source);

        string spawn = ExtractMethod(source, "SpawnEnemy");
        Assert.Contains("CreateSpawnPositions(center.Position, countPerPoint, spawnRadius)", spawn);
        Assert.DoesNotContain("TryCreateDistributedSpawnPositions", spawn);

        string create = ExtractMethod(source, "CreateSpawnPositions", "List<Vector3> CreateSpawnPositions(");
        Assert.Contains("Vector3 position = new(center.x, center.y, 0f);", create);
        Assert.Contains("positions.Add(position);", create);
        Assert.DoesNotContain("overlaps", create);
        Assert.DoesNotContain("minimum", create);
        Assert.DoesNotContain("radius <=", create);
    }

    [Fact]
    public void Spawn_TurnsBattleOnAndPreparesTheMonsterForCombat()
    {
        string source = ReadBridgeSource();
        string spawn = ExtractMethod(source, "SpawnEnemy");

        Assert.Contains("EnableBattleState();", spawn);
        Assert.Contains("PrepareSpawnedEnemyForBattle(spawned.gameObject);", spawn);
        Assert.True(
            spawn.IndexOf("PrepareSpawnedEnemyForBattle", StringComparison.Ordinal) <
            spawn.IndexOf("TryValidateSpawnedEnemy", StringComparison.Ordinal),
            "The spawned monster must be made combat-ready before it is validated.");

        string battle = ExtractMethod(source, "EnableBattleState", "void EnableBattleState(");
        Assert.Contains("\"CanBattle\"", battle);
        Assert.Contains("MetroTD.BattleSystem.BattleManager", source);

        string prepare = ExtractMethod(source, "PrepareSpawnedEnemyForBattle", "void PrepareSpawnedEnemyForBattle(");
        foreach (string member in new[] { "m_needToBattle", "colliderOn", "m_ignoreAttack", "m_godMode" })
        {
            Assert.Contains(member, prepare);
        }
    }

    [Fact]
    public void Spawn_AppliesAttributeOverridesAndFillsHealthToTheNewMaximum()
    {
        string source = ReadBridgeSource();
        string spawn = ExtractMethod(source, "SpawnEnemy");
        Assert.Contains("\"attributeOverrides\"", spawn);
        Assert.Contains("ReadSpawnAttributeOverrides(arguments)", spawn);
        Assert.Contains("ApplySpawnAttributeOverrides(", spawn);

        string read = ExtractMethod(source, "ReadSpawnAttributeOverrides", "Dictionary<string, double> ReadSpawnAttributeOverrides(");
        Assert.Contains("TryParseBattleMemoryId", read);
        Assert.Contains("\"health\"", read);
        Assert.Contains("MaxSpawnAttributeOverrides", read);

        string apply = ExtractMethod(source, "ApplySpawnAttributeOverrides", "JObject ApplySpawnAttributeOverrides(");
        Assert.Contains("ModifyObjectAttribute", apply);
        Assert.Contains("\"health\"", apply);
        Assert.Contains("\"SetHealth\"", apply);
        Assert.Contains("\"HealthMax\"", apply);
    }

    [Fact]
    public void Spawn_ZeroMoveSpeedNeutralizesTheConfiguredMinimumSpeed()
    {
        string source = ReadBridgeSource();
        string apply = ExtractMethod(source, "ApplySpawnAttributeOverrides", "JObject ApplySpawnAttributeOverrides(");
        Assert.Contains("NeutralizeMinimumMoveSpeed", apply);
        Assert.Contains("SetExternalMovementControlled", apply);

        string neutralize = ExtractMethod(source, "NeutralizeMinimumMoveSpeed", "void NeutralizeMinimumMoveSpeed(");
        Assert.Contains("\"minMoveSpeed\"", neutralize);
        Assert.Contains("Instantiate", neutralize);
        Assert.Contains("\"BasicAIDataSo\"", neutralize);
    }

    [Fact]
    public void SpawnPointOverlay_IsAVisualObservationAndIsDrawnOnlyWhenVisible()
    {
        Assert.Contains(CheatCommands.SetSpawnPointOverlay, CheatCommands.All);
        Assert.False(CheatCommands.IsMutationCommand(CheatCommands.SetSpawnPointOverlay));
        Assert.True(CheatCommands.IsAutoPlayObservationCommand(CheatCommands.SetSpawnPointOverlay));

        string source = ReadBridgeSource();
        string overlay = ExtractMethod(source, "SetSpawnPointOverlay", "CheatExecutionResult SetSpawnPointOverlay(");
        Assert.Contains("\"points\"", overlay);
        Assert.Contains("_spawnPointPreviews", overlay);

        string draw = ExtractMethod(source, "DrawEnemyOverlays", "void DrawEnemyOverlays(");
        Assert.Contains("_spawnPointOverlayVisible", draw);

        string reset = ExtractMethod(source, "ResetTransientFeatures", "void ResetTransientFeatures(");
        Assert.Contains("_spawnPointOverlayVisible = false", reset);
        Assert.Contains("_spawnPointPreviews.Clear()", reset);
    }

    [Fact]
    public void SpawnPointOverlay_IsDispatchedByBothHosts()
    {
        string root = FindRepositoryRoot();
        string controller = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.Plugin", "CheatController.cs"));
        string editorBridge = File.ReadAllText(Path.Combine(
            root, "src", "Loopstructor.AutoPlayer.EditorBridge.Runtime", "UnityEditorCheatBridge.cs"));

        Assert.Contains("\"cheat.setspawnpointoverlay\" => _runtime.SetSpawnPointOverlay(arguments)", controller);
        Assert.Contains("CheatCommands.SetSpawnPointOverlay => m_bridge.SetSpawnPointOverlay(arguments)", editorBridge);
    }

    /// <summary>从源码里截取一个方法体，避免把别的命令文案混进断言。</summary>
    private static string ExtractMethod(string source, string name, string? declaration = null)
    {
        int signature = source.IndexOf(declaration ?? " " + name + "(", StringComparison.Ordinal);
        Assert.True(signature >= 0, name + " was not found.");
        int start = source.IndexOf('{', signature);
        Assert.True(start > signature, name + " body was not found.");
        int depth = 0;
        for (int index = start; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(start, index - start + 1);
            }
        }

        throw new InvalidOperationException(name + " body was not closed.");
    }

    private static string ReadBridgeSource()
    {
        string root = FindRepositoryRoot();
        return File.ReadAllText(Path.Combine(root, "src", "Loopstructor.AutoPlayer.Plugin", "CheatRuntimeBridge.cs"));
    }

    private static IEnumerable<string> LoadedStrings(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static TypeDefinition RequireType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.Types.Single(type => type.FullName == fullName);

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name && !method.IsConstructor);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static IEnumerable<MethodReference> AllCalls(MethodDefinition method)
    {
        foreach (MethodReference call in Calls(method)) yield return call;
        foreach (TypeDefinition nested in method.DeclaringType.NestedTypes)
        {
            foreach (MethodDefinition nestedMethod in nested.Methods.Where(candidate => candidate.HasBody))
            {
                foreach (MethodReference call in Calls(nestedMethod)) yield return call;
            }
        }
    }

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
