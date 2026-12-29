using Loopstructor.AutoPlayer.Host;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 游戏关闭后 Manager 只能读取这份缓存；按来源和会话分开，避免切换构建或重开游戏后新旧数据混用。
/// </summary>
public sealed class OfflineDataCacheTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(
        Path.GetTempPath(),
        "loopstructor-offline-cache-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Read_ReturnsUnavailableWhenNothingHasBeenCached()
    {
        OfflineDataCache cache = new(_dataRoot);

        JObject result = (JObject)cache.Read();

        Assert.False(result.Value<bool>("available"));
        Assert.Empty((JObject)result["entries"]!);
    }

    [Fact]
    public void Record_PersistsAllEntriesAcrossCacheInstances()
    {
        OfflineDataCache cache = new(_dataRoot);
        cache.Record(
            "game",
            @"C:\Games\One",
            "session-one",
            "1.493",
            "hash-one",
            "cheat.queryCatalog",
            new JObject { ["vehicles"] = new JArray(new JObject { ["name"] = "猎犬 T-05" }) });
        cache.Record(
            "game",
            @"C:\Games\One",
            "session-one",
            "1.493",
            "hash-one",
            "cheat.queryState",
            new JObject { ["enabled"] = true });

        OfflineDataCache reopened = new(_dataRoot);
        JObject result = (JObject)reopened.Read();

        Assert.True(result.Value<bool>("available"));
        Assert.Equal("game", result.Value<string>("sourceKind"));
        Assert.Equal("1.493", result.Value<string>("buildLabel"));
        Assert.Equal("hash-one", result.Value<string>("buildHash"));
        Assert.NotNull(result.Value<string>("updatedAtUtc"));
        JObject entries = (JObject)result["entries"]!;
        Assert.Equal("猎犬 T-05", entries["cheat.queryCatalog"]!["vehicles"]![0]!["name"]!.Value<string>());
        Assert.True(entries["cheat.queryState"]!.Value<bool>("enabled"));
    }

    [Fact]
    public void NewSessionForSameBuild_KeepsEntriesAndUpdatesThem()
    {
        OfflineDataCache cache = new(_dataRoot);
        cache.Record("game", @"C:\Games\One", "session-one", "1.493", "h", "cheat.queryCatalog", new JObject { ["old"] = true });
        cache.Record("game", @"C:\Games\One", "session-one", "1.493", "h", "cheat.queryVehicles", new JObject { ["vehicles"] = new JArray() });

        cache.Record("game", @"C:\Games\One", "session-two", "1.493", "h", "cheat.queryCatalog", new JObject { ["new"] = true });

        JObject result = (JObject)cache.Read();
        JObject entries = (JObject)result["entries"]!;
        Assert.Equal(2, entries.Properties().Count());
        Assert.True(entries["cheat.queryCatalog"]!.Value<bool>("new"));
        Assert.NotNull(entries["cheat.queryVehicles"]);
    }

    [Fact]
    public void NewBuildForSameSource_ReplacesOldEntries()
    {
        OfflineDataCache cache = new(_dataRoot);
        cache.Record("game", @"C:\Games\One", "session-one", "1.493", "build-one", "cheat.queryCatalog", new JObject { ["old"] = true });
        cache.Record("game", @"C:\Games\One", "session-one", "1.493", "build-one", "cheat.queryVehicles", new JObject { ["vehicles"] = new JArray() });

        cache.Record("game", @"C:\Games\One", "session-two", "1.494", "build-two", "cheat.queryCatalog", new JObject { ["new"] = true });

        JObject result = (JObject)cache.Read();
        JObject entries = (JObject)result["entries"]!;
        Assert.Single(entries.Properties());
        Assert.True(entries["cheat.queryCatalog"]!.Value<bool>("new"));
        Assert.Null(entries["cheat.queryVehicles"]);
    }

    [Fact]
    public void SwitchingSource_ReadsTheMostRecentlyRecordedSource()
    {
        OfflineDataCache cache = new(_dataRoot);
        cache.Record("game", @"C:\Games\One", "game-session", "1.493", "g", "cheat.queryCatalog", new JObject { ["from"] = "game" });
        cache.Record("editor", @"D:\Projects\Loopstructor2", "editor:12", "2022.3", "e", "cheat.queryCatalog", new JObject { ["from"] = "editor" });

        JObject editorResult = (JObject)cache.Read();
        Assert.Equal("editor", editorResult.Value<string>("sourceKind"));
        Assert.Equal(@"D:\Projects\Loopstructor2", editorResult.Value<string>("sourceRoot"));
        Assert.Equal("editor", editorResult["entries"]!["cheat.queryCatalog"]!.Value<string>("from"));

        cache.Record("game", @"C:\Games\One", "game-session", "1.493", "g", "cheat.queryCatalog", new JObject { ["from"] = "game-again" });
        JObject gameResult = (JObject)cache.Read();
        Assert.Equal("game", gameResult.Value<string>("sourceKind"));
        Assert.Equal("game-again", gameResult["entries"]!["cheat.queryCatalog"]!.Value<string>("from"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of the per-test temp directory.
        }
    }
}
