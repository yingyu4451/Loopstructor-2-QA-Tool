using Loopstructor.AutoPlayer.Plugin;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：待命时每秒都会调用 TryGetStageProgress → TryReadHudStageLabel 和地图进度回退。
/// 旧实现每次调用 FindType 都会遍历 AppDomain 全部程序集，并在 HUD 面板/地图成员上反复反射。
/// 修复要求：类型解析走进程级缓存（未命中短 TTL，兼容延迟加载程序集），HUD 与地图成员也只解析一次。
/// </summary>
public sealed class RuntimeBridgeReflectionCacheContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.RuntimeBridge";
    private const string TypeCacheType = "Loopstructor.AutoPlayer.Plugin.RuntimeTypeNameCache";

    [Fact]
    public void FindType_UsesTheProcessWideCacheInsteadOfScanningAssembliesPerCall()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition find = RequireMethod(bridge, "FindType");

        Assert.Contains(Calls(find), IsCall(TypeCacheType, "Resolve"));
        Assert.DoesNotContain(
            Calls(find),
            call => call.DeclaringType.FullName == "System.AppDomain" && call.Name == "GetAssemblies");
        Assert.Contains(
            bridge.Fields,
            field => field.Name == "TypeNameCache" && field.FieldType.FullName == TypeCacheType);

        MethodDefinition scan = RequireMethod(bridge, "ResolveTypeAcrossAssemblies");
        Assert.Contains(
            Calls(scan),
            call => call.DeclaringType.FullName == "System.AppDomain" && call.Name == "GetAssemblies");
        Assert.Contains(
            scan.Body.Instructions,
            instruction => instruction.Operand is MethodReference call &&
                           call.DeclaringType.FullName == "System.Reflection.Assembly" &&
                           call.Name == "GetType");
    }

    [Fact]
    public void RuntimeTypeNameCache_CachesFoundTypesAndRetriesMissesOnlyAfterTtl()
    {
        int lookups = 0;
        long now = 10_000;
        RuntimeTypeNameCache cache = new(
            name =>
            {
                lookups++;
                return name == "Known" ? typeof(string) : null;
            },
            () => now,
            missingRetryMilliseconds: 2_000);

        Assert.Equal(typeof(string), cache.Resolve("Known"));
        Assert.Equal(typeof(string), cache.Resolve("Known"));
        Assert.Equal(1, lookups);

        Assert.Null(cache.Resolve("Missing"));
        Assert.Null(cache.Resolve("Missing"));
        Assert.Equal(2, lookups);

        now += 1_999;
        Assert.Null(cache.Resolve("Missing"));
        Assert.Equal(2, lookups);

        now += 1;
        Assert.Null(cache.Resolve("Missing"));
        Assert.Equal(3, lookups);
    }

    [Fact]
    public void RuntimeTypeNameCache_RetriesMissesAfterTtlAndCachesALateLoadedType()
    {
        int lookups = 0;
        long now = 0;
        bool loaded = false;
        RuntimeTypeNameCache cache = new(
            name =>
            {
                lookups++;
                return loaded && name == "Late" ? typeof(int) : null;
            },
            () => now,
            missingRetryMilliseconds: 1_000);

        Assert.Null(cache.Resolve("Late"));
        loaded = true;
        Assert.Null(cache.Resolve("Late"));
        Assert.Equal(1, lookups);

        now += 1_000;
        Assert.Equal(typeof(int), cache.Resolve("Late"));
        Assert.Equal(typeof(int), cache.Resolve("Late"));
        Assert.Equal(2, lookups);
    }

    [Fact]
    public void HudStageLabel_ResolvesPanelMembersOnceAndReadsTextThroughCache()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition read = RequireMethod(bridge, "TryReadHudStageLabel");

        Assert.DoesNotContain(Calls(read), IsCall(BridgeType, "FindType"));
        Assert.DoesNotContain(
            Calls(read),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
        Assert.Contains(Calls(read), IsCall(BridgeType, "TryEnsureHudStageMembers"));
        Assert.Contains(Calls(read), IsCall(BridgeType, "ResolveLabelTextProperty"));

        Assert.Contains(
            bridge.Fields,
            field => field.Name == "s_hudStageMembers"
                     && field.FieldType.FullName == BridgeType + "/HudStageMembers");
        Assert.Contains(
            bridge.Fields,
            field => field.Name == "LabelTextPropertyCache"
                     && field.FieldType.FullName.StartsWith(
                         "System.Collections.Concurrent.ConcurrentDictionary`2",
                         StringComparison.Ordinal));

        MethodDefinition ensure = RequireMethod(bridge, "TryEnsureHudStageMembers");
        Assert.Contains(Calls(ensure), IsCall(BridgeType, "FindType"));
        Assert.Contains("MetroTD.UISystem.MultiFunBtn", LoadedStrings(ensure));
        Assert.Contains("m_roomText", LoadedStrings(ensure));
        Assert.Contains("Instance", LoadedStrings(ensure));
        Assert.Contains(
            Calls(ensure),
            call => call.DeclaringType.FullName == "System.Type" && call.Name == "GetProperty");
        Assert.Contains(
            Calls(ensure),
            call => call.DeclaringType.FullName == "System.Type" && call.Name == "GetField");

        MethodDefinition textProperty = RequireMethod(bridge, "ResolveLabelTextProperty");
        Assert.Contains("text", LoadedStrings(textProperty));
        Assert.Contains(
            Calls(textProperty),
            call => call.DeclaringType.FullName == "System.Type" && call.Name == "GetProperty");
    }

    [Fact]
    public void MapProgress_ResolvesTypesAndMembersOnce()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition map = RequireMethod(bridge, "TryGetMapProgress");

        Assert.DoesNotContain(Calls(map), IsCall(BridgeType, "FindType"));
        Assert.DoesNotContain(
            Calls(map),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
        Assert.Contains(Calls(map), IsCall(BridgeType, "TryEnsureMapSpawnerMembers"));
        Assert.Contains(Calls(map), IsCall(BridgeType, "TryEnsureMapUiMembers"));

        Assert.Contains(
            bridge.Fields,
            field => field.Name == "s_mapSpawnerMembers"
                     && field.FieldType.FullName == BridgeType + "/MapSpawnerMembers");
        Assert.Contains(
            bridge.Fields,
            field => field.Name == "s_mapUiMembers"
                     && field.FieldType.FullName == BridgeType + "/MapUiMembers");

        MethodDefinition spawner = RequireMethod(bridge, "TryEnsureMapSpawnerMembers");
        Assert.Contains(Calls(spawner), IsCall(BridgeType, "FindType"));
        Assert.Contains("MetroTD.RoomSystem.RoomMapSpawner", LoadedStrings(spawner));
        Assert.Contains("Instance", LoadedStrings(spawner));
        Assert.Contains("CurrentStage", LoadedStrings(spawner));
        Assert.Contains("StageStep", LoadedStrings(spawner));

        MethodDefinition mapUi = RequireMethod(bridge, "TryEnsureMapUiMembers");
        Assert.Contains(Calls(mapUi), IsCall(BridgeType, "FindType"));
        Assert.Contains("MetroTD.RoomSystem.RoomMapUI", LoadedStrings(mapUi));
        Assert.Contains("Instance", LoadedStrings(mapUi));
        Assert.Contains("path", LoadedStrings(mapUi));

        MethodDefinition display = RequireMethod(bridge, "TryGetDisplayProgress");
        Assert.Contains(Calls(display), IsCall(BridgeType, "TryEnsureMapSpawnerMembers"));
        Assert.DoesNotContain(
            Calls(display),
            call => call.DeclaringType.FullName == "System.Type" &&
                    call.Name is "GetProperty" or "GetField");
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
