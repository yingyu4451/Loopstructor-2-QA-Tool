using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Loopstructor.AutoPlayer.Plugin;

/// <summary>
/// 持久解除“有未领取奖励箱就不能选关/开战”的门禁。
/// 不领取、不清空奖励，也不改奖励账本；只跳过奖励箱对选关和开战入口的拦截。
/// </summary>
internal static class RewardChestBypassPatch
{
    private const string HarmonyId = "com.loopstructor.qa-tool.reward-chest-bypass";
    private static readonly object Sync = new();
    private static Harmony? _harmony;
    private static bool _installed;
    private static bool _enabled;
    private static PropertyInfo? _roomPanelInstance;
    private static MethodInfo? _roomPanelSetBlocked;
    private static MethodInfo? _roomPanelSetPendingRewards;
    private static PropertyInfo? _multiFunInstance;
    private static MethodInfo? _multiFunSetBlocked;
    private static Type? _rewardManagerType;
    private static MethodInfo? _hasPendingLevelRewards;
    private static MethodInfo[] _startGateMethods = Array.Empty<MethodInfo>();

    public static bool IsActive => _enabled;

    public static bool SetEnabled(bool enabled, out string message)
    {
        message = string.Empty;
        if (!enabled)
        {
            _enabled = false;
            message = "已恢复奖励箱的选关与开战限制。";
            return true;
        }

        if (!EnsureInstalled(out string installError))
        {
            message = installError;
            return false;
        }

        _enabled = true;
        if (ApplyOpen(out _))
        {
            message = "奖励箱将不再阻止选关和开战；奖励不会自动领取。";
            return true;
        }

        message = "已开启；当前选关入口尚未创建，进入选关界面后自动生效（开战入口已放行）。";
        return true;
    }

    public static void Reset()
    {
        _enabled = false;
    }

    internal static bool TryInstall(out string error) => EnsureInstalled(out error);

