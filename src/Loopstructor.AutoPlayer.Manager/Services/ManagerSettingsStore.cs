using System.Reflection;
using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Manager.Services;

public sealed class ManagerSettingsStore
{
    public ManagerSettingsStore(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(Protocol.DataRoot, "manager", "settings.json");
    }

    public string SettingsPath { get; }

    public ManagerSettings Load(out string warning)
    {
        warning = string.Empty;
        if (!File.Exists(SettingsPath))
        {
            return new ManagerSettings();
        }

        string text;
        try
        {
            text = File.ReadAllText(SettingsPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warning = $"无法读取 Manager 设置文件：{SettingsPath}：{exception.GetType().Name}: {exception.Message}";
            return new ManagerSettings();
        }

        JObject document;
        try
        {
            document = JObject.Parse(text);
        }
        catch (JsonException exception)
        {
            return QuarantineCorruptSettings(exception, out warning);
        }

        List<string> warnings = new();
        ManagerSettings settings = ReadSettings(document, warnings);
        bool hasSpeedOverrideSetting = document.Properties().Any(property =>
            string.Equals(property.Name, nameof(ManagerSettings.OverrideGameSpeed), StringComparison.OrdinalIgnoreCase));
        bool hasLegacySpeedState = document.Properties().Any(property =>
            string.Equals(property.Name, nameof(ManagerSettings.SpeedState), StringComparison.OrdinalIgnoreCase));
        if (!hasSpeedOverrideSetting && hasLegacySpeedState)
        {
            settings.OverrideGameSpeed = true;
            settings.SpeedState = 0;
            warnings.Add("已将旧版自动设置的 3x 倍速迁移为 1x 常速，避免自动游玩时帧率过低。");
        }

        settings.NormalizeUpdateSource();
        warning = string.Join(" ", warnings);
        return settings;
    }

    public void Save(ManagerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.NormalizeUpdateSource();
        AtomicFile.WriteAllText(SettingsPath, JsonConvert.SerializeObject(settings, Formatting.Indented));
    }

    private static ManagerSettings ReadSettings(JObject document, List<string> warnings)
    {
        try
        {
            ManagerSettings? strict = document.ToObject<ManagerSettings>();
            if (strict is not null)
            {
                List<string> invalidEnums = new();
                ManagerSettings defaults = new();
                foreach (PropertyInfo propertyInfo in typeof(ManagerSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!propertyInfo.PropertyType.IsEnum || !propertyInfo.CanRead || !propertyInfo.CanWrite) continue;
                    object? value = propertyInfo.GetValue(strict);
                    if (value is not null && !Enum.IsDefined(propertyInfo.PropertyType, value))
                    {
                        propertyInfo.SetValue(strict, propertyInfo.GetValue(defaults));
                        invalidEnums.Add(propertyInfo.Name);
                    }
                }

                AddInvalidFieldWarning(invalidEnums, warnings);
                return strict;
            }
        }
        catch (Exception)
        {
            // 个别字段的类型或枚举值无效时，退回逐字段读取，保留其余有效设置。
        }

        ManagerSettings settings = new();
        List<string> invalidFields = new();
        Dictionary<string, JProperty> properties = new(StringComparer.OrdinalIgnoreCase);
        foreach (JProperty property in document.Properties())
        {
            properties[property.Name] = property;
        }

        foreach (PropertyInfo propertyInfo in typeof(ManagerSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!propertyInfo.CanWrite || propertyInfo.GetIndexParameters().Length > 0) continue;
            if (!properties.TryGetValue(propertyInfo.Name, out JProperty? jsonProperty)) continue;
            try
            {
                object? value = jsonProperty.Value.ToObject(propertyInfo.PropertyType);
                if (propertyInfo.PropertyType.IsEnum
                    && value is not null
                    && !Enum.IsDefined(propertyInfo.PropertyType, value))
                {
                    invalidFields.Add(propertyInfo.Name);
                    continue;
                }
                propertyInfo.SetValue(settings, value);
            }
            catch (Exception)
            {
                invalidFields.Add(propertyInfo.Name);
            }
        }

        AddInvalidFieldWarning(invalidFields, warnings);
        return settings;
    }

    private static void AddInvalidFieldWarning(List<string> invalidFields, List<string> warnings)
    {
        if (invalidFields.Count == 0) return;
        invalidFields.Sort(StringComparer.Ordinal);
        warnings.Add($"Manager 设置中有 {invalidFields.Count} 个字段的值无效，已回退默认值并保留其余设置：{string.Join("、", invalidFields)}。");
    }

    private ManagerSettings QuarantineCorruptSettings(Exception exception, out string warning)
    {
        warning = string.Empty;
        string detail = $"{SettingsPath}：{exception.GetType().Name}: {exception.Message}";
        try
        {
            string quarantine = SettingsPath + ".bad-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            File.Move(SettingsPath, quarantine, overwrite: true);
            warning = $"无法读取 Manager 设置，已把损坏文件移到 {quarantine}。详细信息：{detail}";
        }
        catch (Exception moveException) when (moveException is IOException or UnauthorizedAccessException)
        {
            warning = $"无法读取 Manager 设置，且无法隔离损坏文件（{moveException.Message}）。详细信息：{detail}";
        }
        return new ManagerSettings();
    }
}
