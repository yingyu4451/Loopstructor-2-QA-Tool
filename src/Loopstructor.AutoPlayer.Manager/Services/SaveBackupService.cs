using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Manager.Models;
using Newtonsoft.Json;

namespace Loopstructor.AutoPlayer.Manager.Services;

public sealed class SaveBackupService
{
    private static readonly Regex ManagedBackupName = new(
        @"^第\d{2,}章-第\d{3,}关-\d{8}-\d{6}(?:-\d{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ManagedBackupParts = new(
        @"^第(?<chapter>\d{2,})章-第(?<level>\d{3,})关-(?<date>\d{8})-(?<time>\d{6})(?:-\d{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex StarredIdName = new(
        @"^[0-9a-f]{32}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex GameScopeName = new(
        @"^[0-9a-f]{16}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly TimeSpan DefaultSettleDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultFingerprintCacheLifetime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultContentProbeInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetentionCheckInterval = TimeSpan.FromSeconds(30);
    private const string SourceMetadataName = ".save-backup-source.json";
    private const string StarredDirectoryName = "starred";
    private const string StarredMetadataName = ".starred-save.json";
    private const string RestoreJournalPrefix = ".restore-journal-";
    private const int RestoreJournalVersion = 1;
    private const int MaximumStarredNameLength = 40;
    private const int MaximumFileCount = 5_000;
    private const long MaximumTotalBytes = 2L * 1024 * 1024 * 1024;

    private readonly string _baseRoot;
    private readonly TimeSpan _settleDelay;
    private readonly TimeSpan _fingerprintCacheLifetime;
    private readonly TimeSpan _contentProbeInterval;
    private readonly Dictionary<string, CachedFileHash> _fileHashCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _fingerprintCacheLock = new();
    private string _backupRoot = string.Empty;
    private string _observedStep = string.Empty;
    private string _lastObservedFingerprint = string.Empty;
    private string _pendingStep = string.Empty;
    private string _pendingSource = string.Empty;
    private DateTime _pendingDueUtc;
    private DateTime _nextContentProbeUtc;
    private DateTime _nextRetentionCheckUtc = DateTime.MinValue;
    private string _latestBackup = string.Empty;
    private string _lastMessage = "尚未创建自动备份。";
    private DateTime? _lastBackupUtc;
    private bool _busy;
    private bool _forceNextFingerprint;
    private int _backupCount;
    private string _activeSaveRoot = string.Empty;

    public SaveBackupService(
        string baseRoot,
        TimeSpan? settleDelay = null,
        TimeSpan? fingerprintCacheLifetime = null,
        TimeSpan? contentProbeInterval = null)
    {
        _baseRoot = Path.GetFullPath(baseRoot ?? throw new ArgumentNullException(nameof(baseRoot)));
        _settleDelay = settleDelay ?? DefaultSettleDelay;
        _fingerprintCacheLifetime = fingerprintCacheLifetime ?? DefaultFingerprintCacheLifetime;
        _contentProbeInterval = contentProbeInterval ?? DefaultContentProbeInterval;
        RecoverInterruptedRestores();
    }

    public SaveBackupStatus Snapshot(bool enabled, int maximumBackups) => new()
    {
        Enabled = enabled,
        MaximumBackups = Math.Clamp(maximumBackups, 1, 100),
        BackupCount = _backupCount,
        BackupRoot = _backupRoot,
        LatestBackup = _latestBackup,
        LastMessage = _lastMessage,
        LastBackupUtc = _lastBackupUtc,
        Pending = !string.IsNullOrEmpty(_pendingStep),
        Busy = _busy
    };

    public string EnsureBackupRoot(string? gameRoot)
    {
        string scope = string.IsNullOrWhiteSpace(gameRoot)
            ? string.Empty
            : Protocol.HashGameRoot(gameRoot).Substring(0, 16);
        string backupRoot = string.IsNullOrEmpty(scope) ? _baseRoot : Path.Combine(_baseRoot, scope);
        bool rootChanged = !string.Equals(_backupRoot, backupRoot, StringComparison.OrdinalIgnoreCase);
        if (rootChanged)
        {
            _backupRoot = backupRoot;
            _latestBackup = string.Empty;
            _backupCount = 0;
        }
        if (rootChanged || !Directory.Exists(_backupRoot)) Directory.CreateDirectory(_backupRoot);
        // Recounting here used to enumerate the whole backup directory on every ~850ms Host poll.
        // Only refresh when the active backup root changes; explicit list/retention operations refresh too.
        if (rootChanged) RefreshCount();
        return _backupRoot;
    }

    public IReadOnlyList<SaveBackupEntry> ListBackups(string? gameRoot, CancellationToken cancellationToken = default)
    {
        string backupRoot = EnsureBackupRoot(gameRoot);
        DirectoryInfo root = new(backupRoot);
        if (!root.Exists)
        {
            _backupCount = 0;
            return Array.Empty<SaveBackupEntry>();
        }

        List<SaveBackupEntry> entries = new();
        foreach (DirectoryInfo directory in EnumerateManagedBackups(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<SourceFile> files = CaptureSourceFiles(directory.FullName, cancellationToken);
            Match match = ManagedBackupParts.Match(directory.Name);
            DateTime created = ParseCreatedAt(match, directory.CreationTime);
            entries.Add(new SaveBackupEntry
            {
                Id = directory.Name,
                Chapter = ParsePart(match, "chapter"),
                Level = ParsePart(match, "level"),
                CreatedAt = created,
                FileCount = files.Count,
                TotalBytes = files.Sum(file => file.Length)
            });
        }

        // 目录名按“第X章-第Y关”排序会把新章节排到旧章节前面：第04章的旧档会盖住
        // 第03章刚生成的新档，界面看起来像“没有新备份”。列表必须按实际时间倒序。
        List<SaveBackupEntry> ordered = entries
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
        for (int index = 0; index < ordered.Count; index++) ordered[index].IsLatest = index == 0;
        _backupCount = ordered.Count;
        _latestBackup = ordered.Count > 0 ? Path.Combine(backupRoot, ordered[0].Id) : string.Empty;
        return ordered;
    }

    public SaveRestorePlan CreateRestorePlan(string? gameRoot, string backupId, string? activeSaveRoot)
    {
        string backupRoot = EnsureBackupRoot(gameRoot);
        string normalizedId = NormalizeBackupId(backupId);
        string backupDirectory = ResolveManagedBackupDirectory(backupRoot, normalizedId);
        string target = ResolveActiveSaveRoot(backupRoot, activeSaveRoot);
        ValidateRestoreTarget(target, backupRoot);
        IReadOnlyList<SourceFile> files = CaptureSourceFiles(backupDirectory, CancellationToken.None);
        if (files.Count == 0) throw new InvalidOperationException("所选备份为空，不能用于读档。");
        return new SaveRestorePlan(normalizedId, backupDirectory, target);
    }

    /// <summary>
    /// 星标存档统一存放在数据根目录下，与具体游戏版本/安装目录无关，所有版本共用。
    /// </summary>
    public string EnsureStarredRoot()
    {
        string path = Path.Combine(_baseRoot, StarredDirectoryName);
        Directory.CreateDirectory(path);
        MigrateLegacyStarredDirectories(path);
        return path;
    }

    /// <summary>
    /// 0.6.93 及更早版本把星标存在各游戏版本自己的备份目录里，这里把它们迁移到共用目录。
    /// </summary>
    private void MigrateLegacyStarredDirectories(string starredRoot)
    {
        try
        {
            if (!Directory.Exists(_baseRoot)) return;
            foreach (string scopeDirectory in Directory.EnumerateDirectories(_baseRoot))
            {
                DirectoryInfo scope = new(scopeDirectory);
                if (!GameScopeName.IsMatch(scope.Name)) continue;
                string legacyRoot = Path.Combine(scopeDirectory, StarredDirectoryName);
                if (!Directory.Exists(legacyRoot)) continue;
                foreach (string legacyEntry in Directory.EnumerateDirectories(legacyRoot))
                {
                    string id = Path.GetFileName(legacyEntry);
                    if (!StarredIdName.IsMatch(id)) continue;
                    string destination = Path.Combine(starredRoot, id);
                    if (Directory.Exists(destination)) continue;
                    try
                    {
                        Directory.Move(legacyEntry, destination);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }

                try
                {
                    if (!Directory.EnumerateFileSystemEntries(legacyRoot).Any()) Directory.Delete(legacyRoot);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public IReadOnlyList<StarredSaveEntry> ListStarredSaves(CancellationToken cancellationToken = default)
    {
        string root = EnsureStarredRoot();
        List<StarredSaveEntry> entries = new();
        foreach (DirectoryInfo directory in new DirectoryInfo(root).EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (!StarredIdName.IsMatch(directory.Name)) continue;
            entries.Add(BuildStarredEntry(directory, cancellationToken));
        }
        return entries
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public StarredSaveEntry StarBackup(string? gameRoot, string backupId, string? name, CancellationToken cancellationToken = default)
    {
        string backupRoot = EnsureBackupRoot(gameRoot);
        string normalizedId = NormalizeBackupId(backupId);
        string source = ResolveManagedBackupDirectory(backupRoot, normalizedId);
        Match match = ManagedBackupParts.Match(normalizedId);
        return CreateStarredCopy(
            source,
            normalizedId,
            ParsePart(match, "chapter"),
            ParsePart(match, "level"),
            name,
            cancellationToken);
    }

    public StarredSaveEntry StarActiveSave(
        string? gameRoot,
        string? name,
        string? activeSaveRoot,
        int chapter,
        int level,
        CancellationToken cancellationToken = default)
    {
        string backupRoot = EnsureBackupRoot(gameRoot);
        string source = ResolveActiveSaveRoot(backupRoot, activeSaveRoot);
        if (!Directory.Exists(source))
            throw new InvalidOperationException("当前玩家存档目录不存在，无法创建星标存档。");
        if (PathsOverlap(source, backupRoot))
            throw new InvalidOperationException("当前玩家存档目录与备份目录重叠，不能创建星标存档。");
        return CreateStarredCopy(source, string.Empty, chapter, level, name, cancellationToken);
    }

    public StarredSaveEntry RenameStarred(string starredId, string? name)
    {
        string starredRoot = EnsureStarredRoot();
        string directory = ResolveStarredDirectory(starredRoot, starredId);
        StarredSaveMetadata metadata = LoadStarredMetadata(directory);
        metadata.Name = NormalizeStarredName(name, metadata.Chapter, metadata.Level, metadata.CreatedAtUtc);
        SaveStarredMetadata(directory, metadata);
        return BuildStarredEntry(new DirectoryInfo(directory), CancellationToken.None);
    }

    public bool DeleteStarred(string starredId)
    {
        string starredRoot = EnsureStarredRoot();
        string directory = ResolveStarredDirectory(starredRoot, starredId);
        Directory.Delete(directory, true);
        return true;
    }

    public SaveRestorePlan CreateStarredRestorePlan(string? gameRoot, string starredId, string? activeSaveRoot)
    {
        string backupRoot = EnsureBackupRoot(gameRoot);
        string directory = ResolveStarredDirectory(EnsureStarredRoot(), starredId);
        StarredSaveMetadata metadata = LoadStarredMetadata(directory);
        IReadOnlyList<SourceFile> files = CaptureSourceFiles(directory, CancellationToken.None);
        if (files.Count == 0) throw new InvalidOperationException("星标存档为空，不能用于读档。");
        string target = ResolveActiveSaveRoot(backupRoot, activeSaveRoot);
        ValidateRestoreTarget(target, backupRoot);
        string label = string.IsNullOrWhiteSpace(metadata.Name) ? "星标存档" : metadata.Name;
        return new SaveRestorePlan(label, directory, target);
    }

    public async Task<SaveRestoreResult> RestoreAsync(SaveRestorePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_busy) throw new InvalidOperationException("存档服务正在执行另一项操作，请稍后重试。");
        _busy = true;
        _lastMessage = $"正在恢复 {plan.BackupId}。";
        try
        {
            SaveRestoreResult result = await Task.Run(
                () => RestoreTransactional(plan, cancellationToken),
                cancellationToken);
            _observedStep = string.Empty;
            _lastObservedFingerprint = string.Empty;
            _pendingStep = string.Empty;
            _nextContentProbeUtc = DateTime.UtcNow + _contentProbeInterval;
            _lastMessage = result.Message;
            return result;
        }
        finally
        {
            // The active save was replaced (or rolled back), so any cached file hashes for it are stale.
            lock (_fingerprintCacheLock) _fileHashCache.Clear();
            _forceNextFingerprint = true;
            _busy = false;
        }
    }

    public async Task<string?> ObserveAsync(
        AutoPlayerStatus? status,
        ManagerSettings settings,
        string? gameRoot,
        CancellationToken cancellationToken)
    {
        int maximumBackups = Math.Clamp(settings.MaximumSaveBackups, 1, 100);
        if (!settings.AutomaticSaveBackupEnabled)
        {
            _pendingStep = string.Empty;
            _lastMessage = "自动备份已关闭。";
            return null;
        }

        string backupRoot = EnsureBackupRoot(gameRoot);
        // Retention used to enumerate and prune the backup directory on every poll. It still runs on the
        // first poll and whenever a new snapshot is created, but is throttled in between.
        if (DateTime.UtcNow >= _nextRetentionCheckUtc) ApplyRetention(backupRoot, maximumBackups);
        if (status == null
            || status.ActivationMode != AutoPlayerActivationMode.ResidentPlayer
            || status.CurrentChapter <= 0
            || status.CurrentMapLayer < 0
            || string.IsNullOrWhiteSpace(status.ActiveSaveRoot))
        {
            _observedStep = string.Empty;
            _lastObservedFingerprint = string.Empty;
            _pendingStep = string.Empty;
            return null;
        }

        string source;
        try
        {
            source = Path.GetFullPath(status.ActiveSaveRoot);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            _lastMessage = "游戏返回的存档目录无效，尚未备份。";
            return null;
        }
        if (!Directory.Exists(source) || PathsOverlap(source, backupRoot))
        {
            _lastMessage = "存档目录尚未就绪或与备份目录重叠，正在等待。";
            return null;
        }
        RememberSourceRoot(backupRoot, source);

        string step = status.CurrentChapter.ToString("D2") + ":" + status.CurrentMapLayer.ToString("D3");
        if (!string.Equals(_observedStep, step, StringComparison.Ordinal))
        {
            _observedStep = step;
            _lastObservedFingerprint = string.Empty;
            _forceNextFingerprint = true;
            _pendingStep = step;
            _pendingSource = source;
            _pendingDueUtc = DateTime.UtcNow + _settleDelay;
            _nextContentProbeUtc = DateTime.MinValue;
            _lastMessage = $"检测到第 {status.CurrentChapter} 章、第 {status.CurrentMapLayer} 关，等待存档写入稳定。";
            return null;
        }
        bool periodicProbe = string.IsNullOrEmpty(_pendingStep)
                             && DateTime.UtcNow >= _nextContentProbeUtc;
        if (periodicProbe)
        {
            _pendingStep = step;
            _pendingSource = source;
            _pendingDueUtc = DateTime.UtcNow;
        }
        if (!string.Equals(_pendingStep, step, StringComparison.Ordinal) || _busy)
        {
            return null;
        }
        if (DateTime.UtcNow < _pendingDueUtc) return null;

        _busy = true;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int chapter = status.CurrentChapter;
            int level = status.CurrentMapLayer;
            string? created = await Task.Run(
                () => CreateStableSnapshot(_pendingSource, backupRoot, chapter, level, maximumBackups, cancellationToken),
                cancellationToken);
            _pendingStep = string.Empty;
            if (created == null)
            {
                _lastMessage = "这一章节步骤的存档内容没有变化，无需重复备份。";
                _nextContentProbeUtc = DateTime.UtcNow + _contentProbeInterval;
                return null;
            }

            _latestBackup = created;
            _lastBackupUtc = DateTime.UtcNow;
            _lastMessage = $"已自动备份第 {chapter} 章、第 {level} 关。";
            _nextContentProbeUtc = DateTime.UtcNow + _contentProbeInterval;
            return _lastMessage;
        }
        catch (IOException exception)
        {
            _pendingDueUtc = DateTime.UtcNow + _settleDelay;
            _lastMessage = "存档仍在写入，稍后自动重试：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            _pendingStep = string.Empty;
            _lastMessage = "没有权限读取当前存档，自动备份未完成：" + exception.Message;
            return null;
        }
        finally
        {
            _busy = false;
        }
    }

    private string? CreateStableSnapshot(
        string source,
        string backupRoot,
        int chapter,
        int level,
        int maximumBackups,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<SourceFile> before = CaptureSourceFiles(source, cancellationToken);
        if (before.Count == 0) throw new IOException("存档目录暂时为空。 ");
        bool freshProbe = _forceNextFingerprint;
        string fingerprint = Fingerprint(before, freshProbe);
        _forceNextFingerprint = false;
        if (string.Equals(_lastObservedFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)) return null;
        SaveBackupIndex index = LoadIndex(backupRoot);
        string step = chapter.ToString("D2") + ":" + level.ToString("D3");
        if (MatchesIndexSnapshot(backupRoot, index, step, fingerprint)) return null;

        // We are about to copy, so hash the source afresh: the before/after comparison below must never
        // rely on cached hashes, otherwise a change during the copy could go unnoticed.
        string freshFingerprint = freshProbe ? fingerprint : Fingerprint(before, forceRehash: true);
        if (!string.Equals(freshFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            fingerprint = freshFingerprint;
            if (string.Equals(_lastObservedFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)) return null;
            if (MatchesIndexSnapshot(backupRoot, index, step, fingerprint)) return null;
        }

        string staging = Path.Combine(backupRoot, ".pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (SourceFile file in before)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string destination = Path.Combine(staging, file.RelativePath);
                string? destinationDirectory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(destinationDirectory)) Directory.CreateDirectory(destinationDirectory);
                using FileStream input = new(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                File.SetLastWriteTimeUtc(destination, file.LastWriteTimeUtc);
            }

            IReadOnlyList<SourceFile> after = CaptureSourceFiles(source, cancellationToken);
            if (!string.Equals(fingerprint, Fingerprint(after, forceRehash: true), StringComparison.OrdinalIgnoreCase))
                throw new IOException("复制期间游戏仍在写入存档。 ");

            string prefix = $"第{chapter:D2}章-第{level:D3}关-{DateTime.Now:yyyyMMdd-HHmmss}";
            string finalName = prefix;
            for (int suffix = 1; Directory.Exists(Path.Combine(backupRoot, finalName)); suffix++)
                finalName = prefix + "-" + suffix.ToString("D2");
            string finalPath = Path.Combine(backupRoot, finalName);
            Directory.Move(staging, finalPath);
            staging = string.Empty;

            SaveIndex(backupRoot, new SaveBackupIndex
            {
                Step = step,
                Fingerprint = fingerprint,
                DirectoryName = finalName
            });
            _lastObservedFingerprint = fingerprint;
            ApplyRetention(backupRoot, maximumBackups);
            return finalPath;
        }
        finally
        {
            if (!string.IsNullOrEmpty(staging) && Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    private bool MatchesIndexSnapshot(string backupRoot, SaveBackupIndex index, string step, string fingerprint)
    {
        if (string.Equals(index.Step, step, StringComparison.Ordinal)
            && string.Equals(index.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(index.DirectoryName)
            && Directory.Exists(Path.Combine(backupRoot, index.DirectoryName)))
        {
            _lastObservedFingerprint = fingerprint;
            _latestBackup = Path.Combine(backupRoot, index.DirectoryName);
            RefreshCount();
            return true;
        }
        return false;
    }

    private static IReadOnlyList<SourceFile> CaptureSourceFiles(string source, CancellationToken cancellationToken)
    {
        DirectoryInfo root = new(source);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("存档根目录不能是重解析点。 ");

        List<SourceFile> files = new();
        long totalBytes = 0;
        Queue<DirectoryInfo> pending = new();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DirectoryInfo directory = pending.Dequeue();
            foreach (DirectoryInfo child in directory.EnumerateDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                pending.Enqueue(child);
            }
            foreach (FileInfo file in directory.EnumerateFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                files.Add(new SourceFile(
                    file.FullName,
                    Path.GetRelativePath(source, file.FullName),
                    file.Length,
                    file.LastWriteTimeUtc));
                totalBytes += file.Length;
                if (files.Count > MaximumFileCount || totalBytes > MaximumTotalBytes)
                    throw new IOException("存档目录规模异常，已停止备份。 ");
            }
        }
        return files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private SaveRestoreResult RestoreTransactional(SaveRestorePlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = NormalizeRestorePath(plan.TargetDirectory);
        string parent = Path.GetDirectoryName(target)
                        ?? throw new IOException("无法确定玩家存档的父目录。");
        string targetName = Path.GetFileName(target);
        if (string.IsNullOrEmpty(targetName) || !Directory.Exists(target) || IsReparsePoint(target))
            throw new IOException("当前玩家存档目录不存在或不满足安全恢复条件。");
        string transactionId = Guid.NewGuid().ToString("N");
        string staging = Path.Combine(parent, $".{targetName}.restore-stage-{transactionId}");
        string rollback = Path.Combine(parent, $".{targetName}.restore-rollback-{transactionId}");
        string journalPath = RestoreJournalPath(target);
        bool journalWritten = false;
        bool targetMoved = false;
        bool restoredVerified = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(journalPath))
                throw new IOException("存在上一次未完成的读档恢复记录，已拒绝新的读档。");
            IReadOnlyList<SourceFile> sourceFiles = CaptureSourceFiles(plan.BackupDirectory, cancellationToken);
            string expectedFingerprint = ContentFingerprint(sourceFiles, cancellationToken);
            Directory.CreateDirectory(staging);
            CopyFiles(sourceFiles, staging, cancellationToken);
            IReadOnlyList<SourceFile> stagedFiles = CaptureSourceFiles(staging, cancellationToken);
            if (!string.Equals(expectedFingerprint, ContentFingerprint(stagedFiles, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new IOException("临时存档校验失败，尚未替换玩家存档。");

            // Write-ahead journal: the player save is only touched after this record is durable. If the
            // Manager is killed during the two renames or the hashing/cleanup that follows, the next
            // SaveBackupService start replays it and brings the save directory back to a consistent state.
            WriteRestoreJournal(journalPath, target, staging, rollback, plan.BackupId, transactionId);
            journalWritten = true;

            Directory.Move(target, rollback);
            targetMoved = true;
            Directory.Move(staging, target);
            IReadOnlyList<SourceFile> restoredFiles = CaptureSourceFiles(target, cancellationToken);
            if (!string.Equals(expectedFingerprint, ContentFingerprint(restoredFiles, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new IOException("恢复后的玩家存档校验失败。");
            restoredVerified = true;

            // The restored save is verified in place. Removing the obsolete rollback is best effort: if
            // it fails, the journal stays so the next startup removes the rollback while keeping target.
            try
            {
                if (Directory.Exists(rollback)) Directory.Delete(rollback, true);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
            }
            if (!Directory.Exists(rollback) && !Directory.Exists(staging) && TryDeleteRestoreJournal(journalPath))
                journalWritten = false;
            return new SaveRestoreResult(true, plan.BackupId, target, $"已恢复 {plan.BackupId}，正在重新启动游戏。 ");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (targetMoved && !restoredVerified && Directory.Exists(rollback))
            {
                try
                {
                    // Move the new save aside before restoring the original; never delete a save while
                    // the rollback directory may be the only complete copy of the previous state.
                    if (Directory.Exists(target))
                    {
                        if (Directory.Exists(staging))
                            throw new IOException("读档回滚的临时目录被占用。");
                        Directory.Move(target, staging);
                    }
                    Directory.Move(rollback, target);
                }
                catch (Exception rollbackException) when (rollbackException is IOException or UnauthorizedAccessException)
                {
                    throw new IOException(
                        "读档未完成，且自动回滚失败；已保留恢复日志，下次启动时会自动重试：" + rollbackException.Message,
                        exception);
                }
                throw new IOException("读档未完成，读档前的玩家存档已恢复：" + exception.Message, exception);
            }
            string reason = targetMoved
                ? "读档未完成："
                : "读档未完成，玩家存档未被替换：";
            throw new IOException(reason + exception.Message, exception);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    // Only a verified staging copy (journal already written) may stand in for a target
                    // that vanished externally; otherwise staging is an incomplete/obsolete copy.
                    if (!Directory.Exists(target) && !Directory.Exists(rollback) && journalWritten && HasEntries(staging))
                        Directory.Move(staging, target);
                    else
                        Directory.Delete(staging, true);
                }
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                // Cleanup failures must not hide the original restore error; startup recovery retries.
            }
            try
            {
                if (!Directory.Exists(target) && Directory.Exists(rollback))
                    Directory.Move(rollback, target);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                // Startup recovery will retry from the journal.
            }
            try
            {
                if (journalWritten && File.Exists(journalPath)
                    && Directory.Exists(target) && !Directory.Exists(rollback) && !Directory.Exists(staging))
                {
                    File.Delete(journalPath);
                    journalWritten = false;
                }
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                // Startup recovery will retry from the journal.
            }
        }
    }

    private static string NormalizeRestorePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("读档路径必须是绝对路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private string RestoreJournalPath(string target) =>
        Path.Combine(_baseRoot, RestoreJournalFileName(target));

    private static string RestoreJournalFileName(string target) =>
        RestoreJournalPrefix + Protocol.HashGameRoot(target).Substring(0, 16) + ".json";

    private static void WriteRestoreJournal(
        string journalPath,
        string target,
        string staging,
        string rollback,
        string backupId,
        string transactionId)
    {
        RestoreJournal journal = new()
        {
            Version = RestoreJournalVersion,
            BackupId = backupId,
            TransactionId = transactionId,
            TargetDirectory = target,
            StagingDirectory = staging,
            RollbackDirectory = rollback,
            StartedAtUtc = DateTime.UtcNow
        };
        AtomicFile.WriteAllText(journalPath, JsonConvert.SerializeObject(journal, Formatting.Indented));
    }

    private static bool TryDeleteRestoreJournal(string journalPath)
    {
        try
        {
            if (File.Exists(journalPath)) File.Delete(journalPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Replays restore journals left behind by a Manager process that was killed mid-restore. This runs
    /// from the constructor and must never prevent the Host from starting: any problematic journal is
    /// preserved together with the on-disk state, and the failure is surfaced through the status message.
    /// </summary>
    private void RecoverInterruptedRestores()
    {
        if (!Directory.Exists(_baseRoot)) return;
        string[] journals;
        try
        {
            journals = Directory.GetFiles(_baseRoot, RestoreJournalPrefix + "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _lastMessage = "上次读档中断后的自动恢复检查失败，已保留现场：" + exception.Message;
            return;
        }
        if (journals.Length == 0) return;
        Array.Sort(journals, StringComparer.OrdinalIgnoreCase);
        int recovered = 0;
        List<string> failures = new();
        foreach (string journalPath in journals)
        {
            try
            {
                RestoreJournal journal = LoadRestoreJournal(journalPath);
                ValidateRestoreJournal(journalPath, journal);
                RecoverRestoreJournal(journalPath, journal);
                recovered++;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failures.Add($"{Path.GetFileName(journalPath)}：{exception.Message}");
            }
        }
        if (failures.Count == 0)
        {
            _lastMessage = $"已自动恢复 {recovered} 个上次中断的读档操作，存档目录已回到一致状态。";
        }
        else
        {
            string failureText = string.Join("；", failures);
            _lastMessage = recovered > 0
                ? $"已自动恢复 {recovered} 个上次中断的读档操作；另有自动恢复失败，已保留现场：{failureText}"
                : $"上次读档中断后的自动恢复失败，已保留现场：{failureText}";
        }
    }

    private static RestoreJournal LoadRestoreJournal(string journalPath)
    {
        RestoreJournal? journal = JsonConvert.DeserializeObject<RestoreJournal>(File.ReadAllText(journalPath));
        if (journal == null) throw new InvalidOperationException("恢复日志内容为空。");
        return journal;
    }

    private void ValidateRestoreJournal(string journalPath, RestoreJournal journal)
    {
        if (journal.Version != RestoreJournalVersion)
            throw new InvalidOperationException("恢复日志版本不受支持。");
        if (!IsDirectChild(_baseRoot, Path.GetFullPath(journalPath)))
            throw new InvalidOperationException("恢复日志不在数据根目录内。");
        string target = NormalizeRestorePath(journal.TargetDirectory);
        string root = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target) ?? string.Empty);
        if (string.IsNullOrEmpty(Path.GetFileName(target)) || string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("恢复日志中的存档路径无效。");
        string? parent = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            throw new InvalidOperationException("恢复日志中的存档父目录不存在。");
        if (!string.Equals(Path.GetFileName(journalPath), RestoreJournalFileName(target), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("恢复日志与目标存档不匹配。");
        if (!Guid.TryParseExact(journal.TransactionId, "N", out _))
            throw new InvalidOperationException("恢复日志中的事务标识无效。");
        string targetName = Path.GetFileName(target);
        string expectedStaging = Path.Combine(parent, $".{targetName}.restore-stage-{journal.TransactionId}");
        string expectedRollback = Path.Combine(parent, $".{targetName}.restore-rollback-{journal.TransactionId}");
        if (!SamePath(journal.StagingDirectory, expectedStaging)
            || !SamePath(journal.RollbackDirectory, expectedRollback))
            throw new InvalidOperationException("恢复日志中的临时目录不在允许范围内。");
        foreach (string candidate in new[] { target, expectedStaging, expectedRollback })
        {
            if (IsReparsePoint(candidate))
                throw new InvalidOperationException("恢复日志指向重解析点，拒绝自动恢复。");
        }
        journal.TargetDirectory = target;
        journal.StagingDirectory = expectedStaging;
        journal.RollbackDirectory = expectedRollback;
    }

    private static void RecoverRestoreJournal(string journalPath, RestoreJournal journal)
    {
        string target = journal.TargetDirectory;
        string staging = journal.StagingDirectory;
        string rollback = journal.RollbackDirectory;
        bool targetExists = Directory.Exists(target);
        bool rollbackExists = Directory.Exists(rollback);
        bool stagingExists = Directory.Exists(staging);

        if (targetExists && rollbackExists)
        {
            // Target was atomically moved into place (the new save), so the target is the intact copy and
            // the rollback is the obsolete previous save. Keep target, drop rollback and any staging.
            // Defensive exception: an empty target cannot be a completed restore, so prefer the rollback.
            if (!HasEntries(target) && HasEntries(rollback))
            {
                Directory.Delete(target, true);
                Directory.Move(rollback, target);
            }
            else
            {
                Directory.Delete(rollback, true);
            }
            if (stagingExists) Directory.Delete(staging, true);
            targetExists = Directory.Exists(target);
        }
        else if (!targetExists && rollbackExists)
        {
            // Killed after the old save was moved aside but before (or while) the new save was moved in:
            // abort the restore and put the original save back.
            Directory.Move(rollback, target);
            targetExists = true;
            if (stagingExists) Directory.Delete(staging, true);
        }
        else if (targetExists)
        {
            // Killed before target was touched (or while removing the obsolete rollback): target is intact.
            if (stagingExists) Directory.Delete(staging, true);
        }
        else if (stagingExists && HasEntries(staging))
        {
            // Both target and rollback are gone; the staged copy was verified before the journal was
            // written, so promote it instead of discarding the only remaining copy.
            Directory.Move(staging, target);
            targetExists = true;
        }

        if (!targetExists)
            throw new IOException("恢复日志对应的玩家存档目录不存在，且没有可恢复的副本。");
        if (Directory.Exists(rollback) || Directory.Exists(staging))
            throw new IOException("存档目录仍存在恢复残留，已保留恢复日志。");
        File.Delete(journalPath);
    }

    private static bool IsReparsePoint(string path) =>
        Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool HasEntries(string directory)
    {
        using IEnumerator<string> enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
        return enumerator.MoveNext();
    }

    private static void CopyFiles(IReadOnlyList<SourceFile> files, string destinationRoot, CancellationToken cancellationToken)
    {
        foreach (SourceFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.Combine(destinationRoot, file.RelativePath);
            string? directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            using FileStream input = new(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            File.SetLastWriteTimeUtc(destination, file.LastWriteTimeUtc);
        }
    }

    private static string ContentFingerprint(IReadOnlyList<SourceFile> files, CancellationToken cancellationToken)
    {
        using SHA256 treeHash = SHA256.Create();
        foreach (SourceFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] header = Encoding.UTF8.GetBytes(file.RelativePath.Replace('\\', '/') + "\0" + file.Length + "\n");
            treeHash.TransformBlock(header, 0, header.Length, null, 0);
            using FileStream stream = new(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] fileHash = SHA256.HashData(stream);
            treeHash.TransformBlock(fileHash, 0, fileHash.Length, null, 0);
        }
        treeHash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(treeHash.Hash!).ToLowerInvariant();
    }

    private string Fingerprint(IReadOnlyList<SourceFile> files, bool forceRehash = false)
    {
        // Hash the contents, not the timestamps: save files are often rewritten with the same length, and some file
        // systems preserve or defer the last-write timestamp. Metadata-only changes must not create duplicate snapshots.
        //
        // File hashes are cached by path + length + last-write time so the periodic content probe does not re-read
        // every save file on every poll. The cache entry expires after a short lifetime and callers that compare
        // before/after a copy force a fresh hash, so a same-length content change with an unchanged timestamp is
        // still detected instead of reproducing the 0.6.88 missed-change bug.
        DateTime now = DateTime.UtcNow;
        Dictionary<string, CachedFileHash> cached;
        lock (_fingerprintCacheLock)
        {
            HashSet<string> current = new(StringComparer.OrdinalIgnoreCase);
            foreach (SourceFile file in files) current.Add(file.FullPath);
            foreach (string stale in _fileHashCache.Keys.Where(key => !current.Contains(key)).ToArray())
                _fileHashCache.Remove(stale);
            cached = new Dictionary<string, CachedFileHash>(_fileHashCache, StringComparer.OrdinalIgnoreCase);
        }

        using SHA256 sha = SHA256.Create();
        foreach (SourceFile file in files)
        {
            byte[] line = Encoding.UTF8.GetBytes(file.RelativePath.Replace('\\', '/') + "\0" + file.Length + "\n");
            sha.TransformBlock(line, 0, line.Length, null, 0);
            byte[] fileHash;
            CachedFileHash? cachedEntry = null;
            bool reusable = !forceRehash
                            && cached.TryGetValue(file.FullPath, out cachedEntry)
                            && cachedEntry != null
                            && cachedEntry.Length == file.Length
                            && cachedEntry.LastWriteTimeUtc == file.LastWriteTimeUtc
                            && now - cachedEntry.ComputedAtUtc < _fingerprintCacheLifetime;
            if (reusable && cachedEntry != null)
            {
                fileHash = cachedEntry.Hash;
            }
            else
            {
                using FileStream stream = new(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fileHash = SHA256.HashData(stream);
                lock (_fingerprintCacheLock)
                {
                    _fileHashCache[file.FullPath] = new CachedFileHash(file.Length, file.LastWriteTimeUtc, now, fileHash);
                }
            }
            sha.TransformBlock(fileHash, 0, fileHash.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private void ApplyRetention(string backupRoot, int maximumBackups)
    {
        DirectoryInfo root = new(backupRoot);
        DirectoryInfo[] managed = root.Exists
            ? root.EnumerateDirectories()
                .Where(directory => ManagedBackupName.IsMatch(directory.Name)
                                    && (directory.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(directory => directory.CreationTimeUtc)
                .ThenByDescending(directory => directory.Name, StringComparer.Ordinal)
                .ToArray()
            : Array.Empty<DirectoryInfo>();
        foreach (DirectoryInfo stale in managed.Skip(Math.Clamp(maximumBackups, 1, 100)))
            stale.Delete(true);
        RefreshCount();
        _nextRetentionCheckUtc = DateTime.UtcNow + RetentionCheckInterval;
    }

    private void RefreshCount()
    {
        if (string.IsNullOrWhiteSpace(_backupRoot) || !Directory.Exists(_backupRoot))
        {
            _backupCount = 0;
            return;
        }
        DirectoryInfo[] managed = new DirectoryInfo(_backupRoot).EnumerateDirectories()
            .Where(directory => ManagedBackupName.IsMatch(directory.Name)
                                && (directory.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderByDescending(directory => directory.CreationTimeUtc)
            .ThenByDescending(directory => directory.Name, StringComparer.Ordinal)
            .ToArray();
        _backupCount = managed.Length;
        if (string.IsNullOrWhiteSpace(_latestBackup) && managed.Length > 0)
            _latestBackup = managed[0].FullName;
    }

    private static IEnumerable<DirectoryInfo> EnumerateManagedBackups(DirectoryInfo root) =>
        root.EnumerateDirectories()
            .Where(directory => ManagedBackupName.IsMatch(directory.Name)
                                && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(directory => directory.Name, StringComparer.Ordinal);

    private string ResolveActiveSaveRoot(string backupRoot, string? activeSaveRoot)
    {
        string candidate = string.IsNullOrWhiteSpace(activeSaveRoot) ? _activeSaveRoot : activeSaveRoot;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            SaveBackupSource metadata = LoadSourceMetadata(backupRoot);
            candidate = metadata.SourceRoot;
        }
        if (string.IsNullOrWhiteSpace(candidate))
            throw new InvalidOperationException("尚未读取到当前玩家存档目录。请先启动一次游戏并等待 Manager 连接。 ");
        return Path.GetFullPath(candidate);
    }

    private void RememberSourceRoot(string backupRoot, string source)
    {
        string normalized = Path.GetFullPath(source);
        if (SamePath(_activeSaveRoot, normalized)) return;
        _activeSaveRoot = normalized;
        lock (_fingerprintCacheLock) _fileHashCache.Clear();
        _forceNextFingerprint = true;
        string path = Path.Combine(backupRoot, SourceMetadataName);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonConvert.SerializeObject(new SaveBackupSource { SourceRoot = _activeSaveRoot }, Formatting.Indented));
        File.Move(temporary, path, true);
    }

    private static SaveBackupSource LoadSourceMetadata(string backupRoot)
    {
        string path = Path.Combine(backupRoot, SourceMetadataName);
        try
        {
            return File.Exists(path)
                ? JsonConvert.DeserializeObject<SaveBackupSource>(File.ReadAllText(path)) ?? new SaveBackupSource()
                : new SaveBackupSource();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SaveBackupSource();
        }
    }

    private static void ValidateRestoreTarget(string target, string backupRoot)
    {
        if (!Path.IsPathFullyQualified(target) || !Directory.Exists(target))
            throw new InvalidOperationException("当前玩家存档目录不存在，不能执行读档。");
        string trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (string.Equals(trimmed, Path.GetPathRoot(trimmed)?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || new DirectoryInfo(trimmed).Attributes.HasFlag(FileAttributes.ReparsePoint)
            || PathsOverlap(trimmed, backupRoot))
            throw new InvalidOperationException("当前玩家存档目录不满足安全恢复条件。");
    }

    private static string NormalizeBackupId(string? backupId)
    {
        string normalized = backupId?.Trim() ?? string.Empty;
        if (!ManagedBackupName.IsMatch(normalized)
            || !string.Equals(Path.GetFileName(normalized), normalized, StringComparison.Ordinal))
            throw new InvalidOperationException("所选存档不属于 AutoPlayer 管理的备份。");
        return normalized;
    }

    private static string ResolveManagedBackupDirectory(string backupRoot, string backupId)
    {
        string directory = Path.GetFullPath(Path.Combine(backupRoot, backupId));
        if (!IsDirectChild(backupRoot, directory)
            || !Directory.Exists(directory)
            || new DirectoryInfo(directory).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("所选存档不存在或目录状态不安全。");
        return directory;
    }

    private StarredSaveEntry CreateStarredCopy(
        string sourceDirectory,
        string sourceBackupId,
        int chapter,
        int level,
        string? name,
        CancellationToken cancellationToken)
    {
        string starredRoot = EnsureStarredRoot();
        IReadOnlyList<SourceFile> before = CaptureSourceFiles(sourceDirectory, cancellationToken);
        if (before.Count == 0)
            throw new IOException("存档目录为空，无法创建星标存档。");
        string staging = Path.Combine(starredRoot, ".pending-" + Guid.NewGuid().ToString("N"));
        string finalName = Guid.NewGuid().ToString("N");
        string finalPath = Path.Combine(starredRoot, finalName);
        try
        {
            Directory.CreateDirectory(staging);
            CopyFiles(before, staging, cancellationToken);
            IReadOnlyList<SourceFile> after = CaptureSourceFiles(sourceDirectory, cancellationToken);
            // Starred copies must compare fresh hashes on both sides for the same reason as auto-backups.
            if (!string.Equals(Fingerprint(before, forceRehash: true), Fingerprint(after, forceRehash: true), StringComparison.OrdinalIgnoreCase))
                throw new IOException("存档仍在写入，星标保存已取消，请稍后重试。");
            DateTime createdAt = DateTime.UtcNow;
            StarredSaveMetadata metadata = new()
            {
                Name = NormalizeStarredName(name, chapter, level, createdAt),
                Chapter = chapter,
                Level = level,
                CreatedAtUtc = createdAt,
                SourceBackupId = sourceBackupId
            };
            SaveStarredMetadata(staging, metadata);
            Directory.Move(staging, finalPath);
            staging = string.Empty;
            return new StarredSaveEntry
            {
                Id = finalName,
                Name = metadata.Name,
                Chapter = chapter,
                Level = level,
                CreatedAt = metadata.CreatedAtUtc.ToLocalTime(),
                SourceBackupId = sourceBackupId,
                FileCount = before.Count,
                TotalBytes = before.Sum(file => file.Length)
            };
        }
        finally
        {
            if (!string.IsNullOrEmpty(staging) && Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static StarredSaveEntry BuildStarredEntry(DirectoryInfo directory, CancellationToken cancellationToken)
    {
        StarredSaveMetadata metadata = LoadStarredMetadata(directory.FullName);
        IReadOnlyList<SourceFile> files = CaptureSourceFiles(directory.FullName, cancellationToken);
        DateTime createdAtUtc = metadata.CreatedAtUtc == default ? directory.CreationTimeUtc : metadata.CreatedAtUtc;
        string name = string.IsNullOrWhiteSpace(metadata.Name)
            ? NormalizeStarredName(null, metadata.Chapter, metadata.Level, createdAtUtc)
            : metadata.Name;
        return new StarredSaveEntry
        {
            Id = directory.Name,
            Name = name,
            Chapter = metadata.Chapter,
            Level = metadata.Level,
            CreatedAt = createdAtUtc.ToLocalTime(),
            SourceBackupId = metadata.SourceBackupId,
            FileCount = files.Count,
            TotalBytes = files.Sum(file => file.Length)
        };
    }

    private static string NormalizeStarredName(string? name, int chapter, int level, DateTime createdAtUtc)
    {
        DateTime local = createdAtUtc == default ? DateTime.Now : createdAtUtc.ToLocalTime();
        string fallback = chapter > 0 && level > 0
            ? $"第{chapter:D2}章-第{level:D3}关-{local:yyyyMMdd-HHmmss}"
            : $"星标存档-{local:yyyyMMdd-HHmmss}";
        string trimmed = (name ?? string.Empty).Trim();
        trimmed = new string(trimmed.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (trimmed.Length == 0) trimmed = fallback;
        return trimmed.Length > MaximumStarredNameLength ? trimmed[..MaximumStarredNameLength] : trimmed;
    }

    private static string ResolveStarredDirectory(string starredRoot, string? starredId)
    {
        string id = starredId?.Trim() ?? string.Empty;
        if (!StarredIdName.IsMatch(id) || !string.Equals(Path.GetFileName(id), id, StringComparison.Ordinal))
            throw new InvalidOperationException("所选星标存档不存在或标识无效。");
        string directory = Path.GetFullPath(Path.Combine(starredRoot, id));
        if (!IsDirectChild(starredRoot, directory)
            || !Directory.Exists(directory)
            || new DirectoryInfo(directory).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("所选星标存档不存在或目录状态不安全。");
        return directory;
    }

    private static StarredSaveMetadata LoadStarredMetadata(string directory)
    {
        string path = Path.Combine(directory, StarredMetadataName);
        try
        {
            if (!File.Exists(path)) return new StarredSaveMetadata();
            return JsonConvert.DeserializeObject<StarredSaveMetadata>(File.ReadAllText(path)) ?? new StarredSaveMetadata();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new StarredSaveMetadata();
        }
    }

    private static void SaveStarredMetadata(string directory, StarredSaveMetadata metadata)
    {
        string path = Path.Combine(directory, StarredMetadataName);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonConvert.SerializeObject(metadata, Formatting.Indented));
        File.Move(temporary, path, true);
    }

    private static bool IsDirectChild(string root, string candidate) =>
        string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(candidate)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static int ParsePart(Match match, string group) =>
        match.Success && int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;

    private static DateTime ParseCreatedAt(Match match, DateTime fallback)
    {
        string value = match.Success ? match.Groups["date"].Value + match.Groups["time"].Value : string.Empty;
        return DateTime.TryParseExact(value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out DateTime parsed)
            ? parsed
            : fallback;
    }

    private static bool PathsOverlap(string source, string backupRoot)
    {
        string normalizedSource = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string normalizedBackup = Path.GetFullPath(backupRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return normalizedSource.StartsWith(normalizedBackup, StringComparison.OrdinalIgnoreCase)
               || normalizedBackup.StartsWith(normalizedSource, StringComparison.OrdinalIgnoreCase);
    }

    private static SaveBackupIndex LoadIndex(string backupRoot)
    {
        string path = Path.Combine(backupRoot, ".save-backup-index.json");
        try
        {
            return File.Exists(path)
                ? JsonConvert.DeserializeObject<SaveBackupIndex>(File.ReadAllText(path)) ?? new SaveBackupIndex()
                : new SaveBackupIndex();
        }
        catch (JsonException)
        {
            return new SaveBackupIndex();
        }
    }

    private static void SaveIndex(string backupRoot, SaveBackupIndex index)
    {
        string path = Path.Combine(backupRoot, ".save-backup-index.json");
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonConvert.SerializeObject(index, Formatting.Indented));
        File.Move(temporary, path, true);
    }

    private sealed record SourceFile(string FullPath, string RelativePath, long Length, DateTime LastWriteTimeUtc);

    private sealed record CachedFileHash(long Length, DateTime LastWriteTimeUtc, DateTime ComputedAtUtc, byte[] Hash);

    private sealed class RestoreJournal
    {
        public int Version { get; set; }
        public string BackupId { get; set; } = string.Empty;
        public string TransactionId { get; set; } = string.Empty;
        public string TargetDirectory { get; set; } = string.Empty;
        public string StagingDirectory { get; set; } = string.Empty;
        public string RollbackDirectory { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; }
    }

    private sealed class SaveBackupIndex
    {
        public string Step { get; set; } = string.Empty;
        public string Fingerprint { get; set; } = string.Empty;
        public string DirectoryName { get; set; } = string.Empty;
    }

    private sealed class SaveBackupSource
    {
        public string SourceRoot { get; set; } = string.Empty;
    }

    private sealed class StarredSaveMetadata
    {
        public string Name { get; set; } = string.Empty;
        public int Chapter { get; set; }
        public int Level { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public string SourceBackupId { get; set; } = string.Empty;
    }
}

public sealed class StarredSaveEntry
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Chapter { get; init; }
    public int Level { get; init; }
    public DateTime CreatedAt { get; init; }
    public string SourceBackupId { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
}

public sealed class SaveBackupEntry
{
    public string Id { get; init; } = string.Empty;
    public int Chapter { get; init; }
    public int Level { get; init; }
    public DateTime CreatedAt { get; init; }
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
    public bool IsLatest { get; set; }
}

public sealed record SaveRestorePlan(string BackupId, string BackupDirectory, string TargetDirectory);

public sealed record SaveRestoreResult(bool Success, string BackupId, string TargetDirectory, string Message);

public sealed class SaveBackupStatus
{
    public bool Enabled { get; init; }
    public int MaximumBackups { get; init; }
    public int BackupCount { get; init; }
    public string BackupRoot { get; init; } = string.Empty;
    public string LatestBackup { get; init; } = string.Empty;
    public string LastMessage { get; init; } = string.Empty;
    public DateTime? LastBackupUtc { get; init; }
    public bool Pending { get; init; }
    public bool Busy { get; init; }
}
