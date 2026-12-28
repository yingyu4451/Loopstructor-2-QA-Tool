using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class CheatResourceRefactorContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";
    private const string ControllerType = "Loopstructor.AutoPlayer.Plugin.CheatController";
    private const string DisplayPatchType = "Loopstructor.AutoPlayer.Plugin.VehicleEnchantmentDisplayPatch";

    [Fact]
    public void CatalogV10_EnumeratesEveryVehicleTypeWithRuntimeComponent_AndRuntimeCompleteFetterEnum()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition catalog = RequireMethod(bridge, "QueryCatalog");
        MethodDefinition vehicle = RequireMethod(bridge, "BuildVehicleCatalogItem");
        MethodDefinition enchantment = RequireMethod(bridge, "BuildEnchantmentCatalogItem");
        MethodDefinition vehicleValues = RequireMethod(bridge, "AllVehicleValues");
        MethodDefinition enchantmentValues = RequireMethod(bridge, "AllEnchantmentValues");

        Assert.Contains(10, LoadedInts(catalog));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "AllVehicleValues"));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "AllEnchantmentValues"));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "InvalidateRuntimeCatalogCache"));
        Assert.DoesNotContain(Calls(vehicleValues), IsCall(BridgeType, "AllEnumValues"));
        Assert.Contains(Calls(enchantmentValues), IsCall(BridgeType, "AllEnumValues"));
        // 战车名单来自 VehicleType 枚举本身：游戏改回星级版本后，作弊面板的静态名单
        // 与战车信息配置已经脱节（48 辆里只剩 9 辆还有描述），因此不再读取它。
        Assert.Contains(
            Calls(vehicleValues),
            call => call.DeclaringType.FullName == "System.Enum" && call.Name == "GetValues");
        Assert.DoesNotContain(Calls(vehicleValues), IsCall(BridgeType, "GetRequiredCheatVehicleConfiguration"));
        Assert.Contains(Calls(vehicleValues), IsCall(BridgeType, "FilterRuntimeVehicleValues"));
        Assert.Contains(Calls(enchantmentValues), IsCall(BridgeType, "FilterRuntimeEnchantmentValues"));
        Assert.DoesNotContain(bridge.Methods, method => method.Name == "RandomModeFixedPoolValues");
        Assert.DoesNotContain(
            bridge.Fields,
            field => field.Name.Contains("randomMode", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("GetAllMainRazorComponent", LoadedStrings(vehicleValues));
        Assert.DoesNotContain("vehicleTypes", LoadedStrings(vehicleValues));
        Assert.Contains("fetterTypes", LoadedStrings(enchantmentValues));
        Assert.Contains("TryGetDetailData", LoadedStrings(enchantmentValues));
        Assert.DoesNotContain(bridge.Methods, method => method.Name == "ConfiguredCheatValues");
        Assert.DoesNotContain("AllDisposableRewards", LoadedStrings(catalog));
        Assert.DoesNotContain("AllSuperModuleRewards", LoadedStrings(catalog));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "IsCatapultPoint"));
        Assert.Contains(Calls(vehicle), IsCall(BridgeType, "VehicleFamily"));
        Assert.Contains(Calls(vehicle), IsCall(BridgeType, "VehicleTypeOrder"));
        Assert.DoesNotContain(Calls(vehicle), IsCall(BridgeType, "VehicleFamilyOrder"));
        Assert.Contains(Calls(enchantment), IsCall(BridgeType, "EnchantmentVariantOrder"));
        foreach (string field in new[] { "groupKey", "groupName", "groupOrder", "itemOrder" })
        {
            Assert.Contains(field, LoadedStrings(RequireMethod(bridge, "ApplyGrouping")));
        }
        foreach (string field in new[] { "typeKey", "typeName", "typeOrder", "familyKey", "familyOrder" })
        {
            Assert.Contains(field, LoadedStrings(vehicle));
        }

        // 分类页签直接用目录里的中文名：UAV/Melee 等也必须给中文，不能回退到枚举前缀。
        string[] typeLabels = LoadedStrings(RequireMethod(bridge, ".cctor")).ToArray();
        foreach (string expected in new[] { "近战", "无人机", "抛射", "冲击", "支援", "两仪", "召唤", "怪物" })
        {
            Assert.Contains(expected, typeLabels);
        }

        Assert.Contains("enchantmentWordTextName", LoadedStrings(enchantment));
        Assert.Contains("fetterWordTextName", LoadedStrings(enchantment));
        Assert.Contains("zh", LoadedStrings(RequireMethod(bridge, "ResolveChineseLocalizedString")));
        Assert.Contains("GetLocalizedString", LoadedStrings(RequireMethod(bridge, "ResolveChineseLocalizedString")));

        // 战车自带羁绊必须进入目录：否则按“高爆”等初始羁绊名搜索对战车无效。
        MethodDefinition initialFetters = RequireMethod(bridge, "ApplyInitialFetters");
        Assert.Contains(Calls(vehicle), IsCall(BridgeType, "ApplyInitialFetters"));
        Assert.Contains("InitFetterModule", LoadedStrings(initialFetters));
        Assert.Contains("fetterEnum", LoadedStrings(initialFetters));
        Assert.Contains("initialFetters", LoadedStrings(initialFetters));
        Assert.Contains("id", LoadedStrings(initialFetters));
        Assert.Contains("name", LoadedStrings(initialFetters));
        Assert.Contains(Calls(initialFetters), IsCall(BridgeType, "ResolveFetterDisplayName"));
        Assert.Contains(Calls(initialFetters), IsCall(BridgeType, "GetEnchantmentDetailData"));
        // 面板只显示羁绊图标：详情里的 icon 必须导出成文件并由 Host 内联为 data URL。
        Assert.Contains(Calls(initialFetters), IsCall(BridgeType, "ExportCatalogIcon"));
        Assert.Contains("icon", LoadedStrings(initialFetters));
        Assert.Contains("iconFile", LoadedStrings(initialFetters));
        Assert.Contains("iconSha256", LoadedStrings(initialFetters));
        Assert.Contains(
            Calls(RequireMethod(bridge, "ResolveFetterDisplayName")),
            IsCall(BridgeType, "GetMember"));
        Assert.Contains(
            "enchantmentWordTextName",
            LoadedStrings(RequireMethod(bridge, "ResolveFetterDisplayName")));
        Assert.Contains(
            "fetterWordTextName",
            LoadedStrings(RequireMethod(bridge, "ResolveFetterDisplayName")));

        MethodDefinition pointClassifier = RequireMethod(bridge, "IsCatapultPoint");
        Assert.Contains("弹射点", LoadedStrings(pointClassifier));
        Assert.Contains("站点", LoadedStrings(pointClassifier));
        Assert.Contains("始发站", LoadedStrings(pointClassifier));
        Assert.Contains("description", LoadedStrings(enchantment));
        Assert.Contains("description", LoadedStrings(RequireMethod(bridge, "BuildDisposableCatalogItem")));
        Assert.Contains("description", LoadedStrings(RequireMethod(bridge, "BuildRelicCatalogItem")));
    }

    [Fact]
    public void VehicleConfiguredPool_PrefersRuntimeRewardPool_AndTimeSpeedWritesTimeControl()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition configured = RequireMethod(bridge, "ConfiguredVehicleValues");
        MethodDefinition runtimePool = RequireMethod(bridge, "ReadRuntimeVehicleRewardPool");
        MethodDefinition rewardCfgPool = RequireMethod(bridge, "ReadRewardCfgVehiclePool");
        MethodDefinition setTimeSpeed = RequireMethod(bridge, "SetTimeSpeed");

        // 游戏配置池先取当前局真实战车奖励池，再回退 Tag 映射：穿透/无人机等只出现在
        // 奖励池或地图战车库里的家族，不能因为 Tag 映射没列而消失。
        Assert.Contains(Calls(configured), IsCall(BridgeType, "ReadRuntimeVehicleRewardPool"));
        Assert.Contains(Calls(configured), IsCall(BridgeType, "ReadRewardCfgVehiclePool"));
        Assert.Contains("AllRazorRewards", LoadedStrings(runtimePool));
        Assert.Contains("CurrentVehicle", LoadedStrings(runtimePool));
        Assert.Contains("tagMappingVehicleType", LoadedStrings(rewardCfgPool));

        Assert.Contains("followGame", LoadedStrings(setTimeSpeed));
        Assert.Contains("TimeSpeed", LoadedStrings(setTimeSpeed));
        Assert.Contains(
            "ActFramework_ByHZR.MainLoop.TimeControl",
            LoadedStrings(RequireMethod(bridge, "ResolveTimeControl")));
        Assert.Contains(
            Calls(RequireMethod(bridge, "ResetTransientFeatures")),
            IsCall(BridgeType, "ResetTimeSpeedOverride"));
    }

    [Fact]
    public void CatalogCoverage_UsesOneRuntimeAvailabilitySetForCatalogAndMutations()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition allValues = RequireMethod(bridge, "AllEnumValues");
        MethodDefinition grantDisposable = RequireMethod(bridge, "GrantDisposable");
        MethodDefinition grantPoint = RequireMethod(bridge, "GrantCatapultPoint");
        MethodDefinition grantRelic = RequireMethod(bridge, "GrantRelic");
        MethodDefinition grantVehicle = RequireMethod(bridge, "GrantVehicle");
        MethodDefinition editEnchantment = RequireMethod(bridge, "SetVehicleEnchantment");

        Assert.Contains(Calls(allValues), call => call.DeclaringType.FullName == "System.Enum" && call.Name == "GetValues");
        Assert.Contains(Calls(grantVehicle), IsCall(BridgeType, "AllVehicleValues"));
        Assert.Contains(Calls(grantVehicle), IsCall(BridgeType, "AllEnchantmentValues"));
        Assert.Contains(Calls(editEnchantment), IsCall(BridgeType, "AllEnchantmentValues"));
        Assert.DoesNotContain(Calls(RequireMethod(bridge, "AllVehicleValues")), IsCall(BridgeType, "AllEnumValues"));
        Assert.Contains(Calls(RequireMethod(bridge, "AllEnchantmentValues")), IsCall(BridgeType, "AllEnumValues"));
        Assert.Contains(
            Calls(RequireMethod(bridge, "BuildVehicleEnchantments")),
            IsCall(BridgeType, "AllEnchantmentValues"));
        Assert.DoesNotContain(Calls(grantDisposable), IsCall(BridgeType, "TryGetDisposableData"));
        Assert.DoesNotContain(Calls(grantPoint), IsCall(BridgeType, "TryGetDisposableData"));
        Assert.DoesNotContain(Calls(grantRelic), IsCall(BridgeType, "TryGetSuperModuleData"));
        Assert.DoesNotContain(LoadedStrings(grantDisposable), value => value.Contains("奖励配置", StringComparison.Ordinal));
        Assert.DoesNotContain(LoadedStrings(grantRelic), value => value.Contains("奖励配置", StringComparison.Ordinal));
    }

    [Fact]
    public void RuntimeVehicleFilter_PreservesConfiguredRoster_AndDoesNotExpandFromComponents()
    {
        Type bridge = LoadRuntimeBridgeType();
        System.Reflection.MethodInfo filter = Assert.Single(
            bridge.GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static),
            method => method.Name == "FilterRuntimeVehicleValues");
        object[] configuredValues =
        {
            RuntimeVehicleType.Shell_Pulse_L3,
            RuntimeVehicleType.Shell_Pulse_L2,
            RuntimeVehicleType.Shell_Pulse_L1,
            RuntimeVehicleType.Shell_Pulse_L2,
            RuntimeVehicleType.Link_Missing_L1
        };
        object[] components =
        {
            new RuntimeVehicleComponent(RuntimeVehicleType.Shell_Pulse_L1),
            new RuntimeVehicleComponent(RuntimeVehicleType.Shell_Pulse_L2),
            new RuntimeVehicleComponent(RuntimeVehicleType.Shell_Pulse_L3),
            new RuntimeVehicleComponent(RuntimeVehicleType.Shell_Pulse_L4)
        };
        object?[] arguments = { configuredValues, components, typeof(RuntimeVehicleType), null };

        IReadOnlyList<object> available = Assert.IsAssignableFrom<IReadOnlyList<object>>(
            filter.Invoke(null, arguments));
        IReadOnlyList<object> unavailable = Assert.IsAssignableFrom<IReadOnlyList<object>>(arguments[3]);

        Assert.Equal(
            new object[]
            {
                RuntimeVehicleType.Shell_Pulse_L3,
                RuntimeVehicleType.Shell_Pulse_L2,
                RuntimeVehicleType.Shell_Pulse_L1
            },
            available);
        Assert.DoesNotContain(RuntimeVehicleType.Shell_Pulse_L4, available);
        Assert.Equal(new object[] { RuntimeVehicleType.Link_Missing_L1 }, unavailable);
    }

    [Fact]
    public void VehicleCatalogContract_DropsTheStaleCheatPanelRoster_AndKeepsExistingObjectsVisible()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition initialize = RequireMethod(bridge, "Initialize");
        MethodDefinition validate = RequireMethod(bridge, "ValidateRuntimeContract");
        MethodDefinition buildState = RequireMethod(bridge, "BuildVehicleState");
        MethodDefinition buildCatalogItem = RequireMethod(bridge, "BuildVehicleCatalogItem");

        // 作弊面板配置停留在旧名单（48 辆，2026-09-02），战车信息配置已经改回星级版本，
        // 两者交集只剩 9 辆。工具改为直接从 VehicleType 枚举取名单，因此不再绑定也不再校验这份旧配置，
        // 避免游戏调整它时把整个作弊运行时判为契约缺失。
        Assert.DoesNotContain("MetroTD.CheatSystem.UI.CheatVehiclePanelCfg", LoadedStrings(initialize));
        Assert.DoesNotContain("cheatVehiclePanelCfg", LoadedStrings(validate));
        Assert.DoesNotContain("vehicleTypes", LoadedStrings(validate));
        Assert.DoesNotContain(
            bridge.Methods,
            method => method.Name == "GetRequiredCheatVehicleConfiguration");
        Assert.Contains(Calls(buildState), IsCall(BridgeType, "BuildVehicleCatalogItem"));
        Assert.Contains("initialFetters", LoadedStrings(buildState));
        Assert.Contains("isBackpack", LoadedStrings(buildState));
        Assert.Contains(Calls(buildState), IsCall(BridgeType, "IsBackpackVehicle"));
        Assert.DoesNotContain(Calls(buildState), IsCall(BridgeType, "AllVehicleValues"));
        Assert.DoesNotContain(Calls(buildCatalogItem), IsCall(BridgeType, "AllVehicleValues"));
    }

    [Fact]
    public void RuntimeEnchantmentFilter_IncludesAllConfiguredFamilies_AndRejectsIncompleteEntries()
    {
        Type bridge = LoadRuntimeBridgeType();
        System.Reflection.MethodInfo filter = Assert.Single(
            bridge.GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static),
            method => method.Name == "FilterRuntimeEnchantmentValues");
        object[] enumValues = Enum.GetValues<RuntimeFetterType>().Cast<object>().Skip(1).ToArray();
        System.Collections.Hashtable configuredTypes = new();
        foreach (object value in enumValues.Where(value => !Equals(value, RuntimeFetterType.MissingType)))
        {
            configuredTypes[value] = 1;
        }
        Func<object, bool> hasDetail = value => !Equals(value, RuntimeFetterType.MissingDetail);
        object?[] arguments = { enumValues, configuredTypes, hasDetail, null };

        IReadOnlyList<object> available = Assert.IsAssignableFrom<IReadOnlyList<object>>(
            filter.Invoke(null, arguments));
        IReadOnlyList<object> unavailable = Assert.IsAssignableFrom<IReadOnlyList<object>>(arguments[3]);

        Assert.Equal(
            new object[]
            {
                RuntimeFetterType.Poison,
                RuntimeFetterType.Poison_Advanced,
                RuntimeFetterType.Poison_Train,
                RuntimeFetterType.Poison_Railway,
                RuntimeFetterType.Poison_Domain
            },
            available);
        Assert.Equal(
            new object[] { RuntimeFetterType.MissingDetail, RuntimeFetterType.MissingType },
            unavailable);
    }

    [Fact]
    public void ConsumableGrant_UsesGameCapacityAndReturnsOwnedState()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition grant = RequireMethod(bridge, "GrantDisposable");
        MethodDefinition state = RequireMethod(bridge, "QueryOwnedState");

        Assert.Contains(Calls(grant), IsCall(BridgeType, "ReadDisposableCapacity"));
        Assert.Contains(Calls(grant), IsCall(BridgeType, "BuildOwnedConsumables"));
        Assert.Contains("ownedConsumables", LoadedStrings(state));
        Assert.Contains(5, LoadedInts(RequireMethod(bridge, "ReadDisposableCapacity")));
        Assert.Contains("CurrentSlotLimit", LoadedStrings(RequireMethod(bridge, "ReadDisposableCapacity")));
    }

    [Fact]
    public void DisposableCatalogAndGrant_FollowUnifiedStationIdentity_AndRejectGenericTemplates()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition catalog = RequireMethod(bridge, "QueryCatalog");
        MethodDefinition classifier = RequireMethod(bridge, "IsCatapultPoint");
        MethodDefinition disposableValues = RequireMethod(bridge, "CatalogDisposableValues");
        MethodDefinition store = RequireMethod(bridge, "ResolveDisposableStore");
        MethodDefinition template = RequireMethod(bridge, "TryGetDisposableTemplate");
        MethodDefinition data = RequireMethod(bridge, "TryGetDisposableData");
        MethodDefinition grantDisposable = RequireMethod(bridge, "GrantDisposable");
        MethodDefinition grantPoint = RequireMethod(bridge, "GrantCatapultPoint");

        // 1.493 起站点/贴膜改用 StationItemId 统一身份：枚举名变成 Station*，并新增
        // SpecialCatapult/CatapultFilm 通用模板。分类要读游戏身份，不能只认中文后缀。
        Assert.Contains(Calls(classifier), IsCall(BridgeType, "FindType"));
        Assert.Contains("MetroTD.DisposableSystem.StationItemId", LoadedStrings(classifier));
        Assert.Contains("FromKey", LoadedStrings(classifier));
        Assert.Contains("IsStation", LoadedStrings(classifier));
        Assert.Contains("Kind", LoadedStrings(classifier));

        // 模板与显示数据跟随游戏 ForItem（旧站点/贴膜会转交 LegacyStationItems 兼容库）。
        Assert.Contains("ForItem", LoadedStrings(store));
        Assert.Contains(Calls(template), IsCall(BridgeType, "ResolveDisposableStore"));
        Assert.Contains(Calls(data), IsCall(BridgeType, "ResolveDisposableStore"));

        // 通用站点/贴膜模板没有可发放身份，目录不再列出；获取入口先校验模板再发放。
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "HasDisposableTemplate"));
        Assert.Contains(Calls(catalog), IsCall(BridgeType, "CatalogDisposableValues"));
        // 新羁绊的站点/贴膜键由 StationItemId.Key 计算，不在枚举命名项里：目录要并入道具表模板键。
        Assert.Contains(Calls(disposableValues), IsCall(BridgeType, "AllEnumValues"));
        Assert.Contains(Calls(disposableValues), IsCall(BridgeType, "DistinctEnumValues"));
        Assert.Contains("disposableClassName", LoadedStrings(disposableValues));
        Assert.Contains("DISPOSABLE_TEMPLATE_MISSING", LoadedStrings(grantDisposable));
        Assert.Contains("CATAPULT_POINT_TEMPLATE_MISSING", LoadedStrings(grantPoint));
    }

    [Fact]
    public void Enchantments_HaveNoProductCountOrLevelLimit_AndDisplayPatchShowsAll()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition grant = RequireMethod(bridge, "GrantVehicle");
        MethodDefinition edit = RequireMethod(bridge, "SetVehicleEnchantment");
        TypeDefinition displayPatch = RequireType(assembly, DisplayPatchType);
        MethodDefinition prefix = RequireMethod(displayPatch, "Prefix");
        MethodDefinition postfix = RequireMethod(displayPatch, "Postfix");

        Assert.Contains(Calls(grant), IsCall(BridgeType, "PositiveInt"));
        Assert.Contains(Calls(edit), IsCall(BridgeType, "NonNegativeInt"));
        Assert.DoesNotContain(
            bridge.Fields,
            field => field.Name.Contains("Enchant", StringComparison.OrdinalIgnoreCase)
                     && field.Name.Contains("Max", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Calls(prefix), call => call.Name == "get_Count");
        Assert.Contains(Calls(postfix), call => call.DeclaringType.FullName == "UnityEngine.Mathf" && call.Name == "Sqrt");
        Assert.Contains(Calls(postfix), call => call.DeclaringType.FullName == "UnityEngine.RectTransform" && call.Name == "SetSizeWithCurrentAnchors");
        Assert.Contains(Calls(RequireMethod(displayPatch, "SetEnabled")), IsCall(DisplayPatchType, "RestoreLayouts"));
    }

    [Fact]
    public void BulkDeletes_AreSeparated_AndRelicRemovalIsOneItemPerFrame()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition consumables = RequireMethod(bridge, "ClearConsumables");
        MethodDefinition backpackPoints = RequireMethod(bridge, "ClearBackpackCatapultPoints");
        MethodDefinition fieldPoints = RequireMethod(bridge, "ClearFieldCatapultPoints");
        MethodDefinition startRemoveRelics = RequireMethod(bridge, "StartRemoveAllRelics");
        MethodDefinition tickRemoveRelics = RequireMethod(bridge, "TickRemoveAllRelics");

        Assert.Contains(Calls(consumables), IsCall(BridgeType, "ClearBackpackItems"));
        Assert.Contains(Calls(backpackPoints), IsCall(BridgeType, "ClearBackpackItems"));
        Assert.Contains(Calls(fieldPoints), IsCall(BridgeType, "DeleteFieldCatapult"));
        Assert.Contains("TryRemoveSuperModule", LoadedStrings(startRemoveRelics));
        Assert.Contains(Calls(tickRemoveRelics), call => call.Name == "Invoke");

        FieldDefinition budget = Assert.Single(
            bridge.Fields,
            field => field.HasConstant
                     && field.Constant is int value
                     && value == 1
                     && field.Name.Contains("RemoveAllRelics", StringComparison.OrdinalIgnoreCase));
        Assert.True(budget.IsLiteral && budget.IsStatic);
    }

    [Fact]
    public void BulkVehicleDeletes_MirrorGameRolesAndBuildStateBeforeDeleting()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        TypeDefinition controller = RequireType(assembly, ControllerType);
        MethodDefinition field = RequireMethod(bridge, "ClearFieldVehicles");
        MethodDefinition backpack = RequireMethod(bridge, "ClearBackpackVehicles");
        MethodDefinition clear = RequireMethod(bridge, "ClearVehiclesByRole");
        MethodDefinition classify = RequireMethod(bridge, "IsBackpackVehicle");
        MethodDefinition executeCore = RequireMethod(controller, "ExecuteCore");

        Assert.Contains(Calls(field), IsCall(BridgeType, "ClearVehiclesByRole"));
        Assert.Contains(Calls(backpack), IsCall(BridgeType, "ClearVehiclesByRole"));
        Assert.Contains(0, LoadedInts(field));
        Assert.Contains(1, LoadedInts(backpack));

        Assert.Contains(Calls(clear), IsCall(BridgeType, "GetRequiredSingleton"));
        Assert.Contains(Calls(clear), IsCall(BridgeType, "SnapshotVehicles"));
        Assert.Contains(Calls(clear), IsCall(BridgeType, "IsBackpackVehicle"));
        Assert.Contains(Calls(clear), IsCall(BridgeType, "BuildVehicleState"));
        Assert.Contains("DeleteVehicle", LoadedStrings(clear));
        Assert.Contains("removedCount", LoadedStrings(clear));
        Assert.Contains("fieldVehicleCount", LoadedStrings(clear));
        Assert.Contains("backpackVehicleCount", LoadedStrings(clear));
        Assert.Contains("场上没有可删除的战车。", LoadedStrings(clear));
        Assert.Contains("背包中没有可删除的战车。", LoadedStrings(clear));
        Assert.Contains(LoadedStrings(clear), value => value.Contains("未能删除", StringComparison.Ordinal));
        Assert.Contains(Calls(clear), call => call.Name == "Invoke");

        int buildStateIndex = FirstCallIndex(clear, IsCall(BridgeType, "BuildVehicleState"));
        int deleteInvokeIndex = FirstCallIndex(clear, call => call.Name == "Invoke");
        Assert.True(
            buildStateIndex >= 0 && deleteInvokeIndex > buildStateIndex,
            "战车状态必须在 DeleteVehicle 销毁组件之前读取。");

        // 游戏 GuiGameMcpVehicleRuntime.ResolveVehicleRole：背包战车 = 未激活 + 仍有选择按钮。
        Assert.Contains("vehicleSelectButton", LoadedStrings(classify));
        Assert.Contains(Calls(classify), IsCall(BridgeType, "GetMember"));
        Assert.Contains(Calls(classify), call => call.Name == "get_activeInHierarchy");
        Assert.Contains(Calls(classify), call => call.Name == "get_gameObject");

        Assert.Contains("cheat.clearfieldvehicles", LoadedStrings(executeCore));
        Assert.Contains("cheat.clearbackpackvehicles", LoadedStrings(executeCore));

        // Editor Bridge 与插件共用同一份命令分发，防止只加插件而漏掉 Editor 模式。
        string editorBridge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "Loopstructor.AutoPlayer.EditorBridge.Runtime",
            "UnityEditorCheatBridge.cs"));
        Assert.Contains(
            "CheatCommands.ClearFieldVehicles => m_bridge.ClearFieldVehicles()",
            editorBridge,
            StringComparison.Ordinal);
        Assert.Contains(
            "CheatCommands.ClearBackpackVehicles => m_bridge.ClearBackpackVehicles()",
            editorBridge,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ClickDelete_ConsumesInput_UsesExactHoveredPoint_AndResetsWithTransientFeatures()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition tick = RequireMethod(bridge, "TickFieldCatapultDeleteInput");
        MethodDefinition find = RequireMethod(bridge, "FindHoveredFieldCatapult");
        MethodDefinition reset = RequireMethod(bridge, "ResetTransientFeatures");
        TypeDefinition controller = RequireType(assembly, ControllerType);

        Assert.Contains(LoadedStrings(tick), value => value == "escapeKey");
        Assert.Contains(LoadedStrings(tick), value => value == "leftButton");
        Assert.Contains(Calls(tick), IsCall(BridgeType, "TryReadRawInput"));
        Assert.Contains(LoadedStrings(tick), value => value == "UseInputOnly");
        Assert.Contains(Calls(tick), IsCall(BridgeType, "FindHoveredFieldCatapult"));
        Assert.Contains(Calls(tick), IsCall(BridgeType, "DeleteFieldCatapult"));
        Assert.Contains(AllCalls(find), call => call.Name == "OverlapPoint");
        Assert.Contains(Calls(find), call => call.Name == "GetComponentsInChildren");
        Assert.DoesNotContain(LoadedFloats(find), value => Math.Abs(value - 1.6f) < 0.001f);
        FieldDefinition mode = Assert.Single(bridge.Fields, field => field.Name == "_fieldCatapultDeleteMode");
        Assert.Contains(
            reset.Body.Instructions,
            instruction => instruction.OpCode.Code == Code.Stfld
                           && instruction.Operand is FieldReference field
                           && field.FullName == mode.FullName);

        MethodDefinition controllerTick = RequireMethod(controller, "Tick");
        Assert.Contains(Calls(controllerTick), IsCall(BridgeType, "SetFieldCatapultDeleteMode"));
    }

    [Fact]
    public void SpawnPointCapture_ReadsRawInputDevices_InsteadOfTheGameReadOnlySnapshots()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition tick = RequireMethod(bridge, "TickSpawnPointCapture");
        MethodDefinition raw = RequireMethod(bridge, "TryReadRawInput");
        MethodDefinition altHeld = RequireMethod(bridge, "IsSpawnCaptureAltHeld");

        // 游戏的只读输入会被教程演出锁/模态面板/已消费标记清零；定位快捷键直接读 Input System 设备。
        Assert.Contains(Calls(tick), IsCall(BridgeType, "TryReadRawInput"));
        Assert.Contains(Calls(tick), IsCall(BridgeType, "IsSpawnCaptureAltHeld"));
        Assert.Contains(LoadedStrings(tick), value => value == "UnityEngine.InputSystem.Mouse");
        Assert.Contains(LoadedStrings(tick), value => value == "leftButton");
        Assert.Contains(LoadedStrings(tick), value => value == "wasPressedThisFrame");
        Assert.Contains(LoadedStrings(tick), value => value == "UseInputOnly");
        Assert.DoesNotContain("GetKeyPressStateRO", LoadedStrings(tick));
        Assert.DoesNotContain("GetMousePressStateRO", LoadedStrings(tick));

        // 激活游戏窗口的点击由鼠标触发，而 Alt 是失去焦点时按住的：Input System 会丢掉聚焦前的按键。
        // 因此 Input System 没有报告 Alt 时必须回退到系统级按键状态，否则第一次点击无法选点。
        Assert.Contains(Calls(altHeld), IsCall(BridgeType, "TryReadRawInput"));
        Assert.Contains(LoadedStrings(altHeld), value => value == "UnityEngine.InputSystem.Keyboard");
        Assert.Contains(LoadedStrings(altHeld), value => value == "leftAltKey");
        Assert.Contains(LoadedStrings(altHeld), value => value == "isPressed");
        Assert.Contains(Calls(altHeld), call => call.Name == "GetAsyncKeyState");
        Assert.Contains(bridge.Methods, method => method.Name == "GetAsyncKeyState" && method.IsPInvokeImpl);

        Assert.Contains(Calls(raw), IsCall(BridgeType, "FindType"));
        Assert.Contains(Calls(raw), IsCall(BridgeType, "GetStaticMember"));
        Assert.Contains(Calls(raw), IsCall(BridgeType, "GetMember"));
        Assert.Contains("current", LoadedStrings(raw));
    }

    [Fact]
    public void DeleteFieldCatapult_DisablesStationBeforeScriptedDeactivation()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition delete = RequireMethod(bridge, "DeleteFieldCatapult");

        int disableIndex = FirstCallIndex(
            delete,
            call => call.DeclaringType.FullName == "UnityEngine.Behaviour" && call.Name == "set_enabled");
        int destroyIndex = FirstCallIndex(delete, call => call.Name == "Invoke");
        Assert.True(
            disableIndex >= 0 && destroyIndex > disableIndex,
            "删除场上弹射点前必须先停用组件，让 CommonCatapult 在父物体仍激活时归还虚拟连线提示；" +
            "否则 DestroyStation 延迟停用父物体会触发 SetParent 报错。");
    }

    [Fact]
    public void VehicleRoster_DropsVehiclesWithoutDescriptionSoEveryListedEntryHasNameAndIcon()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition vehicleValues = RequireMethod(bridge, "AllVehicleValues");
        MethodDefinition described = RequireMethod(bridge, "DescribedVehicleValues");

        // Resources/SO/Vehicles 下有 275 个有组件的战车，但游戏只给其中 56 辆配了 RazorDescription；
        // 其余战车在游戏里同样没有中文名和图标，列进 QA 目录只会得到一串枚举 ID。
        Assert.Contains(Calls(vehicleValues), IsCall(BridgeType, "DescribedVehicleValues"));
        Assert.Contains("vehicleInfoData", LoadedStrings(described));
        Assert.Contains(
            Calls(described),
            call => call.DeclaringType.FullName == "System.Convert" && call.Name == "ToInt64");
        // 直接读字典，不调用缺配置时会打印错误的 GetVehicleDescription。
        Assert.DoesNotContain("GetVehicleDescription", LoadedStrings(described));
        Assert.DoesNotContain(
            Calls(described),
            call => call.DeclaringType.FullName == "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge" &&
                    call.Name == "InvokeInfoManager");
    }

    private static int FirstCallIndex(MethodDefinition method, Predicate<MethodReference> predicate)
    {
        Instruction[] instructions = method.Body.Instructions.ToArray();
        for (int index = 0; index < instructions.Length; index++)
        {
            Instruction instruction = instructions[index];
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn))
            {
                continue;
            }

            if (instruction.Operand is MethodReference reference && predicate(reference)) return index;
        }

        return -1;
    }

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

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static Type LoadRuntimeBridgeType()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        System.Reflection.Assembly assembly = System.Reflection.Assembly.LoadFrom(path);
        return assembly.GetType(BridgeType, throwOnError: true)!;
    }

    private enum RuntimeVehicleType
    {
        None,
        Shell_Pulse_L1,
        Shell_Pulse_L2,
        Shell_Pulse_L3,
        Shell_Pulse_L4,
        Link_Missing_L1
    }

    private sealed class RuntimeVehicleComponent
    {
        public RuntimeVehicleComponent(RuntimeVehicleType type) => vehicleType = type;

        public RuntimeVehicleType vehicleType { get; }
    }

    private enum RuntimeFetterType
    {
        None,
        Poison,
        Poison_Advanced,
        Poison_Train,
        Poison_Railway,
        Poison_Domain,
        MissingDetail,
        MissingType
    }

    private static TypeDefinition RequireType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.Types.Single(type => type.FullName == fullName);

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)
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

    private static IEnumerable<float> LoadedFloats(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldc_R4)
            .Select(instruction => (float)instruction.Operand);

    private static IEnumerable<string> LoadedStrings(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code == Code.Ldstr)
            .Select(instruction => instruction.Operand)
            .OfType<string>();

    private static IEnumerable<int> LoadedInts(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Ldc_I4 or Code.Ldc_I4_S
                or Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldc_I4_2 or Code.Ldc_I4_3
                or Code.Ldc_I4_4 or Code.Ldc_I4_5 or Code.Ldc_I4_6 or Code.Ldc_I4_7 or Code.Ldc_I4_8)
            .Select(instruction => instruction.OpCode.Code switch
            {
                Code.Ldc_I4_0 => 0,
                Code.Ldc_I4_1 => 1,
                Code.Ldc_I4_2 => 2,
                Code.Ldc_I4_3 => 3,
                Code.Ldc_I4_4 => 4,
                Code.Ldc_I4_5 => 5,
                Code.Ldc_I4_6 => 6,
                Code.Ldc_I4_7 => 7,
                Code.Ldc_I4_8 => 8,
                _ => Convert.ToInt32(instruction.Operand)
            });

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;
}
