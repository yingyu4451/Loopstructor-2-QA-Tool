using System;
using System.Reflection;
using HarmonyLib;
using Loopstructor.AutoPlayer.Core;
using UnityEngine;

namespace Loopstructor.AutoPlayer.Plugin;

/// <summary>
/// Manager launches the selected build directly and PlatformWriteIsolationPatch
/// skips SteamAPI.RestartAppIfNecessary, so Steam's in-game overlay is not
/// injected. The wishlist button would then silently return when the game sees
/// no overlay. Fall back to the system browser only for Manager direct launches;
/// a game started through Steam keeps using the native overlay.
/// </summary>
internal static class WishlistOverlayFallbackPatch
{
    private const string ControllerType = "URLController";
    private const string ControllerMethod = "OpenSteamWishListByOverlay";
    private const string PlatformModeType = "ActFramework_ByHZR.MainLoop.Version.PlatformModeService";

    private static bool _installed;

    public static bool TryInstall(Harmony harmony, Action<string> log)
    {
        if (_installed) return true;

        Type? controller = AccessTools.TypeByName(ControllerType);
        MethodInfo? target = controller?.GetMethod(
            ControllerMethod,
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        MethodInfo? prefix = AccessTools.Method(typeof(WishlistOverlayFallbackPatch), nameof(Prefix));
        if (target == null || prefix == null)
        {
            log("愿望单兜底未接入：URLController.OpenSteamWishListByOverlay 不存在。");
            return false;
        }

        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        _installed = true;
        log("已接入愿望单兜底：Manager 直接启动时用默认浏览器打开 Steam 愿望单。");
        return true;
    }

    private static bool Prefix(object __instance)
    {
        if (!IsSteamMode()) return true;
        if (!IsManagerDirectLaunch() && IsOverlayEnabled()) return true;

        FieldInfo? field = __instance.GetType().GetField(
            "steamWishListUrl",
            BindingFlags.Public | BindingFlags.Instance);
        string? url = field?.GetValue(__instance) as string;
        if (string.IsNullOrWhiteSpace(url)) return true;

        try
        {
            Application.OpenURL(url);
            return false;
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[Loopstructor QA] 无法打开 Steam 愿望单链接：" + exception.Message);
            return true;
        }
    }

    internal static bool IsManagerDirectLaunch() =>
        IsEnvironmentEnabled(Protocol.DirectLaunchEnvironmentVariable)
        || IsEnvironmentEnabled(Protocol.EnabledEnvironmentVariable);

    private static bool IsEnvironmentEnabled(string name) =>
        string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.Ordinal);

    internal static bool IsSteamMode()
    {
        Type? type = AccessTools.TypeByName(PlatformModeType);
        PropertyInfo? property = type?.GetProperty("IsSteamMode", BindingFlags.Public | BindingFlags.Static);
        return property?.GetValue(null) is true;
    }

    internal static bool IsOverlayEnabled()
    {
        Type? type = AccessTools.TypeByName("Steamworks.SteamUtils");
        MethodInfo? method = type?.GetMethod(
            "IsOverlayEnabled",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        return method?.Invoke(null, null) is true;
    }
}
