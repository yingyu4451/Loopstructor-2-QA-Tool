using Loopstructor.AutoPlayer.EditorBridge.Runtime;
using Newtonsoft.Json.Linq;

namespace UnityEngine
{
    /// <summary>
    /// 测试工程不引用 UnityEngine；这里只提供 EditorRunStatusReader 读取存档路径所需的最小桩。
    /// </summary>
    internal static class Application
    {
        public static string persistentDataPath { get; set; } = string.Empty;
    }
}

namespace Loopstructor.AutoPlayer.Tests
{
    /// <summary>
    /// 回归覆盖：Host 每 850ms 轮询 /api/status，Editor 侧不能每次都在主线程重扫 PlayerFlow
    /// 与旧存档目录。EditorRunStatusReader 以短 TTL 缓存运行状态，同时保留返回字段结构。
    /// </summary>
    public sealed class EditorRunStatusReaderCacheTests : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "loopstructor-editor-run-status",
            Guid.NewGuid().ToString("N"));
        private readonly TimeSpan _originalCacheTtl = EditorRunStatusReader.CacheTtl;

        public EditorRunStatusReaderCacheTests()
        {
            Directory.CreateDirectory(_root);
            UnityEngine.Application.persistentDataPath = _root;
            EditorRunStatusReader.CacheTtl = TimeSpan.FromSeconds(2);
            EditorRunStatusReader.ResetCache();
        }

        public void Dispose()
        {
            EditorRunStatusReader.CacheTtl = _originalCacheTtl;
            EditorRunStatusReader.ResetCache();
            UnityEngine.Application.persistentDataPath = string.Empty;
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void Build_ReportsTheNewestFlowSlotAndKeepsTheStatusShape()
        {
            string older = CreateSlot("slot_older", DateTime.UtcNow.AddMinutes(-10));
            string newer = CreateSlot("slot_newer", DateTime.UtcNow.AddMinutes(-1));

            JObject status = EditorRunStatusReader.Build();

            Assert.Equal(Path.GetFullPath(newer), status.Value<string>("activeSaveRoot"));
            Assert.NotEqual(Path.GetFullPath(older), status.Value<string>("activeSaveRoot"));
            Assert.False(status.Value<bool>("runStatusReady")); // 测试域没有游戏 HUD，进度未就绪
            Assert.Equal(0, status.Value<int>("currentChapter"));
            Assert.Equal(-1, status.Value<int>("currentMapLayer"));
            Assert.Equal(
                new[] { "activeSaveRoot", "currentChapter", "currentMapLayer", "runStatusReady" },
                status.Properties()
                    .Select(property => property.Name)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray());
        }

        [Fact]
        public void DefaultCacheTtl_StaysShortEnoughForAutoBackups()
        {
            Assert.True(_originalCacheTtl >= TimeSpan.FromSeconds(1) && _originalCacheTtl <= TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void Build_ReusesTheCachedStatusWithinTheTtl()
        {
            EditorRunStatusReader.CacheTtl = TimeSpan.FromMinutes(1);
            string first = CreateSlot("slot_first", DateTime.UtcNow.AddMinutes(-10));
            Assert.Equal(Path.GetFullPath(first), EditorRunStatusReader.Build().Value<string>("activeSaveRoot"));

            string second = CreateSlot("slot_second", DateTime.UtcNow);
            // TTL 内不重扫存档目录，因此新出现的更新存档暂时不会被选中。
            Assert.Equal(Path.GetFullPath(first), EditorRunStatusReader.Build().Value<string>("activeSaveRoot"));

            EditorRunStatusReader.ResetCache();
            Assert.Equal(Path.GetFullPath(second), EditorRunStatusReader.Build().Value<string>("activeSaveRoot"));
        }

        [Fact]
        public void Build_RescansAfterTheTtlExpires()
        {
            EditorRunStatusReader.CacheTtl = TimeSpan.Zero;
            string first = CreateSlot("slot_first", DateTime.UtcNow.AddMinutes(-10));
            Assert.Equal(Path.GetFullPath(first), EditorRunStatusReader.Build().Value<string>("activeSaveRoot"));

            string second = CreateSlot("slot_second", DateTime.UtcNow);
            Assert.Equal(Path.GetFullPath(second), EditorRunStatusReader.Build().Value<string>("activeSaveRoot"));
        }

        [Fact]
        public void Build_ReturnsIndependentStatusObjects()
        {
            string slot = CreateSlot("slot_first", DateTime.UtcNow);
            JObject first = EditorRunStatusReader.Build();
            first["activeSaveRoot"] = "tampered";

            JObject second = EditorRunStatusReader.Build();

            Assert.Equal(Path.GetFullPath(slot), second.Value<string>("activeSaveRoot"));
            Assert.Equal("tampered", first.Value<string>("activeSaveRoot"));
        }

        [Fact]
        public void Build_StaysNotReadyWhenThePersistentDirectoryIsUnavailable()
        {
            UnityEngine.Application.persistentDataPath = Path.Combine(_root, "missing");

            JObject status = EditorRunStatusReader.Build();

            Assert.False(status.Value<bool>("runStatusReady"));
            Assert.Equal(string.Empty, status.Value<string>("activeSaveRoot"));
            Assert.Equal(0, status.Value<int>("currentChapter"));
            Assert.Equal(-1, status.Value<int>("currentMapLayer"));
        }

        private string CreateSlot(string slotName, DateTime writtenUtc)
        {
            string slot = Path.Combine(_root, "PlayerFlow", slotName);
            Directory.CreateDirectory(slot);
            string profile = Path.Combine(slot, "profile.json");
            File.WriteAllText(profile, "{}");
            File.SetLastWriteTimeUtc(profile, writtenUtc);
            return slot;
        }
    }
}
