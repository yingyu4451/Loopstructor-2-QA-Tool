using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Loopstructor.AutoPlayer.Manager.Services;
using Newtonsoft.Json;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class SaveBackupServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "loopstructor-save-backup-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ResidentPlayer_CreatesChapterLevelDatedSnapshots_AndAppliesRetention()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 2 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        File.WriteAllText(Path.Combine(source, "progress.json"), "two");
        await ObserveStep(service, settings, source, chapter: 1, level: 3);
        File.WriteAllText(Path.Combine(source, "progress.json"), "three");
        await ObserveStep(service, settings, source, chapter: 2, level: 1);

        SaveBackupStatus snapshot = service.Snapshot(true, 2);
        Assert.Equal(2, snapshot.BackupCount);
        DirectoryInfo[] backups = new DirectoryInfo(snapshot.BackupRoot).EnumerateDirectories()
            .Where(directory => !directory.Name.StartsWith(".pending-", StringComparison.Ordinal))
            .OrderBy(directory => directory.Name, StringComparer.Ordinal)
            .ToArray();
        Assert.DoesNotContain(backups, directory => directory.Name.StartsWith("第01章-第002关-", StringComparison.Ordinal));
        Assert.Contains(backups, directory => directory.Name.StartsWith("第01章-第003关-", StringComparison.Ordinal));
        DirectoryInfo latest = Assert.Single(backups, directory => directory.Name.StartsWith("第02章-第001关-", StringComparison.Ordinal));
        Assert.Equal("three", File.ReadAllText(Path.Combine(latest.FullName, "progress.json")));
    }

    [Fact]
    public void ListBackups_OrdersByActualTime_NotByChapterName()
    {
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        string backupRoot = service.EnsureBackupRoot(_root);
        string olderChapter = Path.Combine(backupRoot, "第04章-第034关-20261120-150244");
        string newerChapter = Path.Combine(backupRoot, "第03章-第001关-20261120-170720");
        Directory.CreateDirectory(olderChapter);
        Directory.CreateDirectory(newerChapter);
        File.WriteAllText(Path.Combine(olderChapter, "Game"), "old");
        File.WriteAllText(Path.Combine(newerChapter, "Game"), "new");

        IReadOnlyList<SaveBackupEntry> backups = service.ListBackups(_root);

        Assert.Equal("第03章-第001关-20261120-170720", backups[0].Id);
        Assert.True(backups[0].IsLatest, "最新一条必须按时间判定，而不是按章节名排序后的第一条。");
        Assert.Equal("第04章-第034关-20261120-150244", backups[1].Id);
        Assert.False(backups[1].IsLatest);
    }

    [Fact]
    public async Task IsolatedQaStatus_DoesNotBackUpTestProfile()
    {
        string source = Path.Combine(_root, "qa-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "qa");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };
        AutoPlayerStatus status = Status(source, 1, 1);
        status.ActivationMode = AutoPlayerActivationMode.IsolatedQa;

        Assert.Null(await service.ObserveAsync(status, settings, _root, CancellationToken.None));
        Assert.Equal(0, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_MetadataOnlyChanges_DoNotCreateDuplicateSnapshot()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "stable");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero, contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        File.SetLastWriteTimeUtc(save, DateTime.UtcNow.AddMinutes(1));
        await Task.Delay(120);
        AutoPlayerStatus sameStep = Status(source, 1, 2);
        Assert.Null(await service.ObserveAsync(sameStep, settings, Path.GetDirectoryName(source), CancellationToken.None));

        Assert.Equal(1, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_ContentChange_CreatesOneAdditionalSnapshot()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero, contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        File.WriteAllText(save, "two-two");
        await Task.Delay(120);
        Assert.NotNull(await service.ObserveAsync(Status(source, 1, 2), settings, Path.GetDirectoryName(source), CancellationToken.None));

        Assert.Equal(2, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_SameLengthContentChange_StillCreatesANewSnapshot()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero, contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(save);
        File.WriteAllText(save, "two");
        File.SetLastWriteTimeUtc(save, originalWriteTime.AddSeconds(1));
        await Task.Delay(120);
        Assert.NotNull(await service.ObserveAsync(Status(source, 1, 2), settings, Path.GetDirectoryName(source), CancellationToken.None));

        Assert.Equal(2, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_DefaultProbeInterval_DoesNotReprobeImmediately()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        File.WriteAllText(save, "two-two");
        await Task.Delay(250);

        Assert.Null(await service.ObserveAsync(Status(source, 1, 2), settings, Path.GetDirectoryName(source), CancellationToken.None));
        Assert.Equal(1, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_UnchangedMetadataContentChange_IsNotDetectedWhileHashCacheIsFresh()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(
            Path.Combine(_root, "backups"),
            TimeSpan.Zero,
            fingerprintCacheLifetime: TimeSpan.FromSeconds(5),
            contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(save);
        File.WriteAllText(save, "two");
        File.SetLastWriteTimeUtc(save, originalWriteTime);
        await Task.Delay(150);

        Assert.Null(await service.ObserveAsync(Status(source, 1, 2), settings, Path.GetDirectoryName(source), CancellationToken.None));
        Assert.Equal("two", File.ReadAllText(save));
        Assert.Equal(1, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task SameStep_UnchangedMetadataContentChange_IsDetectedAfterHashCacheExpires()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(
            Path.Combine(_root, "backups"),
            TimeSpan.Zero,
            fingerprintCacheLifetime: TimeSpan.FromMilliseconds(250),
            contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(save);
        File.WriteAllText(save, "two");
        File.SetLastWriteTimeUtc(save, originalWriteTime);
        await Task.Delay(500);

        Assert.NotNull(await service.ObserveAsync(Status(source, 1, 2), settings, Path.GetDirectoryName(source), CancellationToken.None));
        Assert.Equal(2, service.Snapshot(true, 10).BackupCount);
        SaveBackupEntry latest = service.ListBackups(_root)[0];
        Assert.Equal("two", File.ReadAllText(Path.Combine(service.EnsureBackupRoot(_root), latest.Id, "progress.json")));
    }

    [Fact]
    public async Task StepChange_ForcesFreshFingerprintWithoutCreatingADuplicateLater()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string save = Path.Combine(source, "progress.json");
        File.WriteAllText(save, "one");
        SaveBackupService service = new(
            Path.Combine(_root, "backups"),
            TimeSpan.Zero,
            fingerprintCacheLifetime: TimeSpan.FromMilliseconds(200),
            contentProbeInterval: TimeSpan.FromMilliseconds(50));
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(save);
        File.WriteAllText(save, "two");
        File.SetLastWriteTimeUtc(save, originalWriteTime);
        await ObserveStep(service, settings, source, chapter: 1, level: 3);
        Assert.Equal(2, service.Snapshot(true, 10).BackupCount);

        await Task.Delay(350);
        Assert.Null(await service.ObserveAsync(Status(source, 1, 3), settings, Path.GetDirectoryName(source), CancellationToken.None));
        Assert.Equal(2, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task ListBackups_ReturnsEveryManagedSnapshotNewestFirst()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        File.WriteAllText(Path.Combine(source, "progress.json"), "second-save");
        await ObserveStep(service, settings, source, chapter: 2, level: 4);

        IReadOnlyList<SaveBackupEntry> backups = service.ListBackups(_root);

        Assert.Equal(2, backups.Count);
        Assert.Equal((2, 4), (backups[0].Chapter, backups[0].Level));
        Assert.Equal((1, 2), (backups[1].Chapter, backups[1].Level));
        Assert.All(backups, backup => Assert.True(backup.FileCount > 0));
    }

    [Fact]
    public async Task Restore_ReplacesThePlayerSaveAndRemovesFilesNotInTheSnapshot()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string progress = Path.Combine(source, "progress.json");
        File.WriteAllText(progress, "saved-state");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };
        await ObserveStep(service, settings, source, chapter: 3, level: 7);
        SaveBackupEntry backup = Assert.Single(service.ListBackups(_root));

        File.WriteAllText(progress, "current-state");
        File.WriteAllText(Path.Combine(source, "not-in-backup.json"), "remove-me");
        SaveRestorePlan plan = service.CreateRestorePlan(_root, backup.Id, source);
        SaveRestoreResult result = await service.RestoreAsync(plan, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("saved-state", File.ReadAllText(progress));
        Assert.False(File.Exists(Path.Combine(source, "not-in-backup.json")));
        Assert.Empty(Directory.GetDirectories(_root, ".game-save.restore-*", SearchOption.TopDirectoryOnly));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "backups"), ".restore-journal-*.json", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void InterruptedRestore_TargetMissing_RestoresRollbackAndRemovesStagingOnStartup()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        string transactionId = new('a', 32);
        string staging = RestoreSiblingPath(target, "stage", transactionId);
        string rollback = RestoreSiblingPath(target, "rollback", transactionId);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "progress.json"), "new-save");
        Directory.CreateDirectory(rollback);
        File.WriteAllText(Path.Combine(rollback, "progress.json"), "original-save");
        WriteRestoreJournalFile(baseRoot, target, transactionId);

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.True(Directory.Exists(target));
        Assert.Equal("original-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.False(Directory.Exists(staging));
        Assert.False(Directory.Exists(rollback));
        Assert.False(File.Exists(RestoreJournalPath(baseRoot, target)));
        Assert.Contains("自动恢复", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void InterruptedRestore_TargetPresentWithRollback_KeepsNewSaveAndRemovesRollbackOnStartup()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        string transactionId = new('b', 32);
        string rollback = RestoreSiblingPath(target, "rollback", transactionId);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "progress.json"), "new-save");
        Directory.CreateDirectory(rollback);
        File.WriteAllText(Path.Combine(rollback, "progress.json"), "original-save");
        WriteRestoreJournalFile(baseRoot, target, transactionId);

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.Equal("new-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.False(Directory.Exists(rollback));
        Assert.False(File.Exists(RestoreJournalPath(baseRoot, target)));
        Assert.Contains("自动恢复", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void InterruptedRestore_TargetPresentWithoutRollback_RemovesStaleStagingOnStartup()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        string transactionId = new('c', 32);
        string staging = RestoreSiblingPath(target, "stage", transactionId);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "progress.json"), "current-save");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "progress.json"), "partial-copy");
        WriteRestoreJournalFile(baseRoot, target, transactionId);

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.Equal("current-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.False(Directory.Exists(staging));
        Assert.False(File.Exists(RestoreJournalPath(baseRoot, target)));
        Assert.Contains("自动恢复", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void InterruptedRestore_TargetAndRollbackMissing_PromotesStagingOnStartup()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        string transactionId = new('d', 32);
        string staging = RestoreSiblingPath(target, "stage", transactionId);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "progress.json"), "new-save");
        WriteRestoreJournalFile(baseRoot, target, transactionId);

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.True(Directory.Exists(target));
        Assert.Equal("new-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.False(Directory.Exists(staging));
        Assert.False(File.Exists(RestoreJournalPath(baseRoot, target)));
        Assert.Contains("自动恢复", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptRestoreJournal_DoesNotBlockStartupAndIsPreserved()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(baseRoot);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "progress.json"), "current-save");
        string journalPath = RestoreJournalPath(baseRoot, target);
        File.WriteAllText(journalPath, "{ not valid json");

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.True(File.Exists(journalPath));
        Assert.Equal("current-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.Contains("保留现场", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreJournal_OutsideTransactionScope_IsRejectedWithoutTouchingDirectories()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string target = Path.Combine(_root, "game-save");
        string transactionId = new('e', 32);
        string decoy = Path.Combine(_root, "decoy-save");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "progress.json"), "current-save");
        Directory.CreateDirectory(decoy);
        File.WriteAllText(Path.Combine(decoy, "progress.json"), "decoy-save");
        WriteRestoreJournalFile(baseRoot, target, transactionId, staging: decoy);

        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        Assert.True(Directory.Exists(decoy));
        Assert.Equal("decoy-save", File.ReadAllText(Path.Combine(decoy, "progress.json")));
        Assert.Equal("current-save", File.ReadAllText(Path.Combine(target, "progress.json")));
        Assert.True(File.Exists(RestoreJournalPath(baseRoot, target)));
        Assert.Contains("保留现场", service.Snapshot(true, 10).LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_RefusesToRunWhileAnUnfinishedRestoreJournalExists()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string progress = Path.Combine(source, "progress.json");
        File.WriteAllText(progress, "saved-state");
        string baseRoot = Path.Combine(_root, "backups");
        SaveBackupService service = new(baseRoot, TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };
        await ObserveStep(service, settings, source, chapter: 1, level: 1);
        SaveBackupEntry backup = Assert.Single(service.ListBackups(_root));
        File.WriteAllText(progress, "current-state");
        File.WriteAllText(RestoreJournalPath(baseRoot, source), "{}");
        SaveRestorePlan plan = service.CreateRestorePlan(_root, backup.Id, source);

        IOException error = await Assert.ThrowsAsync<IOException>(() => service.RestoreAsync(plan, CancellationToken.None));

        Assert.Contains("恢复记录", error.Message, StringComparison.Ordinal);
        Assert.Equal("current-state", File.ReadAllText(progress));
        Assert.Empty(Directory.GetDirectories(_root, ".game-save.restore-*", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task Restore_LeavesTargetUntouched_WhenTheJournalCannotBeWritten()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        string progress = Path.Combine(source, "progress.json");
        File.WriteAllText(progress, "saved-state");
        string baseRoot = Path.Combine(_root, "backups");
        SaveBackupService service = new(baseRoot, TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };
        await ObserveStep(service, settings, source, chapter: 1, level: 1);
        SaveBackupEntry backup = Assert.Single(service.ListBackups(_root));
        File.WriteAllText(progress, "current-state");
        string journalPath = RestoreJournalPath(baseRoot, source);
        Directory.CreateDirectory(journalPath);
        SaveRestorePlan plan = service.CreateRestorePlan(_root, backup.Id, source);

        IOException error = await Assert.ThrowsAsync<IOException>(() => service.RestoreAsync(plan, CancellationToken.None));

        Assert.Contains("未被替换", error.Message, StringComparison.Ordinal);
        Assert.Equal("current-state", File.ReadAllText(progress));
        Assert.True(Directory.Exists(journalPath));
        Assert.Empty(Directory.GetDirectories(_root, ".game-save.restore-*", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void RestorePlan_RejectsPathsThatAreNotManagedBackupIds()
    {
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            service.CreateRestorePlan(_root, "..\\other-save", Path.Combine(_root, "game-save")));

        Assert.Contains("不属于", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StarBackup_SurvivesAutomaticRetentionAndKeepsTheName()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 1 };
        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        SaveBackupEntry first = Assert.Single(service.ListBackups(_root));

        StarredSaveEntry starred = service.StarBackup(_root, first.Id, "第一章留档");
        Assert.Equal("第一章留档", starred.Name);
        Assert.True(Directory.Exists(Path.Combine(service.EnsureStarredRoot(), starred.Id)));

        File.WriteAllText(Path.Combine(source, "progress.json"), "two");
        await ObserveStep(service, settings, source, chapter: 1, level: 3);
        File.WriteAllText(Path.Combine(source, "progress.json"), "three");
        await ObserveStep(service, settings, source, chapter: 2, level: 1);

        Assert.Single(service.ListBackups(_root));
        StarredSaveEntry surviving = Assert.Single(service.ListStarredSaves());
        Assert.Equal("第一章留档", surviving.Name);
        Assert.Equal((1, 2), (surviving.Chapter, surviving.Level));
        Assert.Equal("one", File.ReadAllText(Path.Combine(service.EnsureStarredRoot(), surviving.Id, "progress.json")));
    }

    [Fact]
    public async Task StarActiveSave_CapturesCurrentSave_AndRestoresIt()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "manual-star");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);

        StarredSaveEntry starred = service.StarActiveSave(_root, "  精英关前  ", source, 3, 7);

        Assert.Equal("精英关前", starred.Name);
        Assert.Equal((3, 7), (starred.Chapter, starred.Level));
        Assert.Equal(1, starred.FileCount);
        File.WriteAllText(Path.Combine(source, "progress.json"), "changed");
        SaveRestorePlan plan = service.CreateStarredRestorePlan(_root, starred.Id, source);
        SaveRestoreResult result = await service.RestoreAsync(plan, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal("manual-star", File.ReadAllText(Path.Combine(source, "progress.json")));
    }

    [Fact]
    public void RenameStarred_AndDeleteStarred_UpdateTheListing()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "x");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        StarredSaveEntry starred = service.StarActiveSave(_root, "旧名字", source, 0, 0);

        StarredSaveEntry renamed = service.RenameStarred(starred.Id, "  新名字  ");

        Assert.Equal("新名字", renamed.Name);
        Assert.Equal("新名字", Assert.Single(service.ListStarredSaves()).Name);

        Assert.True(service.DeleteStarred(starred.Id));
        Assert.Empty(service.ListStarredSaves());
    }

    [Fact]
    public void StarredCommands_RejectInvalidIds()
    {
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);

        Assert.Throws<InvalidOperationException>(() => service.DeleteStarred("..\\escape"));
        Assert.Throws<InvalidOperationException>(() => service.RenameStarred("not-a-valid-id", "name"));
    }

    [Fact]
    public async Task StarredSaves_AreSharedAcrossGameRoots()
    {
        string firstGame = Path.Combine(_root, "game-a");
        string secondGame = Path.Combine(_root, "game-b");
        Directory.CreateDirectory(firstGame);
        Directory.CreateDirectory(secondGame);
        File.WriteAllText(Path.Combine(firstGame, "progress.json"), "first");
        File.WriteAllText(Path.Combine(secondGame, "progress.json"), "second");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);

        StarredSaveEntry first = service.StarActiveSave(firstGame, "A 版本", firstGame, 1, 1);
        StarredSaveEntry second = service.StarActiveSave(secondGame, "B 版本", secondGame, 2, 2);

        Assert.NotEqual(service.EnsureBackupRoot(firstGame), service.EnsureBackupRoot(secondGame));
        Assert.Equal(2, service.ListStarredSaves().Count);
        Assert.True(Directory.Exists(Path.Combine(service.EnsureStarredRoot(), first.Id)));
        Assert.True(Directory.Exists(Path.Combine(service.EnsureStarredRoot(), second.Id)));

        SaveRestorePlan plan = service.CreateStarredRestorePlan(firstGame, second.Id, firstGame);
        SaveRestoreResult result = await service.RestoreAsync(plan, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("second", File.ReadAllText(Path.Combine(firstGame, "progress.json")));
    }

    [Fact]
    public void LegacyPerGameStarredSaves_AreMigratedIntoTheSharedRoot()
    {
        string baseRoot = Path.Combine(_root, "backups");
        string gameRoot = Path.Combine(_root, "game-a");
        Directory.CreateDirectory(gameRoot);
        string scope = Protocol.HashGameRoot(gameRoot).Substring(0, 16);
        string legacyRoot = Path.Combine(baseRoot, scope, "starred");
        string id = new('a', 32);
        Directory.CreateDirectory(Path.Combine(legacyRoot, id));
        File.WriteAllText(Path.Combine(legacyRoot, id, "progress.json"), "legacy");
        File.WriteAllText(
            Path.Combine(legacyRoot, id, ".starred-save.json"),
            "{\"Name\":\"旧星标\",\"Chapter\":3,\"Level\":5,\"CreatedAtUtc\":\"2026-01-01T00:00:00Z\",\"SourceBackupId\":\"\"}");
        SaveBackupService service = new(baseRoot, TimeSpan.Zero);

        StarredSaveEntry migrated = Assert.Single(service.ListStarredSaves());

        Assert.Equal("旧星标", migrated.Name);
        Assert.Equal((3, 5), (migrated.Chapter, migrated.Level));
        Assert.True(Directory.Exists(Path.Combine(service.EnsureStarredRoot(), id)));
        Assert.False(Directory.Exists(legacyRoot));
        Assert.Equal("legacy", File.ReadAllText(Path.Combine(service.EnsureStarredRoot(), id, "progress.json")));
    }

    [Fact]
    public async Task ResidentPlayer_WaitsForTheResolvedSaveRootBeforeBackingUp()
    {
        string source = Path.Combine(_root, "game-save");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "progress.json"), "one");
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 10 };

        AutoPlayerStatus unresolved = Status(source, 1, 2);
        unresolved.ActiveSaveRoot = string.Empty;
        Assert.Null(await service.ObserveAsync(unresolved, settings, Path.GetDirectoryName(source), CancellationToken.None));
        Assert.Equal(0, service.Snapshot(true, 10).BackupCount);

        await ObserveStep(service, settings, source, chapter: 1, level: 2);
        Assert.Equal(1, service.Snapshot(true, 10).BackupCount);
    }

    [Fact]
    public async Task Observe_AppliesRetentionOnFirstPoll_ButThrottlesSubsequentPolls()
    {
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        string backupRoot = service.EnsureBackupRoot(_root);
        for (int index = 1; index <= 3; index++)
        {
            string directory = Path.Combine(backupRoot, $"第01章-第{index:D3}关-20261120-1500{index:D2}");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "progress.json"), index.ToString());
        }
        ManagerSettings settings = new() { AutomaticSaveBackupEnabled = true, MaximumSaveBackups = 2 };

        Assert.Null(await service.ObserveAsync(null, settings, _root, CancellationToken.None));
        Assert.Equal(2, Directory.GetDirectories(backupRoot).Length);

        string extra = Path.Combine(backupRoot, "第01章-第004关-20261120-150004");
        Directory.CreateDirectory(extra);
        Assert.Null(await service.ObserveAsync(null, settings, _root, CancellationToken.None));
        Assert.True(Directory.Exists(extra), "后续轮询不应每次都重扫备份目录并执行保留策略。");
    }

    [Fact]
    public void EnsureBackupRoot_DoesNotRescanCountOnEveryCall_ButListBackupsRefreshesIt()
    {
        SaveBackupService service = new(Path.Combine(_root, "backups"), TimeSpan.Zero);
        string backupRoot = service.EnsureBackupRoot(_root);
        Assert.Equal(0, service.Snapshot(true, 10).BackupCount);

        string added = Path.Combine(backupRoot, "第01章-第002关-20261120-150000");
        Directory.CreateDirectory(added);
        File.WriteAllText(Path.Combine(added, "progress.json"), "backup");

        service.EnsureBackupRoot(_root);
        Assert.Equal(0, service.Snapshot(true, 10).BackupCount);
        Assert.Single(service.ListBackups(_root));
        Assert.Equal(1, service.Snapshot(true, 10).BackupCount);
    }

    private static string RestoreSiblingPath(string target, string kind, string transactionId) =>
        Path.Combine(
            Path.GetDirectoryName(target)!,
            $".{Path.GetFileName(target)}.restore-{kind}-{transactionId}");

    private static string RestoreJournalPath(string baseRoot, string target) =>
        Path.Combine(
            baseRoot,
            ".restore-journal-" + Protocol.HashGameRoot(target).Substring(0, 16) + ".json");

    private static void WriteRestoreJournalFile(
        string baseRoot,
        string target,
        string transactionId,
        string? staging = null,
        string? rollback = null)
    {
        Directory.CreateDirectory(baseRoot);
        string json = JsonConvert.SerializeObject(new
        {
            Version = 1,
            BackupId = "第01章-第002关-20261120-150244",
            TransactionId = transactionId,
            TargetDirectory = target,
            StagingDirectory = staging ?? RestoreSiblingPath(target, "stage", transactionId),
            RollbackDirectory = rollback ?? RestoreSiblingPath(target, "rollback", transactionId),
            StartedAtUtc = DateTime.UtcNow
        });
        File.WriteAllText(RestoreJournalPath(baseRoot, target), json);
    }

    private static async Task ObserveStep(
        SaveBackupService service,
        ManagerSettings settings,
        string source,
        int chapter,
        int level)
    {
        AutoPlayerStatus status = Status(source, chapter, level);
        Assert.Null(await service.ObserveAsync(status, settings, Path.GetDirectoryName(source), CancellationToken.None));
        await service.ObserveAsync(status, settings, Path.GetDirectoryName(source), CancellationToken.None);
    }

    private static AutoPlayerStatus Status(string source, int chapter, int level) => new()
    {
        ActivationMode = AutoPlayerActivationMode.ResidentPlayer,
        ActiveSaveRoot = source,
        CurrentMapStage = chapter - 1,
        CurrentMapLayer = level
    };

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
