using System.Collections;
using System.Reflection;
using UnityEngine;

namespace Loopstructor.AutoPlayer.Plugin;

/// <summary>
/// 工具切换游戏语言后，补刷没有监听游戏本地化事件的图鉴详情、普通事件界面、领取奖励界面、基地升级界面和商店界面。
/// 游戏侧源码保持不变，全部通过反射调用现有入口；旧版本缺少成员时跳过，不影响语言切换本身。
/// </summary>
internal static class GameUiLanguageRefresh
{
    private const BindingFlags InstanceMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags StaticMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private const string GuidePanelTypeName = "MetroTD.UISystem.IllustratedGuidePanel";
    private const string NormalEventPanelTypeName = "MetroTD.UISystem.WaveFunctionNormalUI";
    private const string NormalEventOptionButtonTypeName = "MetroTD.UISystem.WaveFunctionNormalOptionButton";
    private const string StoryTextUtilityTypeName = "MetroTD.UISystem.WaveFunctionStoryTextUtility";
    private const string BattleAttributeConfigTypeName = "MetroTD.BattleSystem.BattleAttributeCfg";
    private const string EnemyMemoryEnumTypeName = "MetroTD.AISystem.EnemyMemoryEnum";
    private const string RewardPanelTypeName = "MetroTD.RewardSystem.RewardUIPanel";
    private const string RewardManagerTypeName = "MetroTD.RewardSystem.RewardManager";
    private const string BaseUiTypeName = "MetroTD.GameModeSystem.Whitebox.RunWhiteboxBaseUI";
    private const string DisposableManagerTypeName = "MetroTD.DisposableSystem.DisposableManager";
    private const string SuperModuleManagerTypeName = "MetroTD.SuperModuleSystem.SuperModuleManager";
    private const string InfoManagerTypeName = "MetroTD.InfoSystem.InfoManager";
    private const string ShopPanelTypeName = "MetroTD.ShopUI";
    private const string ShopOwnedVehiclePanelTypeName = "MetroTD.ShopOwnedVehiclePanel";
    private const string TmpTextTypeName = "TMPro.TMP_Text";
    private const string TextAnimatorTypeName = "Febucci.UI.TextAnimator";
    private const string TextAnimatorPlayerTypeName = "Febucci.UI.TextAnimatorPlayer";

    /// <summary>图鉴里由游戏代码写死的敌人属性名到敌人属性配置枚举的映射。</summary>
    private static readonly Dictionary<string, string> EnemyAttributeMembers = new(StringComparer.Ordinal)
    {
        ["生命值"] = "healthMax",
        ["攻击力"] = "attackDamage",
        ["移动速度"] = "moveSpeed",
        ["攻击距离"] = "attackDistance"
    };

    /// <summary>切换语言前记录图鉴当前展示的条目；切换后仍能刷新同一详情。</summary>
    internal sealed class Snapshot
    {
        internal sealed class GuideTarget
        {
            internal GuideTarget(Component page, object entry, bool isEnemy)
            {
                Page = page;
                Entry = entry;
                IsEnemy = isEnemy;
            }

            internal Component Page { get; }
            internal object Entry { get; }
            internal bool IsEnemy { get; }
        }

        internal List<GuideTarget> Guides { get; } = new();
    }

    /// <summary>在调用游戏 ChangeLanguage 前采集会因语言切换被原地重绘的状态。</summary>
    internal static Snapshot Capture()
    {
        Snapshot snapshot = new();
        try
        {
            CaptureGuides(snapshot);
        }
        catch
        {
            // 界面补刷是语言切换后的增强行为，结构不匹配时保持游戏原有行为。
        }

        return snapshot;
    }

