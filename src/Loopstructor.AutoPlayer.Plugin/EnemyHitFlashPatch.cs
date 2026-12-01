using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Loopstructor.AutoPlayer.Plugin;

/// <summary>
/// 将怪物受击闪白的硬编码 0.5 秒替换为可调时长；只改 PlayHit 的表现 Tween，不影响伤害。
/// </summary>
internal static class EnemyHitFlashPatch
{
    public const float DefaultDuration = 0.5f;
    public const float MinimumDuration = 0.05f;
    public const float MaximumDuration = 5f;

    private const string HarmonyId = "com.loopstructor.qa-tool.enemy-hit-flash";
    private static readonly object Sync = new();
    private static Harmony? _harmony;
    private static bool _installed;
    private static float _duration = DefaultDuration;

    public static float Duration => _duration;

    public static bool TryInstall(out string error)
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
                Type? handlerType = AccessTools.TypeByName("MetroTD.AISystem.AISpineMaterialHandler");
                MethodInfo? playHit = handlerType == null ? null : AccessTools.Method(handlerType, "PlayHit");
                MethodInfo? transpiler = typeof(EnemyHitFlashPatch).GetMethod(
                    nameof(TranspilePlayHit),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (playHit == null || transpiler == null)
                {
                    error = "当前游戏版本缺少 AISpineMaterialHandler.PlayHit，无法调整受击闪白时长。";
                    return false;
                }

                _harmony = new Harmony(HarmonyId);
                _harmony.Patch(playHit, transpiler: new HarmonyMethod(transpiler));
                _installed = true;
                error = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                error = "安装受击闪白补丁失败：" + exception.Message;
                return false;
            }
        }
    }

    public static bool SetDuration(float seconds, out string error)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) ||
            seconds < MinimumDuration || seconds > MaximumDuration)
        {
            error = $"{MinimumDuration:0.##} 到 {MaximumDuration:0.##} 秒之间的有限数字。";
            return false;
        }

        if (!TryInstall(out error)) return false;
        _duration = seconds;
        return true;
    }

    public static void Reset()
    {
        _duration = DefaultDuration;
    }

    private static IEnumerable<CodeInstruction> TranspilePlayHit(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? getter = typeof(EnemyHitFlashPatch).GetMethod(
            nameof(GetDuration),
            BindingFlags.Static | BindingFlags.NonPublic);
        if (getter == null) return instructions;

        List<CodeInstruction> result = new();
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldc_R4 &&
                instruction.operand is float value &&
                Math.Abs(value - DefaultDuration) < 0.0001f)
            {
                result.Add(new CodeInstruction(OpCodes.Call, getter));
                continue;
            }

            result.Add(instruction);
        }

        return result;
    }

    private static float GetDuration() => _duration;
}
