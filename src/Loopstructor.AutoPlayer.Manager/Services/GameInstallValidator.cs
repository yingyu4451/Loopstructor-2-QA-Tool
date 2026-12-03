using System.Diagnostics;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Loopstructor.AutoPlayer.Manager.Models;

namespace Loopstructor.AutoPlayer.Manager.Services;

public sealed class GameInstallValidator
{
    public const string FullSteamAppId = "3841840";
    public const string DemoSteamAppId = "3841850";
    public const string PlaytestSteamAppId = "3841860";
    public const string ExpectedSteamAppId = FullSteamAppId;

    private static readonly IReadOnlyDictionary<string, string> KnownSteamAppIds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FullSteamAppId] = "完整版",
            [DemoSteamAppId] = "Demo",
            [PlaytestSteamAppId] = "Playtest"
        };

    public async Task<GameInstallValidation> ValidateAsync(string candidateRoot, CancellationToken cancellationToken = default)
    {
        string root;
        try
        {
            root = Path.GetFullPath(candidateRoot ?? string.Empty)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception exception)
        {
            GameInstallValidation invalidPath = new() { GameRoot = candidateRoot ?? string.Empty };
            invalidPath.Errors.Add("所选路径无效。详细信息：" + exception.Message);
            return invalidPath;
        }

        GameInstallValidation result = new() { GameRoot = root };
        if (root.Any(character => character > 0x7f))
        {
            result.Errors.Add(
                "当前 BepInEx 与此 Unity Mono 构建不兼容包含中文或其他非 ASCII 字符的完整游戏路径。" +
                "游戏本体本身不受此限制；请仅将测试包移动到仅含 ASCII 字符的路径后重新选择（可包含英文字母、数字和空格）。" +
                "当前路径：" + root);
            return result;
        }

        if (!Directory.Exists(root))
        {
            result.Errors.Add("所选游戏目录不存在。");
            return result;
        }

        string[] managedAssemblies;
        try
        {
            managedAssemblies = Directory.GetDirectories(root, "*_Data", SearchOption.TopDirectoryOnly)
                .Select(directory => Path.Combine(directory, "Managed", "Assembly-CSharp.dll"))
                .Where(File.Exists)
                .ToArray();
        }
        catch (Exception exception)
        {
            result.Errors.Add("无法检查游戏目录。详细信息：" + exception.Message);
            return result;
        }

        if (managedAssemblies.Length != 1)
        {
            result.Errors.Add($"应当只存在一个 *_Data/Managed/Assembly-CSharp.dll，实际找到 {managedAssemblies.Length} 个。");
            return result;
        }

        result.AssemblyPath = managedAssemblies[0];
        result.DataDirectory = Directory.GetParent(Directory.GetParent(result.AssemblyPath)!.FullName)!.FullName;
        string dataName = Path.GetFileName(result.DataDirectory);
        string executableStem = dataName.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)
            ? dataName[..^5]
            : string.Empty;
        result.ExecutablePath = Path.Combine(root, executableStem + ".exe");

        if (!File.Exists(result.ExecutablePath))
        {
            result.Errors.Add("缺少与 Unity 数据目录对应的游戏可执行文件。");
        }

        if (!File.Exists(Path.Combine(root, "UnityPlayer.dll")))
        {
            result.Errors.Add("游戏构建根目录中缺少 UnityPlayer.dll。");
        }

        if (!File.Exists(Path.Combine(result.DataDirectory, "globalgamemanagers")))
        {
            result.Errors.Add("缺少 Unity globalgamemanagers 文件。");
        }

        string? declaredSteamAppId = null;
        string steamAppIdPath = Path.Combine(root, "steam_appid.txt");
        if (File.Exists(steamAppIdPath))
        {
            try
            {
                declaredSteamAppId = (await File.ReadAllTextAsync(steamAppIdPath, cancellationToken)).Trim();
            }
            catch (Exception exception)
            {
                result.Errors.Add("无法读取 steam_appid.txt。详细信息：" + exception.Message);
            }
        }

        result.SteamAppId = ResolveSteamAppId(root, declaredSteamAppId, out string? steamAppIdWarning);
        if (!string.IsNullOrWhiteSpace(steamAppIdWarning))
        {
            result.Warnings.Add(steamAppIdWarning);
        }

        if (File.Exists(result.ExecutablePath))
        {
            try
            {
                FileVersionInfo version = FileVersionInfo.GetVersionInfo(result.ExecutablePath);
                result.ProductName = version.ProductName ?? string.Empty;
                result.ProductVersion = version.ProductVersion ?? version.FileVersion ?? string.Empty;
            }
            catch (Exception exception)
            {
                result.Warnings.Add("无法读取可执行文件的版本元数据。详细信息：" + exception.Message);
            }
        }

        bool skyspineIdentity = executableStem.Contains("Skyspine", StringComparison.OrdinalIgnoreCase)
                                || result.ProductName.Contains("Skyspine", StringComparison.OrdinalIgnoreCase);
        if (!skyspineIdentity)
        {
            result.Errors.Add("该构建未标识为 Loopstructor 2: Skyspine；不接受旧版 Loopstructor 构建。");
        }

        if (result.Errors.Count > 0)
        {
            return result;
        }

        try
        {
            (bool contractPresent, string mvid) = ReadAutomationContract(result.AssemblyPath);
            result.AssemblyMvid = mvid;
            if (!contractPresent)
            {
                result.Errors.Add("Assembly-CSharp.dll 不包含 Skyspine GuiGameAutomation 运行时合同。");
                return result;
            }

            result.AssemblySha256 = await ComputeSha256Async(result.AssemblyPath, cancellationToken);
        }
        catch (Exception exception)
        {
            result.Errors.Add("无法验证 Assembly-CSharp.dll。详细信息：" + exception.Message);
        }

        return result;
    }

    /// <summary>
    /// 以所选安装为准解析 Steam AppID：Steam 库安装优先读 appmanifest 的 installdir，
    /// 独立 QA 构建才回退 steam_appid.txt，最后才使用完整版 AppID。
    /// </summary>
    internal static string ResolveSteamAppId(string root, string? declaredAppId, out string? warning)
    {
        warning = null;
        string trimmedDeclared = (declaredAppId ?? string.Empty).Trim();
        bool declaredValid = trimmedDeclared.Length > 0 && trimmedDeclared.All(char.IsDigit);
        if (trimmedDeclared.Length > 0 && !declaredValid)
        {
            warning = $"steam_appid.txt 内容「{trimmedDeclared}」不是有效 AppID，已忽略并改用所选安装的 Steam 清单。";
            trimmedDeclared = string.Empty;
        }

        string? manifestAppId = TryReadSteamLibraryAppId(root, out string? manifestWarning);
        if (!string.IsNullOrWhiteSpace(manifestWarning))
        {
            warning = string.IsNullOrWhiteSpace(warning) ? manifestWarning : warning + " " + manifestWarning;
        }

        if (!string.IsNullOrWhiteSpace(manifestAppId))
        {
            if (declaredValid && !string.Equals(manifestAppId, trimmedDeclared, StringComparison.Ordinal))
            {
                string mismatch = $"steam_appid.txt={trimmedDeclared} 与 Steam 清单的 {manifestAppId} 不一致，按所选安装的 Steam 清单使用 {manifestAppId}。";
                warning = string.IsNullOrWhiteSpace(warning) ? mismatch : warning + " " + mismatch;
            }

            return manifestAppId;
        }

        if (declaredValid)
        {
            if (!KnownSteamAppIds.ContainsKey(trimmedDeclared))
            {
                string unknown = $"steam_appid.txt 的 {trimmedDeclared} 不是已知的 Skyspine 应用，按所选构建声明使用。";
                warning = string.IsNullOrWhiteSpace(warning) ? unknown : warning + " " + unknown;
            }

            return trimmedDeclared;
        }

        warning = string.IsNullOrWhiteSpace(warning)
            ? $"未找到 Steam 清单或 steam_appid.txt，使用完整版 AppID {FullSteamAppId}。"
            : warning + $" 未找到 Steam 清单或有效 steam_appid.txt，使用完整版 AppID {FullSteamAppId}。";
        return FullSteamAppId;
    }

    private static string? TryReadSteamLibraryAppId(string root, out string? warning)
    {
        warning = null;
        try
        {
            DirectoryInfo? directory = new(Path.GetFullPath(root));
            DirectoryInfo? steamApps = null;
            while (directory != null)
            {
                if (string.Equals(directory.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    steamApps = directory;
                    break;
                }

                directory = directory.Parent;
            }

            if (steamApps == null) return null;
            string installDirectory = Path.GetFileName(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            foreach (string manifestPath in Directory.EnumerateFiles(steamApps.FullName, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(manifestPath);
                Match appIdMatch = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"");
                Match installMatch = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"");
                if (!appIdMatch.Success || !installMatch.Success) continue;
                if (!string.Equals(installMatch.Groups[1].Value, installDirectory, StringComparison.OrdinalIgnoreCase))
                    continue;
                return appIdMatch.Groups[1].Value;
            }
        }
        catch (Exception exception)
        {
            warning = "读取 Steam 库清单失败，已回退到 steam_appid.txt 或完整版 AppID：" + exception.Message;
        }

        return null;
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using SHA256 sha256 = SHA256.Create();
        byte[] digest = await sha256.ComputeHashAsync(stream, cancellationToken);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static (bool ContractPresent, string Mvid) ReadAutomationContract(string assemblyPath)
    {
        using FileStream stream = File.Open(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using PEReader peReader = new(stream, PEStreamOptions.LeaveOpen);
        if (!peReader.HasMetadata)
        {
            return (false, string.Empty);
        }

        MetadataReader metadata = peReader.GetMetadataReader();
        bool hasStateRuntime = false;
        bool hasStartRuntime = false;
        bool hasResult = false;
        foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
        {
            TypeDefinition definition = metadata.GetTypeDefinition(handle);
            string typeNamespace = metadata.GetString(definition.Namespace);
            if (!string.Equals(typeNamespace, "GuiGameAutomation.Runtime", StringComparison.Ordinal))
            {
                continue;
            }

            string name = metadata.GetString(definition.Name);
            hasStateRuntime |= string.Equals(name, "GuiGameMcpStateRuntime", StringComparison.Ordinal);
            hasStartRuntime |= string.Equals(name, "GuiGameMcpStartFlowRuntime", StringComparison.Ordinal);
            hasResult |= string.Equals(name, "GuiGameMcpResult", StringComparison.Ordinal);
        }

        ModuleDefinition module = metadata.GetModuleDefinition();
        string mvid = module.Mvid.IsNil ? string.Empty : metadata.GetGuid(module.Mvid).ToString("D");
        return (hasStateRuntime && hasStartRuntime && hasResult, mvid);
    }
}
