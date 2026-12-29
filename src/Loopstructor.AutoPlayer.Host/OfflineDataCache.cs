using System.Security.Cryptography;
using System.Text;
using Loopstructor.AutoPlayer.Manager.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Host;

/// <summary>
/// 把最近一次连接里读取到的游戏页面数据按来源缓存到磁盘。
/// 游戏未运行时 Manager 通过 cache.read 取回这些条目做只读浏览；
/// 同一来源的构建哈希变化时清空旧条目，避免不同构建的数据混在一起；
/// 同一构建的多次启动只更新各自读取到的条目，保留其余缓存供离线查看。
/// </summary>
internal sealed class OfflineDataCache
{
    private const int CacheSchemaVersion = 1;
    private const string LastSourceFileName = "last.json";
    private const string MetadataFileName = "metadata.json";
    private const string EntriesDirectoryName = "entries";
    private readonly object _gate = new();
    private readonly string _root;

    public OfflineDataCache(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _root = Path.Combine(Path.GetFullPath(dataRoot), "cache");
    }

    /// <summary>
    /// 记录一条成功读取的数据。写盘失败不影响正常控制命令；下一次读取会再次写入。
    /// </summary>
    public void Record(
        string sourceKind,
        string sourceRoot,
        string sessionKey,
        string buildLabel,
        string buildHash,
        string entryName,
        JToken data)
    {
        if (string.IsNullOrWhiteSpace(sourceKind) || !IsSafeEntryName(entryName) || data == null) return;

        lock (_gate)
        {
            try
            {
                string normalizedRoot = NormalizeSourceRoot(sourceRoot);
                string sourceKey = ComputeSourceKey(sourceKind, normalizedRoot);
                string directory = Path.Combine(_root, sourceKey);
                string entries = Path.Combine(directory, EntriesDirectoryName);
                Directory.CreateDirectory(entries);

                CacheMetadata? metadata = ReadMetadata(directory);
                bool sameBuild = metadata != null
                                 && metadata.SchemaVersion == CacheSchemaVersion
                                 && string.Equals(metadata.BuildHash, buildHash ?? string.Empty, StringComparison.Ordinal);
                if (!sameBuild)
                {
                    if (Directory.Exists(entries))
                    {
                        foreach (string existing in Directory.EnumerateFiles(entries))
                        {
                            File.Delete(existing);
                        }
                    }

                    metadata = new CacheMetadata
                    {
                        SchemaVersion = CacheSchemaVersion,
                        SourceKind = sourceKind,
                        SourceRoot = normalizedRoot,
                        SessionKey = sessionKey ?? string.Empty,
                    };
                }

                metadata!.SessionKey = sessionKey ?? string.Empty;
                AtomicFile.WriteAllText(Path.Combine(entries, entryName + ".json"), data.ToString(Formatting.None));
                metadata!.BuildLabel = buildLabel ?? string.Empty;
                metadata.BuildHash = buildHash ?? string.Empty;
                metadata.UpdatedAtUtc = DateTime.UtcNow;
                AtomicFile.WriteAllText(Path.Combine(directory, MetadataFileName), JsonConvert.SerializeObject(metadata, Formatting.Indented));

                if (!string.Equals(ReadLastSourceKey(), sourceKey, StringComparison.Ordinal))
                {
                    AtomicFile.WriteAllText(
                        Path.Combine(_root, LastSourceFileName),
                        JsonConvert.SerializeObject(new { sourceKey }, Formatting.Indented));
                }
            }
            catch (Exception)
            {
                // 缓存是派生数据，磁盘读写失败不能阻断游戏控制或目录读取。
            }
        }
    }

    /// <summary>读取最近一次会话的缓存快照；没有可用缓存时返回 available=false。</summary>
    public JToken Read()
    {
        lock (_gate)
        {
            try
            {
                string? sourceKey = ReadLastSourceKey();
                if (string.IsNullOrWhiteSpace(sourceKey)) return Unavailable();
                string directory = Path.Combine(_root, sourceKey);
                CacheMetadata? metadata = ReadMetadata(directory);
                if (metadata == null || metadata.SchemaVersion != CacheSchemaVersion) return Unavailable();

                JObject entries = new();
                string entriesDirectory = Path.Combine(directory, EntriesDirectoryName);
                if (Directory.Exists(entriesDirectory))
                {
                    foreach (string file in Directory.EnumerateFiles(entriesDirectory, "*.json"))
                    {
                        string entryName = Path.GetFileNameWithoutExtension(file);
                        if (!IsSafeEntryName(entryName)) continue;
                        try
                        {
                            entries[entryName] = JToken.Parse(File.ReadAllText(file));
                        }
                        catch (JsonException)
                        {
                            // 单个损坏条目跳过，其余缓存仍可使用。
                        }
                    }
                }

                return new JObject
                {
                    ["available"] = entries.Count > 0,
                    ["updatedAtUtc"] = metadata.UpdatedAtUtc == default
                        ? null
                        : metadata.UpdatedAtUtc.ToString("O"),
                    ["sourceKind"] = metadata.SourceKind,
                    ["sourceRoot"] = metadata.SourceRoot,
                    ["buildLabel"] = metadata.BuildLabel,
                    ["buildHash"] = metadata.BuildHash,
                    ["entries"] = entries,
                };
            }
            catch (Exception)
            {
                return Unavailable();
            }
        }
    }

    private static JToken Unavailable() => new JObject
    {
        ["available"] = false,
        ["entries"] = new JObject(),
    };

    private CacheMetadata? ReadMetadata(string directory)
    {
        try
        {
            string path = Path.Combine(directory, MetadataFileName);
            return File.Exists(path)
                ? JsonConvert.DeserializeObject<CacheMetadata>(File.ReadAllText(path))
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? ReadLastSourceKey()
    {
        try
        {
            string path = Path.Combine(_root, LastSourceFileName);
            if (!File.Exists(path)) return null;
            JObject document = JObject.Parse(File.ReadAllText(path));
            string value = document.Value<string>("sourceKey") ?? string.Empty;
            return value.Length > 0 && value.All(character => char.IsLetterOrDigit(character)) ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsSafeEntryName(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_');

    private static string NormalizeSourceRoot(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string ComputeSourceKey(string sourceKind, string normalizedRoot)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sourceKind + "\n" + normalizedRoot.ToUpperInvariant()));
        return Convert.ToHexString(hash).Substring(0, 16).ToLowerInvariant();
    }

    private sealed class CacheMetadata
    {
        public int SchemaVersion { get; set; } = CacheSchemaVersion;
        public string SourceKind { get; set; } = string.Empty;
        public string SourceRoot { get; set; } = string.Empty;
        public string SessionKey { get; set; } = string.Empty;
        public string BuildLabel { get; set; } = string.Empty;
        public string BuildHash { get; set; } = string.Empty;
        public DateTime UpdatedAtUtc { get; set; }
    }
}
