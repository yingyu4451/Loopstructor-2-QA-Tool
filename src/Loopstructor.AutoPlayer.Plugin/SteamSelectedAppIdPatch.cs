using System;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using Loopstructor.AutoPlayer.Core;

namespace Loopstructor.AutoPlayer.Plugin;

/// <summary>
/// The game hardcodes the full-game AppID in SteamPlatformGuard and passes it
/// to SteamManager.EnsureInitialized. When Steam launches the Demo, that full
/// ID makes RestartAppIfNecessary switch to the full-game install. Replace the
/// requested AppID with the selected build's AppID before SteamManager creates
/// its instance.
/// </summary>
internal static class SteamSelectedAppIdPatch
{
    private const string ManagerType = "SteamManager";
    private const string ManagerMethod = "EnsureInitialized";
    private const string AppIdArgument = "-loopstructor-qa-steam-appid";

    private static bool _installed;

    public static bool TryInstall(Harmony harmony, Action<string> log)
    {
        if (_installed) return true;

        Type? manager = AccessTools.TypeByName(ManagerType);
        MethodInfo? target = manager?.GetMethod(
            ManagerMethod,
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: new[] { typeof(uint) },
            modifiers: null);
        MethodInfo? prefix = AccessTools.Method(typeof(SteamSelectedAppIdPatch), nameof(Prefix));
        MethodInfo? awake = manager?.GetMethod(
            "Awake",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        MethodInfo? awakePrefix = AccessTools.Method(typeof(SteamSelectedAppIdPatch), nameof(AwakePrefix));
        if (target == null || prefix == null)
        {
            log("Steam AppID 校正未接入：SteamManager.EnsureInitialized(uint) 不存在。");
            return false;
        }

        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        if (awake != null && awakePrefix != null)
        {
            harmony.Patch(awake, prefix: new HarmonyMethod(awakePrefix));
        }

        _installed = true;
        log("已接入 Steam AppID 校正：游戏按所选构建的 AppID 初始化并启动。");
        return true;
    }

    private static void Prefix(ref uint appId)
    {
        if (TryGetSelectedAppId(out uint selected)) appId = selected;
    }

    private static void AwakePrefix(object __instance)
    {
        if (!TryGetSelectedAppId(out uint selected)) return;
        FieldInfo? field = __instance.GetType().GetField(
            "appid",
            BindingFlags.Public | BindingFlags.Instance);
        if (field == null) return;

        try
        {
            field.SetValue(__instance, Activator.CreateInstance(field.FieldType, selected));
        }
        catch (Exception)
        {
            // EnsureInitialized still corrects the AppID when this field is read-only.
        }
    }

    internal static bool TryGetSelectedAppId(out uint appId)
    {
        appId = 0;
        string?[] candidates =
        {
            ReadCommandLineAppId(),
            Environment.GetEnvironmentVariable("SteamAppId"),
            Environment.GetEnvironmentVariable("SteamGameId"),
            ReadSteamAppIdFile()
        };
        foreach (string? candidate in candidates)
        {
            if (uint.TryParse(candidate?.Trim(), out appId) && appId > 0)
            {
                return true;
            }
        }

        appId = 0;
        return false;
    }

    private static string? ReadCommandLineAppId()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int index = 0; index + 1 < args.Length; index++)
        {
            if (string.Equals(args[index], AppIdArgument, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static string? ReadSteamAppIdFile()
    {
        try
        {
            string path = Path.Combine(Paths.GameRootPath, "steam_appid.txt");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