    /// <summary>在游戏完成语言切换后刷新图鉴与普通事件面板；失败只记录日志，不改变切换结果。</summary>
    internal static void Refresh(Snapshot snapshot, Action<string>? warningLogger)
    {
        for (int i = 0; i < snapshot.Guides.Count; i++)
        {
            try
            {
                RefreshGuide(snapshot.Guides[i]);
            }
            catch (Exception exception)
            {
                warningLogger?.Invoke("刷新图鉴语言失败：" + Unwrap(exception).Message);
            }
        }

        try
        {
            RefreshNormalEventPanels(warningLogger);
        }
        catch (Exception exception)
        {
            warningLogger?.Invoke("刷新事件界面语言失败：" + Unwrap(exception).Message);
        }

        try
        {
            RefreshRewardPanels(warningLogger);
        }
        catch (Exception exception)
        {
            warningLogger?.Invoke("刷新领取奖励界面语言失败：" + Unwrap(exception).Message);
        }

        try
        {
            RefreshBaseUpgradePanels(warningLogger);
        }
        catch (Exception exception)
        {
            warningLogger?.Invoke("刷新基地升级界面语言失败：" + Unwrap(exception).Message);
        }

        try
        {
            RefreshShopPanels(warningLogger);
        }
        catch (Exception exception)
        {
            warningLogger?.Invoke("刷新商店界面语言失败：" + Unwrap(exception).Message);
        }
    }

    private static void CaptureGuides(Snapshot snapshot)
    {
        Type? panelType = FindType(GuidePanelTypeName);
        if (panelType == null) return;

        foreach (Component panel in FindSceneComponents(panelType))
        {
            if (!IsOpen(panel, panelType)) continue;
            FieldInfo? tabsField = panelType.GetField("m_tabs", InstanceMembers);
            if (tabsField?.GetValue(panel) is not Array tabs) continue;

            foreach (object? value in tabs)
            {
                if (value == null) continue;
                Type tabType = value.GetType();
                object? page = tabType.GetField("page", InstanceMembers)?.GetValue(value);
                if (page is not Component pageComponent || pageComponent == null) continue;
                object? category = tabType.GetField("category", InstanceMembers)?.GetValue(value);
                bool isEnemy = string.Equals(category?.ToString(), "Enemy", StringComparison.Ordinal);
                object? entry = FindDisplayedGuideEntry(pageComponent);
                if (entry != null)
                    snapshot.Guides.Add(new Snapshot.GuideTarget(pageComponent, entry, isEnemy));
            }
        }
    }

    /// <summary>图鉴页没有保存当前条目字段，按当前标题（必要时叠加简介）反查正在展示的条目。</summary>
    private static object? FindDisplayedGuideEntry(Component page)
    {
        Type pageType = page.GetType();
        string title = ReadText(pageType.GetField("m_title", InstanceMembers)?.GetValue(page));
        if (string.IsNullOrEmpty(title)) return null;
        string description = ReadText(pageType.GetField("m_description", InstanceMembers)?.GetValue(page));

        object? itemsHandle = pageType.GetField("m_items", InstanceMembers)?.GetValue(page);
        if (itemsHandle == null) return null;
        object? components = itemsHandle.GetType().GetProperty("Components", InstanceMembers)?.GetValue(itemsHandle);
        if (components is not IEnumerable items) return null;

        object? titleMatch = null;
        foreach (object? item in items)
        {
            if (item == null) continue;
            object? guideData = item.GetType().GetProperty("GuideData", InstanceMembers)?.GetValue(item);
            if (guideData == null) continue;
            if (!string.Equals(ReadProperty(guideData, "Title"), title, StringComparison.Ordinal)) continue;
            if (!string.IsNullOrEmpty(description) &&
                string.Equals(ReadProperty(guideData, "Text"), description, StringComparison.Ordinal))
            {
                return guideData;
            }

            titleMatch ??= guideData;
        }

        return titleMatch;
    }

