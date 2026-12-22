namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：仅安装 UPM 包时 Editor 心跳每 2 秒全量哈希 Assembly-CSharp.dll，Host 每 850ms
/// 轮询 /api/status 又在主线程重复哈希，并每次创建未释放的 Process。这里锁定启动期缓存
/// 进程信息、按「路径 + 长度 + 最后写入时间」缓存哈希，以及心跳登记字段保持不变。
/// </summary>
public sealed class QaBridgeServerPerformanceContractTests
{
    [Fact]
    public void RefreshRegistrationAndBuildStatus_ShareCachedAssemblyHash()
    {
        string source = ReadServerSource();
        string refresh = ExtractMethod(source, "public void RefreshRegistration()");
        string status = ExtractMethod(source, "private JToken BuildStatus()");
        string cache = ExtractMethod(source, "private string GetAssemblySha256()");
        string stamp = ExtractMethod(source, "private static bool TryReadFileStamp(");

        // 心跳与状态接口都不能每次轮询都读取整个程序集文件。
        Assert.DoesNotContain("HashFile(", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain("HashFile(", status, StringComparison.Ordinal);
        Assert.Contains("GetAssemblySha256()", refresh, StringComparison.Ordinal);
        Assert.Contains("GetAssemblySha256()", status, StringComparison.Ordinal);
        // 只有缓存方法内部调用一次未缓存的全量哈希。
        Assert.Equal(1, CountOccurrences(source, "HashFile(path)"));

        // 文件未变时只看元数据：路径 + 长度 + 最后写入时间；缓存读取需要线程安全。
        Assert.Contains("lock (m_assemblyHashLock)", cache, StringComparison.Ordinal);
        Assert.Contains("m_assemblyHashPath", cache, StringComparison.Ordinal);
        Assert.Contains("m_assemblyHashLength", cache, StringComparison.Ordinal);
        Assert.Contains("m_assemblyHashWriteUtc", cache, StringComparison.Ordinal);
        Assert.Contains("HashFile(path)", cache, StringComparison.Ordinal);
        Assert.Contains("LastWriteTimeUtc", stamp, StringComparison.Ordinal);
        Assert.Contains(".Length", stamp, StringComparison.Ordinal);
    }

    [Fact]
    public void Heartbeat_ReusesTheCachedProcessIdentityWhileStillRefreshingLastSeenAt()
    {
        string source = ReadServerSource();
        string start = ExtractMethod(source, "public void Start()");
        string refresh = ExtractMethod(source, "public void RefreshRegistration()");
        string status = ExtractMethod(source, "private JToken BuildStatus()");
        string heartbeat = ExtractMethod(source, "private void Heartbeat()");

        Assert.Equal(1, CountOccurrences(source, "Process.GetCurrentProcess()"));
        Assert.Contains("Process.GetCurrentProcess()", start, StringComparison.Ordinal);
        Assert.Contains("using (Process", start, StringComparison.Ordinal);
        Assert.Contains("MainModule", start, StringComparison.Ordinal);
        Assert.DoesNotContain("Process.GetCurrentProcess", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain("MainModule", refresh, StringComparison.Ordinal);
        Assert.DoesNotContain("Process.GetCurrentProcess", status, StringComparison.Ordinal);
        Assert.Contains("[\"processId\"] = m_processId", refresh, StringComparison.Ordinal);
        Assert.Contains("[\"unityExecutablePath\"] = m_unityExecutablePath", refresh, StringComparison.Ordinal);
        Assert.Contains("m_processId", status, StringComparison.Ordinal);

        // 心跳仍每 2 秒刷新一次实例登记，lastSeenAt 有效期不能退化。
        Assert.Contains("RefreshRegistration()", heartbeat, StringComparison.Ordinal);
        Assert.Contains("2d", heartbeat, StringComparison.Ordinal);
        Assert.Contains("[\"lastSeenAt\"]", refresh, StringComparison.Ordinal);
        Assert.Contains("EditorApplication.update += Heartbeat", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AssemblyHash_IsStillSixtyFourZerosWhenTheScriptAssemblyIsUnavailable()
    {
        string source = ReadServerSource();
        string hashFile = ExtractMethod(source, "private static string HashFile(string path)");
        string cache = ExtractMethod(source, "private string GetAssemblySha256()");

        Assert.Contains("new string('0', 64)", source, StringComparison.Ordinal);
        Assert.Contains("catch", hashFile, StringComparison.Ordinal);
        Assert.Contains("new string('0', 64)", hashFile, StringComparison.Ordinal);
        Assert.Contains("ZeroSha256", cache, StringComparison.Ordinal);
    }

    private static string ReadServerSource()
    {
        DirectoryInfo? cursor = new(AppContext.BaseDirectory);
        while (cursor != null)
        {
            if (File.Exists(Path.Combine(cursor.FullName, "Loopstructor.AutoPlayer.sln")))
            {
                return File.ReadAllText(Path.Combine(
                    cursor.FullName,
                    "resources",
                    "unity-package",
                    "com.loopstructor.qa-editor-bridge",
                    "Editor",
                    "QaBridgeServer.cs"));
            }

            cursor = cursor.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private static string ExtractMethod(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "未找到方法签名：" + signature);
        int brace = source.IndexOf('{', start);
        Assert.True(brace >= 0, "未找到方法体：" + signature);
        int depth = 0;
        for (int index = brace; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(brace, index - brace + 1);
            }
        }

        throw new InvalidOperationException("方法体未闭合：" + signature);
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
