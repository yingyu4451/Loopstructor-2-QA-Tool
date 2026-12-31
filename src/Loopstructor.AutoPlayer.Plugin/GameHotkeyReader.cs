using System;
using System.Reflection;
using UnityEngine;

namespace Loopstructor.AutoPlayer.Plugin;

internal enum GameHotkey
{
    ClearEnemies,
    SkipWave
}

/// <summary>
/// Reads the game's own developer-mode cheat keys (F clears the field, F1 ends the wave) and
/// the QA language shortcuts (Ctrl+A previous, Ctrl+D next) through the Unity Input System.
/// The plugin only compiles against Unity modules, never against Unity.InputSystem, so the
/// device graph is resolved reflectively. A miss is not fatal: the reader retries on a short
/// throttle because the input system initializes late.
/// </summary>
internal sealed class GameHotkeyReader
{
    private const string KeyboardTypeName = "UnityEngine.InputSystem.Keyboard";
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    private object? _keyboard;
    private PropertyInfo? _fKey;
    private PropertyInfo? _f1Key;
    private PropertyInfo? _aKey;
    private PropertyInfo? _dKey;
    private PropertyInfo? _leftCtrlKey;
    private PropertyInfo? _rightCtrlKey;
    private PropertyInfo? _wasPressedThisFrame;
    private PropertyInfo? _isPressed;
    private DateTime _nextResolveUtc;
    private string _lastError = string.Empty;

    public bool IsReady => _keyboard != null && _fKey != null && _f1Key != null &&
                           _aKey != null && _dKey != null && _leftCtrlKey != null && _rightCtrlKey != null &&
                           _wasPressedThisFrame != null && _isPressed != null;

    public bool TryResolve(out string reason)
    {
        if (IsReady)
        {
            reason = string.Empty;
            return true;
        }

        if (DateTime.UtcNow < _nextResolveUtc)
        {
            reason = _lastError;
            return false;
        }

        _nextResolveUtc = DateTime.UtcNow + RetryInterval;
        try
        {
            Type? keyboardType = FindType(KeyboardTypeName);
            if (keyboardType == null)
            {
                return Fail(out reason, "游戏输入系统尚未加载，找不到 " + KeyboardTypeName + "。");
            }

            PropertyInfo? current = keyboardType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
            object? keyboard = current?.GetValue(null);
            if (keyboard == null)
            {
                return Fail(out reason, "游戏输入系统尚未初始化键盘设备。");
            }

            PropertyInfo? fKey = keyboardType.GetProperty("fKey", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? f1Key = keyboardType.GetProperty("f1Key", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? aKey = keyboardType.GetProperty("aKey", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? dKey = keyboardType.GetProperty("dKey", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? leftCtrlKey = keyboardType.GetProperty("leftCtrlKey", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? rightCtrlKey = keyboardType.GetProperty("rightCtrlKey", BindingFlags.Public | BindingFlags.Instance);
            if (fKey == null || f1Key == null || aKey == null || dKey == null || leftCtrlKey == null || rightCtrlKey == null)
            {
                return Fail(out reason, "当前游戏的输入系统没有暴露 F、F1、A、D 或 Ctrl 按键。");
            }

            PropertyInfo? wasPressed = keyboardType.GetProperty(
                                         "wasPressedThisFrame",
                                         BindingFlags.Public | BindingFlags.Instance)
                                     ?? fKey.PropertyType.GetProperty(
                                         "wasPressedThisFrame",
                                         BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? isPressed = fKey.PropertyType.GetProperty(
                "isPressed",
                BindingFlags.Public | BindingFlags.Instance);
            if (wasPressed == null || isPressed == null)
            {
                return Fail(out reason, "当前游戏的输入系统无法读取按键按下状态。");
            }

            _keyboard = keyboard;
            _fKey = fKey;
            _f1Key = f1Key;
            _aKey = aKey;
            _dKey = dKey;
            _leftCtrlKey = leftCtrlKey;
            _rightCtrlKey = rightCtrlKey;
            _wasPressedThisFrame = wasPressed;
            _isPressed = isPressed;
            _lastError = string.Empty;
            reason = string.Empty;
            return true;
        }
        catch (Exception exception)
        {
            return Fail(out reason, "读取游戏输入系统失败：" + exception.Message);
        }
    }

    public bool WasPressedThisFrame(GameHotkey hotkey)
    {
        if (!IsReady) return false;

        try
        {
            return WasButtonPressedThisFrame(hotkey == GameHotkey.SkipWave ? _f1Key! : _fKey!);
        }
        catch
        {
            // A game update may invalidate the cached device graph; re-resolve on the next poll.
            ResetResolved();
            return false;
        }
    }

    /// <summary>
    /// 返回 Ctrl+A 的 -1 或 Ctrl+D 的 +1；文本输入框聚焦时不抢占按键。
    /// </summary>
    public int LanguageDirectionThisFrame()
    {
        if (!IsReady) return 0;

        try
        {
            if (IsTextInputFocused()) return 0;
            if (!IsControlPressed(_leftCtrlKey!) && !IsControlPressed(_rightCtrlKey!)) return 0;
            if (WasButtonPressedThisFrame(_aKey!)) return -1;
            if (WasButtonPressedThisFrame(_dKey!)) return 1;
            return 0;
        }
        catch
        {
            ResetResolved();
            return 0;
        }
    }

    private bool WasButtonPressedThisFrame(PropertyInfo keyProperty)
    {
        object? control = keyProperty.GetValue(_keyboard);
        return control != null && _wasPressedThisFrame!.GetValue(control) is bool pressed && pressed;
    }

    private bool IsControlPressed(PropertyInfo keyProperty)
    {
        object? control = keyProperty.GetValue(_keyboard);
        return control != null && _isPressed!.GetValue(control) is bool pressed && pressed;
    }

    private static bool IsTextInputFocused()
    {
        try
        {
            Type? eventSystemType = FindType("UnityEngine.EventSystems.EventSystem");
            if (eventSystemType == null) return false;
            object? eventSystem = eventSystemType.GetProperty(
                "current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (eventSystem == null) return false;
            object? selected = eventSystemType.GetProperty(
                "currentSelectedGameObject", BindingFlags.Public | BindingFlags.Instance)?.GetValue(eventSystem);
            if (selected is not GameObject selectedObject || selectedObject == null) return false;

            foreach (Component component in selectedObject.GetComponents<Component>())
            {
                string? fullName = component?.GetType().FullName;
                if (fullName == "TMPro.TMP_InputField" || fullName == "UnityEngine.UI.InputField")
                    return true;
            }
        }
        catch
        {
            // 读取焦点失败时不影响正常按键轮询。
        }

        return false;
    }

    private void ResetResolved()
    {
        _keyboard = null;
        _fKey = null;
        _f1Key = null;
        _aKey = null;
        _dKey = null;
        _leftCtrlKey = null;
        _rightCtrlKey = null;
        _wasPressedThisFrame = null;
        _isPressed = null;
        _nextResolveUtc = default;
    }

    private bool Fail(out string reason, string message)
    {
        _lastError = message;
        reason = message;
        return false;
    }

    private static Type? FindType(string fullName)
    {
        Type? direct = Type.GetType(fullName + ", Unity.InputSystem");
        if (direct != null) return direct;

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? candidate = assembly.GetType(fullName, throwOnError: false);
            if (candidate != null) return candidate;
        }

        return null;
    }
}