    private static void RefreshGuide(Snapshot.GuideTarget target)
    {
        if (target.Page == null || target.Entry == null) return;
        // 游戏原版把敌人四项基础属性名写死为中文；借用敌人详情面板已有的本地化字段补齐。
        if (target.IsEnemy) LocalizeEnemyAttributeLabels(target.Entry);

        Component page = target.Page;
        MethodInfo? showDetails = page.GetType()
            .GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "ShowDetails" && method.GetParameters().Length == 1);
        if (showDetails != null) showDetails.Invoke(page, new object?[] { target.Entry });
    }

    /// <summary>将图鉴敌人属性上写死的 fallback 名称替换为游戏敌人属性配置的本地化名称。</summary>
    private static void LocalizeEnemyAttributeLabels(object entry)
    {
        try
        {
            LocalizeAttributeList(GetMemberValue(entry, "Attributes"));
            object? settings = GetMemberValue(entry, "Settings");
            if (settings != null) LocalizeAttributeList(GetMemberValue(settings, "attributes"));
        }
        catch
        {
            // 属性名补本地化失败时仍继续刷新标题、简介等主要文本。
        }
    }

    private static void LocalizeAttributeList(object? attributes)
    {
        if (attributes is not IEnumerable list) return;
        foreach (object? attribute in list)
        {
            if (attribute == null) continue;
            Type type = attribute.GetType();
            FieldInfo? labelField = type.GetField("label", InstanceMembers);
            FieldInfo? fallbackField = type.GetField("fallbackLabel", InstanceMembers);
            if (labelField == null || fallbackField == null) continue;
            if (labelField.GetValue(attribute) != null) continue;
            if (fallbackField.GetValue(attribute) is not string fallback) continue;
            if (!EnemyAttributeMembers.TryGetValue(fallback, out string? memberName)) continue;

            object? localizedName = ResolveEnemyAttributeName(memberName);
            if (localizedName != null) labelField.SetValue(attribute, localizedName);
        }
    }

    private static object? ResolveEnemyAttributeName(string memberName)
    {
        Type? enumType = FindType(EnemyMemoryEnumTypeName);
        Type? configType = FindType(BattleAttributeConfigTypeName);
        if (enumType == null || configType == null) return null;

        object? enumValue;
        try
        {
            enumValue = Enum.Parse(enumType, memberName);
        }
        catch
        {
            return null;
        }

        object? config = configType.GetProperty("Instance", StaticMembers)?.GetValue(null)
                         ?? configType.GetField("Instance", StaticMembers)?.GetValue(null);
        if (config == null) return null;

        MethodInfo? tryGet = configType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "TryGetEnemyAttributeData" && method.GetParameters().Length == 2);
        if (tryGet == null) return null;
        object?[] arguments = { enumValue, null };
        if (tryGet.Invoke(config, arguments) is not true) return null;

        object? info = arguments[1];
        return info?.GetType().GetField("enemyAttributeName", InstanceMembers)?.GetValue(info);
    }

    private static void RefreshNormalEventPanels(Action<string>? warningLogger)
    {
        Type? panelType = FindType(NormalEventPanelTypeName);
        if (panelType == null) return;

        foreach (Component panel in FindSceneComponents(panelType))
        {
            if (!IsOpen(panel, panelType)) continue;
            try
            {
                RefreshNormalEventPanel(panel, panelType);
            }
            catch (Exception exception)
            {
                warningLogger?.Invoke("刷新普通事件界面语言失败：" + Unwrap(exception).Message);
            }
        }
    }

    private static void RefreshNormalEventPanel(Component panel, Type panelType)
    {
        object? completion = panelType.GetField("m_managedCompletion", InstanceMembers)?.GetValue(panel);
        object? execute = panelType.GetField("m_managedExecute", InstanceMembers)?.GetValue(panel);
        bool managedError = completion != null && execute == null;

        // 先让正在逐字显示的当前行按游戏自己的流程收尾，沿用原有按钮状态刷新。
        if (ReadBool(panel, panelType, "m_isTypingStory"))
            InvokeSimple(panel, "CompleteCurrentTyping");

        // 事件选项的 {0} 参数在打开时缓存了旧语言名称，需先更新参数再重建历史记录和选项文本。
        RefreshNormalEventOfferArguments(panel, panelType);
        RefreshNormalEventTitle(panel, panelType);
        if (!managedError) RefreshNormalEventStoryText(panel, panelType);
        RefreshNormalEventOptionButtons(panel, panelType);
        RefreshNormalEventChoiceLayout(panel, panelType);
    }

    private static void RefreshNormalEventOfferArguments(Component panel, Type panelType)
    {
        Type? optionType = FindType(NormalEventOptionButtonTypeName);
        object? root = panelType.GetField("m_choiceContentRoot", InstanceMembers)?.GetValue(panel);
        if (optionType == null || root is not Transform rootTransform) return;

        foreach (Component option in rootTransform.GetComponentsInChildren(optionType, true))
        {
            if (option == null) continue;
            try
            {
                object? item = option.GetType().GetField("m_loadedItem", InstanceMembers)?.GetValue(option);
                if (item != null) RefreshOfferArguments(item);
            }
            catch
            {
                // 单个选项参数刷新失败不阻断选项文本、剧情或其他选项的刷新。
            }
        }
    }

    /// <summary>按当前语言重建事件选项本地化模板里的道具、遗物或战车名称参数。</summary>
    private static void RefreshOfferArguments(object item)
    {
        object? localized = GetMemberValue(item, "content_New");
        if (localized == null) return;
        PropertyInfo? argumentsProperty = localized.GetType().GetProperty("Arguments", InstanceMembers);
        if (argumentsProperty == null || !argumentsProperty.CanRead) return;
        if (argumentsProperty.GetValue(localized) is not IList arguments || arguments.Count == 0) return;

        string? name = ResolveOfferName(item);
        if (!string.IsNullOrEmpty(name)) arguments[0] = name;
    }

    private static string? ResolveOfferName(object item)
    {
        Type itemType = item.GetType();
        object? disposable = itemType.GetField("offerDisposable", InstanceMembers)?.GetValue(item);
        if (disposable != null)
        {
            string? name = ResolveDisposableName(disposable);
            if (!string.IsNullOrEmpty(name)) return name;
        }

        object? relic = itemType.GetField("offerRelic", InstanceMembers)?.GetValue(item);
        if (relic != null)
        {
            Type? managerType = FindType(SuperModuleManagerTypeName);
            MethodInfo? getDisplayName = managerType?.GetMethods(StaticMembers)
                .FirstOrDefault(method => method.Name == "GetSuperModuleDisplayName" && method.GetParameters().Length == 1);
            if (getDisplayName?.Invoke(null, new object?[] { relic }) is string relicName &&
                !string.IsNullOrEmpty(relicName))
            {
                return relicName;
            }
        }

        object? vehicle = itemType.GetField("offerVehicleType", InstanceMembers)?.GetValue(item);
        if (vehicle != null)
        {
            Type? infoType = FindType(InfoManagerTypeName);
            object? info = infoType != null ? GetSingleton(infoType) : null;
            MethodInfo? getDescription = infoType?.GetMethods(InstanceMembers)
                .FirstOrDefault(method => method.Name == "GetVehicleDescription" && method.GetParameters().Length == 1);
            object? description = info != null
                ? getDescription?.Invoke(info, new object?[] { vehicle })
                : null;
            object? name = description != null ? GetMemberValue(description, "name") : null;
            string vehicleName = ResolveLocalizedText(name);
            if (!string.IsNullOrEmpty(vehicleName)) return vehicleName;
        }

        return null;
    }

    private static string? ResolveDisposableName(object disposable)
    {
        Type? managerType = FindType(DisposableManagerTypeName);
        object? manager = managerType != null ? GetSingleton(managerType) : null;
        MethodInfo? getData = managerType?.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "GetDisposableData" && method.GetParameters().Length == 1);
        object? data = manager != null
            ? getData?.Invoke(manager, new object?[] { disposable })
            : null;
        object? name = data != null ? GetMemberValue(data, "name") : null;
        return ResolveLocalizedText(name);
    }

    private static void RefreshRewardPanels(Action<string>? warningLogger)
    {
        Type? panelType = FindType(RewardPanelTypeName);
        if (panelType == null) return;

        foreach (Component panel in FindSceneComponents(panelType))
        {
            try
            {
                if (!panel.gameObject.activeInHierarchy ||
                    !ReadBool(panel, panelType, "m_enter") ||
                    CountOf(GetMemberValue(panel, "DisplayedRewards")) == 0 ||
                    !HasPendingLevelRewards())
                {
                    continue;
                }

                // 复用奖励面板的数据刷新入口：按当前语言重建卡片、车辆名与剩余奖励文字。
                InvokeSimple(panel, "UpdateImmediately");
            }
            catch (Exception exception)
            {
                warningLogger?.Invoke("刷新领取奖励界面语言失败：" + Unwrap(exception).Message);
            }
        }
    }

    private static bool HasPendingLevelRewards()
    {
        Type? managerType = FindType(RewardManagerTypeName);
        object? manager = managerType != null ? GetSingleton(managerType) : null;
        if (manager == null || managerType == null) return false;

        MethodInfo? getPending = managerType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "GetPendingLevelRewardSettlements" && method.GetParameters().Length == 0);
        object? settlements = getPending?.Invoke(manager, null);
        return CountOf(settlements) > 0;
    }

    private static void RefreshBaseUpgradePanels(Action<string>? warningLogger)
    {
        Type? uiType = FindType(BaseUiTypeName);
        if (uiType == null) return;
        FieldInfo? openUpgrade = uiType.GetField("m_formalUpgrade", InstanceMembers);
        MethodInfo? refresh = uiType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "RefreshFormalUpgrade" && method.GetParameters().Length == 0);
        if (openUpgrade == null || refresh == null) return;

        foreach (Component ui in FindSceneComponents(uiType))
        {
            try
            {
                if (openUpgrade.GetValue(ui) is not Component panel ||
                    panel == null ||
                    !panel.gameObject.activeInHierarchy)
                {
                    continue;
                }

                // 复用基地宿主的行数据构建入口，增量重绑当前升级列表和等级/描述/按钮文字。
                refresh.Invoke(ui, null);
            }
            catch (Exception exception)
            {
                warningLogger?.Invoke("刷新基地升级界面语言失败：" + Unwrap(exception).Message);
            }
        }
    }

    private static void RefreshShopPanels(Action<string>? warningLogger)
    {
        Type? shopType = FindType(ShopPanelTypeName);
        if (shopType != null)
        {
            foreach (Component shop in FindSceneComponents(shopType))
            {
                try
                {
                    if (!shop.gameObject.activeInHierarchy ||
                        !IsOpen(shop, shopType) ||
                        !ReadBool(shop, shopType, "m_hasRenderedShopData") ||
                        CountOf(GetMemberValue(shop, "m_runtimeItems")) == 0)
                    {
                        continue;
                    }

                    // 复用当前商品快照重绘货架：重载卡片视图读取当前语言名称，不重新抽货或改动售出状态。
                    InvokeSimple(shop, "RenderShopData");
                }
                catch (Exception exception)
                {
                    warningLogger?.Invoke("刷新商店货架语言失败：" + Unwrap(exception).Message);
                }
            }
        }

        Type? ownedVehicleType = FindType(ShopOwnedVehiclePanelTypeName);
        if (ownedVehicleType == null) return;
        MethodInfo? refreshVehicles = ownedVehicleType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "RefreshVehicles" && method.GetParameters().Length == 0);
        FieldInfo? creator = ownedVehicleType.GetField("m_creator", InstanceMembers);
        if (refreshVehicles == null || creator == null) return;

        foreach (Component panel in FindSceneComponents(ownedVehicleType))
        {
            try
            {
                if (!panel.gameObject.activeInHierarchy ||
                    panel is not MonoBehaviour behaviour ||
                    !behaviour.isActiveAndEnabled ||
                    creator.GetValue(panel) == null)
                {
                    continue;
                }

                // 出售页的车主战车网格不监听本地化事件；复用现有增量刷新重载名称并关闭旧悬停详情。
                refreshVehicles.Invoke(panel, null);
            }
            catch (Exception exception)
            {
                warningLogger?.Invoke("刷新商店自有战车列表语言失败：" + Unwrap(exception).Message);
            }
        }
    }

    private static void RefreshNormalEventTitle(Component panel, Type panelType)
    {
        object? data = panelType.GetField("m_currentData", InstanceMembers)?.GetValue(panel);
        MethodInfo? setTitle = panelType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "SetEventTitle" && method.GetParameters().Length == 1);
        if (setTitle != null)
        {
            setTitle.Invoke(panel, new object?[] { data });
            return;
        }

        if (data == null) return;
        object? titleText = panelType.GetField("m_eventTitleText", InstanceMembers)?.GetValue(panel);
        SetText(titleText, ResolveLocalizedText(GetMemberValue(data, "title_New")));
    }

    private static void RefreshNormalEventStoryText(Component panel, Type panelType)
    {
        if (panelType.GetField("m_runtimeStoryPieceObjects", InstanceMembers)?.GetValue(panel) is not IList pieces) return;
        IList? eventStories = panelType.GetField("m_currentStoryList", InstanceMembers)?.GetValue(panel) as IList;
        IList? itemStories = panelType.GetField("m_currentItemStoryList", InstanceMembers)?.GetValue(panel) as IList;
        object? chosenItem = panelType.GetField("m_currentChooseItem", InstanceMembers)?.GetValue(panel);
        int eventCount = ReadInt(panel, panelType, "m_eventStoryAppendedCount");
        int itemCount = ReadInt(panel, panelType, "m_itemStoryAppendedCount");
        int choiceCount = chosenItem != null ? 1 : 0;

        if (!TryReadColor(panel, panelType, "m_currentStoryTitleColor", out Color currentTitleColor) ||
            !TryReadColor(panel, panelType, "m_currentStoryContentColor", out Color currentContentColor) ||
            !TryReadColor(panel, panelType, "m_historyStoryTitleColor", out Color historyTitleColor) ||
            !TryReadColor(panel, panelType, "m_historyStoryContentColor", out Color historyContentColor) ||
            !TryReadColor(panel, panelType, "m_choiceHistoryColor", out Color choiceHistoryColor))
        {
            return;
        }

        object? speaker = panelType.GetField("m_choiceHistorySpeaker", InstanceMembers)?.GetValue(panel);
        object? format = panelType.GetField("m_choiceHistoryFormat", InstanceMembers)?.GetValue(panel);
        Type? utilityType = FindType(StoryTextUtilityTypeName);
        MethodInfo? build = utilityType?.GetMethod(
            "Build",
            StaticMembers,
            null,
            new[] { typeof(string), typeof(string), typeof(Color), typeof(Color) },
            null);
        if (build == null) return;

        int lastIndex = pieces.Count - 1;
        object? lastStyleText = null;
        string lastStyleTitle = string.Empty;
        string lastStyleContent = string.Empty;
        bool lastWasChoiceHistory = false;
        bool lastWasStorySource = false;

        for (int i = 0; i < pieces.Count; i++)
        {
            object? storyLine = null;
            bool isChoiceHistory = false;
            string title;
            string content;
            if (i < eventCount)
            {
                storyLine = TryGetListItem(eventStories, i);
                if (storyLine == null) continue;
                title = ResolveLocalizedText(GetMemberValue(storyLine, "storyTitle"));
                content = ResolveLocalizedText(GetMemberValue(storyLine, "storyText"));
            }
            else if (chosenItem != null && i == eventCount)
            {
                isChoiceHistory = true;
                title = ResolveLocalizedText(speaker);
                content = ResolveLocalizedText(format, ResolveLocalizedText(GetMemberValue(chosenItem, "content_New")));
            }
            else
            {
                int itemIndex = i - eventCount - choiceCount;
                if (itemIndex < 0 || itemIndex >= itemCount) continue;
                storyLine = TryGetListItem(itemStories, itemIndex);
                if (storyLine == null) continue;
                title = ResolveLocalizedText(GetMemberValue(storyLine, "storyTitle"));
                content = ResolveLocalizedText(GetMemberValue(storyLine, "storyText"));
            }

            Color titleColor = isChoiceHistory ? choiceHistoryColor
                : i == lastIndex ? currentTitleColor : historyTitleColor;
            Color contentColor = isChoiceHistory ? choiceHistoryColor
                : i == lastIndex ? currentContentColor : historyContentColor;
            string styled = build.Invoke(null, new object?[] { title, content, titleColor, contentColor }) as string
                            ?? string.Empty;

            object? piece = pieces[i];
            if (!ApplyStoryPieceText(panel, panelType, piece, styled)) continue;
            if (i != lastIndex) continue;
            if (isChoiceHistory)
            {
                lastWasChoiceHistory = true;
                continue;
            }

            lastWasStorySource = true;
            lastStyleText = GetStoryPieceTextComponent(piece);
            lastStyleTitle = title;
            lastStyleContent = content;
        }

        if (lastWasStorySource)
        {
            SetField(panel, panelType, "m_currentStyledStoryText", lastStyleText);
            SetField(panel, panelType, "m_currentStyledStoryTitle", lastStyleTitle);
            SetField(panel, panelType, "m_currentStyledStoryContent", lastStyleContent);
        }
        else if (lastWasChoiceHistory)
        {
            SetField(panel, panelType, "m_currentStyledStoryText", null);
            SetField(panel, panelType, "m_currentStyledStoryTitle", string.Empty);
            SetField(panel, panelType, "m_currentStyledStoryContent", string.Empty);
        }

        InvokeSimple(panel, "RefreshStoryPieceLayout");
    }

    private static bool ApplyStoryPieceText(Component panel, Type panelType, object? pieceObject, string styledText)
    {
        object? textComponent = GetStoryPieceTextComponent(pieceObject);
        if (textComponent == null) return false;

        Type? playerType = FindType(TextAnimatorPlayerTypeName);
        if (playerType != null && textComponent is Component textOwner)
        {
            Component? player = textOwner.GetComponent(playerType);
            if (player != null)
                InvokeSimple(player, "StopShowingText");
        }

        Type? animatorType = FindType(TextAnimatorTypeName);
        Component? animator = animatorType != null && textComponent is Component animatorOwner
            ? animatorOwner.GetComponent(animatorType)
            : null;
        MethodInfo? setText = animator?.GetType().GetMethods(InstanceMembers)
            .FirstOrDefault(method =>
                method.Name == "SetText" &&
                method.GetParameters().Length == 2 &&
                method.GetParameters()[0].ParameterType == typeof(string) &&
                method.GetParameters()[1].ParameterType == typeof(bool));
        if (animator != null && setText != null)
        {
            setText.Invoke(animator, new object?[] { styledText, false });
            MethodInfo? showAll = animator.GetType().GetMethods(InstanceMembers)
                .FirstOrDefault(method =>
                    method.Name == "ShowAllCharacters" &&
                    method.GetParameters().Length == 1 &&
                    method.GetParameters()[0].ParameterType == typeof(bool));
            showAll?.Invoke(animator, new object?[] { true });
        }
        else
        {
            SetText(textComponent, styledText);
        }

        if (textComponent is Component component)
        {
            PropertyInfo? maxVisible = component.GetType().GetProperty("maxVisibleCharacters", InstanceMembers);
            if (maxVisible != null && maxVisible.CanWrite) maxVisible.SetValue(component, int.MaxValue);
        }

        MethodInfo? layout = panelType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "RefreshStoryPieceTextLayout" && method.GetParameters().Length == 1);
        layout?.Invoke(panel, new object?[] { textComponent });
        return true;
    }

    private static object? GetStoryPieceTextComponent(object? pieceObject)
    {
        if (pieceObject is not Transform pieceTransform) return null;
        Transform? context = FindChild(pieceTransform, "Context");
        Type? tmpTextType = FindType(TmpTextTypeName);
        return context == null || tmpTextType == null ? null : context.GetComponent(tmpTextType);
    }

    private static void RefreshNormalEventOptionButtons(Component panel, Type panelType)
    {
        Type? optionType = FindType(NormalEventOptionButtonTypeName);
        object? root = panelType.GetField("m_choiceContentRoot", InstanceMembers)?.GetValue(panel);
        if (optionType == null || root is not Transform rootTransform) return;

        foreach (Component option in rootTransform.GetComponentsInChildren(optionType, true))
        {
            if (option == null) continue;
            object? item = option.GetType().GetField("m_loadedItem", InstanceMembers)?.GetValue(option);
            if (item == null) continue;
            MethodInfo? applyText = option.GetType().GetMethods(InstanceMembers)
                .FirstOrDefault(method => method.Name == "ApplyText" && method.GetParameters().Length == 1);
            applyText?.Invoke(option, new object?[] { item });
        }
    }

    private static void RefreshNormalEventChoiceLayout(Component panel, Type panelType)
    {
        if (panelType.GetField("m_choiceSubmitted", InstanceMembers)?.GetValue(panel) is true) return;
        object? view = panelType.GetField("m_choiceViewRect", InstanceMembers)?.GetValue(panel);
        if (view is not Component viewComponent || viewComponent == null ||
            !viewComponent.gameObject.activeInHierarchy ||
            panel is not MonoBehaviour behaviour || !behaviour.isActiveAndEnabled)
        {
            return;
        }

        MethodInfo? refresh = panelType.GetMethods(InstanceMembers)
            .FirstOrDefault(method => method.Name == "RefreshChoiceLayoutNextFrame" && method.GetParameters().Length == 0);
        if (refresh?.Invoke(panel, null) is IEnumerator routine) behaviour.StartCoroutine(routine);
    }

    private static IEnumerable<Component> FindSceneComponents(Type type)
    {
        foreach (UnityEngine.Object item in Resources.FindObjectsOfTypeAll(type))
        {
            if (item is Component component && component != null && component.gameObject != null &&
                component.gameObject.scene.IsValid())
            {
                yield return component;
            }
        }
    }

    private static bool IsOpen(Component panel, Type panelType)
    {
        MethodInfo? isOpen = panelType.GetMethod(
            "IsOpen",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            Type.EmptyTypes,
            null);
        return isOpen != null && isOpen.Invoke(panel, null) is true;
    }

    private static object? GetMemberValue(object target, string name)
    {
        Type type = target.GetType();
        PropertyInfo? property = type.GetProperty(name, InstanceMembers);
        return property != null ? property.GetValue(target) : type.GetField(name, InstanceMembers)?.GetValue(target);
    }

    private static string ReadProperty(object target, string name)
    {
        object? value = target.GetType().GetProperty(name, InstanceMembers)?.GetValue(target);
        return value as string ?? string.Empty;
    }

    private static string ReadText(object? textComponent)
    {
        if (textComponent == null) return string.Empty;
        object? value = textComponent.GetType().GetProperty("text", InstanceMembers)?.GetValue(textComponent);
        return value as string ?? string.Empty;
    }

    private static void SetText(object? textComponent, string value)
    {
        if (textComponent == null) return;
        PropertyInfo? property = textComponent.GetType().GetProperty("text", InstanceMembers);
        if (property != null && property.CanWrite) property.SetValue(textComponent, value);
    }

    private static string ResolveLocalizedText(object? localizedString, string? formatArgument = null)
    {
        if (localizedString == null) return string.Empty;
        try
        {
            Type type = localizedString.GetType();
            if (formatArgument == null)
            {
                MethodInfo? zeroArgument = type.GetMethod(
                    "GetLocalizedString",
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null);
                if (zeroArgument != null)
                    return zeroArgument.Invoke(localizedString, null) as string ?? string.Empty;
            }

            MethodInfo? arrayArgument = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(method =>
                    method.Name == "GetLocalizedString" &&
                    method.GetParameters().Length == 1 &&
                    method.GetParameters()[0].ParameterType.IsArray);
            if (arrayArgument == null) return string.Empty;
            object?[] arguments = formatArgument == null
                ? new object?[] { Array.Empty<object>() }
                : new object?[] { new object?[] { formatArgument } };
            return arrayArgument.Invoke(localizedString, arguments) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static object? TryGetListItem(IList? list, int index)
    {
        if (list == null || index < 0 || index >= list.Count) return null;
        return list[index];
    }

    private static void SetField(object target, Type type, string name, object? value)
    {
        type.GetField(name, InstanceMembers)?.SetValue(target, value);
    }

    private static int ReadInt(object target, Type type, string name) =>
        type.GetField(name, InstanceMembers)?.GetValue(target) is int value ? value : 0;

    private static int CountOf(object? value)
    {
        if (value == null) return 0;
        if (value is ICollection collection) return collection.Count;
        return value.GetType().GetProperty("Count", InstanceMembers)?.GetValue(value) is int count ? count : 0;
    }

    private static object? GetSingleton(Type type)
    {
        const BindingFlags StaticHierarchy =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        return type.GetProperty("Instance", StaticHierarchy)?.GetValue(null)
               ?? type.GetField("Instance", StaticHierarchy)?.GetValue(null);
    }

    private static bool ReadBool(object target, Type type, string name) =>
        type.GetField(name, InstanceMembers)?.GetValue(target) is true;

    private static bool TryReadColor(object target, Type type, string name, out Color color)
    {
        if (type.GetField(name, InstanceMembers)?.GetValue(target) is Color value)
        {
            color = value;
            return true;
        }

        color = default;
        return false;
    }

    private static object? InvokeSimple(object target, string methodName)
    {
        MethodInfo? method = target.GetType().GetMethods(InstanceMembers)
            .FirstOrDefault(candidate => candidate.Name == methodName && candidate.GetParameters().Length == 0);
        return method?.Invoke(target, null);
    }

    private static Transform? FindChild(Transform root, string childName)
    {
        if (root == null) return null;
        if (string.Equals(root.name, childName, StringComparison.Ordinal)) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform? result = FindChild(root.GetChild(i), childName);
            if (result != null) return result;
        }

        return null;
    }

    private static Type? FindType(string fullName)
    {
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? type = assembly.GetType(fullName, false);
            if (type != null) return type;
        }

        return null;
    }

    private static Exception Unwrap(Exception exception) =>
        exception is TargetInvocationException target && target.InnerException != null
            ? target.InnerException
            : exception;
}
