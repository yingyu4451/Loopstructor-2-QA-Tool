using Loopstructor.AutoPlayer.Plugin;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：TryResolveRuntimeSaveFolder 每秒调用一次，旧 SaveManager 目录会递归枚举 Game_* 下全部文件
/// 并逐文件取最后写入时间。插件侧增加按根目录 + TTL 的扫描缓存（默认 30 秒）。
/// </summary>
public sealed class SaveWriteScanCacheTests
{
    [Fact]
    public void SameRoot_ReusesTheScanWithinTheTtl()
    {
        long now = 0;
        int scans = 0;
        RecursiveSaveWriteCache cache = new(() => now, TimeSpan.FromSeconds(30));
        string root = Path.Combine(Path.GetTempPath(), "loopstructor-legacy-" + Guid.NewGuid().ToString("N"));
        DateTime first = new(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
        DateTime second = first.AddSeconds(5);

        DateTime initial = cache.GetLatestWriteUtc(root, _ =>
        {
            scans++;
            return first;
        });
        Assert.Equal(first, initial);
        Assert.Equal(1, scans);

        now = 29_999;
        DateTime cached = cache.GetLatestWriteUtc(root, _ =>
        {
            scans++;
            return second;
        });
        Assert.Equal(first, cached);
        Assert.Equal(1, scans);

        now = 30_000;
        DateTime rescanned = cache.GetLatestWriteUtc(root, _ =>
        {
            scans++;
            return second;
        });
        Assert.Equal(second, rescanned);
        Assert.Equal(2, scans);
    }

    [Fact]
    public void RootChange_RescansImmediately()
    {
        long now = 0;
        int scans = 0;
        RecursiveSaveWriteCache cache = new(() => now, TimeSpan.FromSeconds(30));
        string firstRoot = Path.Combine(Path.GetTempPath(), "loopstructor-legacy-a-" + Guid.NewGuid().ToString("N"));
        string secondRoot = Path.Combine(Path.GetTempPath(), "loopstructor-legacy-b-" + Guid.NewGuid().ToString("N"));
        DateTime first = new(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
        DateTime second = first.AddMinutes(1);

        Assert.Equal(first, cache.GetLatestWriteUtc(firstRoot, _ => { scans++; return first; }));
        Assert.Equal(second, cache.GetLatestWriteUtc(secondRoot, _ => { scans++; return second; }));
        Assert.Equal(2, scans);

        // Returning to the first root must not reuse the stale value for another root.
        Assert.Equal(first, cache.GetLatestWriteUtc(firstRoot, _ => { scans++; return first; }));
        Assert.Equal(3, scans);
    }

    [Fact]
    public void EmptyRoot_NeverInvokesTheScanDelegate()
    {
        RecursiveSaveWriteCache cache = new(() => 0, TimeSpan.FromSeconds(30));
        int scans = 0;

        Assert.Equal(DateTime.MinValue, cache.GetLatestWriteUtc(null, _ => { scans++; return DateTime.UtcNow; }));
        Assert.Equal(DateTime.MinValue, cache.GetLatestWriteUtc(string.Empty, _ => { scans++; return DateTime.UtcNow; }));
        Assert.Equal(0, scans);
    }
}
