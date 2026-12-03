using Mono.Cecil;
using Mono.Cecil.Cil;
using Loopstructor.AutoPlayer.Core;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 生成页的怪物目录只列游戏内实际出场的 21 种怪物，并允许生成其中的 Boss；
/// 旧的「枚举全集 + Boss/交战开关否决」会把遗留旧怪带进目录、同时漏掉 Crawler 等正式怪物。
/// </summary>
public sealed class GameplayEnemyCatalogContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    private static readonly string[] ExpectedGameplayIds =
    {
        "ShootingMonster",
        "SkullExplode",
        "SkullGiant",
        "SmallSkull",
        "Eye",
        "BigSkullExplode",
        "HighSpeedExplode",
        "SmallBeetle",
        "TeleportExplode",
        "BigBeetle",
        "Crawler",
        "SmallFog",
        "SkullGiantTree",
        "CoinCarrier",
        "EnemyNormal1",
        "DoughnutBoss",
        "BigAirDropExplode",
        "EnemyFast1",
        "EnemyGather1",
        "AirDropLandingExplode",
        "GiantSandworm"
    };

    [Fact]
    public void Catalog_DeclaresExactlyThe21GameplayMonsters()
    {
        string[] declared = LoadGameplayEnemyIds(ReadBridgeSource());

        Assert.Equal(ExpectedGameplayIds, declared);
        Assert.Equal(declared.Length, declared.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Catalog_WalksTheGameplayListInsteadOfEveryEnumValue()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition catalog = RequireMethod(RequireType(assembly, BridgeType), "SafeEnemyCatalogItems");

        Assert.DoesNotContain(Calls(catalog), call => call.Name == "GetValues");
        Assert.Contains(Calls(catalog), call => call.Name == "TryParseEnemyId");
        Assert.Contains(Calls(catalog), call => call.Name == "TryResolveEnemyPrefab");
        Assert.Contains(Calls(catalog), call => call.Name == "BuildEnemyCatalogItem");

        string source = ReadBridgeSource();
        Assert.Contains("foreach (string id in GameplayEnemyIds)", source);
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

    private static string[] LoadGameplayEnemyIds(string source)
    {
        int start = source.IndexOf("GameplayEnemyIds =", StringComparison.Ordinal);
        Assert.True(start >= 0, "GameplayEnemyIds field was not found.");
        int end = source.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start, "GameplayEnemyIds initializer was not closed.");
        string block = source.Substring(start, end - start);
        return System.Text.RegularExpressions.Regex.Matches(block, "\"([A-Za-z0-9_]+)\"")
            .Cast<System.Text.RegularExpressions.Match>()
            .Select(match => match.Groups[1].Value)
            .ToArray();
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