    private static bool EnsureInstalled(out string error)
    {
        lock (Sync)
        {
            if (_installed && _harmony != null)
            {
                error = string.Empty;
                return true;
            }

            try
            {
                if (!ResolveGateAccessors(out error)) return false;
                if (!ResolveStartGateAccessors(out error)) return false;

                MethodInfo? prefix = typeof(RewardChestBypassPatch).GetMethod(
                    nameof(ForceOpen),
                    BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo? transpiler = typeof(RewardChestBypassPatch).GetMethod(
                    nameof(TranspileStartGate),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (prefix == null || transpiler == null ||
                    _roomPanelSetBlocked == null || _multiFunSetBlocked == null ||
                    _startGateMethods.Length == 0)
                {
                    error = "奖励箱选关补丁初始化失败。";
                    return false;
                }

                HarmonyMethod harmonyPrefix = new(prefix);
                HarmonyMethod harmonyTranspiler = new(transpiler);
                _harmony = new Harmony(HarmonyId);
                foreach (MethodInfo target in _startGateMethods)
                {
                    // 流程引导第二波有独立的“已解析同节点战斗数据”校验；
                    // 跳过奖励箱门禁会让未领奖/未选关的引导点击直接进入这里，
                    // 游戏随后抛出 InvalidOperationException。这里保留原门禁。
                    if (string.Equals(target.Name, "ClickFlowGuidedWaveCore", StringComparison.Ordinal))
                        continue;

                    _harmony.Patch(target, transpiler: harmonyTranspiler);
                }
                _harmony.Patch(_roomPanelSetBlocked, prefix: harmonyPrefix);
                if (_roomPanelSetPendingRewards != null)
                    _harmony.Patch(_roomPanelSetPendingRewards, prefix: harmonyPrefix);
                _harmony.Patch(_multiFunSetBlocked, prefix: harmonyPrefix);
                _installed = true;
                error = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                error = "安装奖励箱选关补丁失败：" + exception.Message;
                return false;
            }
        }
    }

    /// <summary>门禁刷新会把 blocked 写回 true；前缀在写入前临时改为 false（__0 即第一个参数）。</summary>
    private static void ForceOpen(ref bool __0)
    {
        if (IsActive) __0 = false;
    }

    /// <summary>
    /// 只替换开战入口里对“未领取关卡奖励”的检查；待展示战斗事件仍由原逻辑拦截。
    /// </summary>
    private static IEnumerable<CodeInstruction> TranspileStartGate(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? replacement = typeof(RewardChestBypassPatch).GetMethod(
            nameof(ShouldBlockStartOnPendingLevelRewards),
            BindingFlags.Static | BindingFlags.NonPublic);
        if (replacement == null) return instructions;

        List<CodeInstruction> result = new();
        foreach (CodeInstruction instruction in instructions)
        {
            if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                instruction.operand is MethodInfo called &&
                called.Name == "HasPendingLevelRewards" &&
                called.DeclaringType == _rewardManagerType)
            {
                result.Add(new CodeInstruction(OpCodes.Call, replacement));
                continue;
            }

            result.Add(instruction);
        }

        return result;
    }

    /// <summary>替换后的调用：开关开启时把待领取奖励视为不阻塞，关闭时恢复原判断。</summary>
    private static bool ShouldBlockStartOnPendingLevelRewards(object manager)
    {
        if (IsActive) return false;
        return _hasPendingLevelRewards != null &&
               (bool)(_hasPendingLevelRewards.Invoke(manager, null) ?? true);
    }

    private static bool ApplyOpen(out string error)
    {
        error = string.Empty;
        if (!ResolveGateAccessors(out error)) return false;

        try
        {
            bool applied = false;
            object? roomPanel = _roomPanelInstance?.GetValue(null, null);
            if (roomPanel != null && _roomPanelSetBlocked != null)
            {
                _roomPanelSetBlocked.Invoke(roomPanel, new object[] { false });
                applied = true;
            }
            if (roomPanel != null && _roomPanelSetPendingRewards != null)
            {
                // 新版选关面板会因待领奖励收起整批选项；只解除输入锁还不够，必须同步清掉收起条件。
                _roomPanelSetPendingRewards.Invoke(roomPanel, new object[] { false });
                applied = true;
            }

            object? multiFun = _multiFunInstance?.GetValue(null, null);
            if (multiFun != null && _multiFunSetBlocked != null)
            {
                _multiFunSetBlocked.Invoke(multiFun, new object[] { false });
                applied = true;
            }

            if (!applied)
            {
                error = "当前不在选关界面。";
                return false;
            }

            return true;
        }
        catch (Exception exception)
        {
            error = "解除奖励箱选关锁失败：" + exception.Message;
            return false;
        }
    }

    private static bool ResolveGateAccessors(out string error)
    {
        error = string.Empty;
        if (_roomPanelInstance != null && _roomPanelSetBlocked != null &&
            _multiFunInstance != null && _multiFunSetBlocked != null)
            return true;

        try
        {
            Type? roomPanelType = AccessTools.TypeByName("MetroTD.UISystem.RoomMapChoosePanel");
            Type? multiFunType = AccessTools.TypeByName("MetroTD.UISystem.MultiFunBtn");
            const BindingFlags staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            const BindingFlags instanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            _roomPanelInstance = roomPanelType?.GetProperty("Instance", staticFlags);
            _roomPanelSetBlocked = roomPanelType?.GetMethod(
                "SetRewardChoiceBlocked", instanceFlags, null, new[] { typeof(bool) }, null);
            _roomPanelSetPendingRewards = roomPanelType?.GetMethod(
                "SetPendingRewards", instanceFlags, null, new[] { typeof(bool) }, null);
            _multiFunInstance = multiFunType?.GetProperty("Instance", staticFlags);
            _multiFunSetBlocked = multiFunType?.GetMethod(
                "SetRewardChoiceBlocked", instanceFlags, null, new[] { typeof(bool) }, null);
        }
        catch (Exception exception)
        {
            error = "解析奖励箱选关接口失败：" + exception.Message;
            return false;
        }

        if (_roomPanelInstance == null || _roomPanelSetBlocked == null ||
            _multiFunInstance == null || _multiFunSetBlocked == null)
        {
            error = "当前游戏版本缺少奖励箱选关接口，无法临时开放选关。";
            return false;
        }

        return true;
    }

    /// <summary>解析开战入口：点击按钮、流程引导入口和提交前的最终门禁。</summary>
    private static bool ResolveStartGateAccessors(out string error)
    {
        error = string.Empty;
        if (_rewardManagerType != null && _hasPendingLevelRewards != null && _startGateMethods.Length > 0)
            return true;

        try
        {
            Type? rewardManagerType = AccessTools.TypeByName("MetroTD.RewardSystem.RewardManager");
            Type? startWaveButtonType = AccessTools.TypeByName("StartWaveButton");
            Type? waveProgressType = AccessTools.TypeByName("MetroTD.RoomSystem.WaveProgressController");

            _rewardManagerType = rewardManagerType;
            _hasPendingLevelRewards = rewardManagerType == null
                ? null
                : AccessTools.Method(rewardManagerType, "HasPendingLevelRewards");

            MethodInfo? clickEvent = startWaveButtonType == null
                ? null
                : AccessTools.Method(startWaveButtonType, "ClickEvent");
            MethodInfo? guidedWave = startWaveButtonType == null
                ? null
                : AccessTools.Method(startWaveButtonType, "ClickFlowGuidedWaveCore");
            MethodInfo? commitWave = waveProgressType == null
                ? null
                : AccessTools.Method(waveProgressType, "CommitPreparedWave");

            _startGateMethods = new[] { clickEvent, guidedWave, commitWave }
                .Where(method => method != null)
                .Cast<MethodInfo>()
                .ToArray();
        }
        catch (Exception exception)
        {
            error = "解析奖励箱开战接口失败：" + exception.Message;
            return false;
        }

        if (_rewardManagerType == null || _hasPendingLevelRewards == null ||
            _startGateMethods.Length < 3)
        {
            error = "当前游戏版本缺少奖励箱开战门禁，无法在未领奖时开战。";
            return false;
        }

        return true;
    }
}
