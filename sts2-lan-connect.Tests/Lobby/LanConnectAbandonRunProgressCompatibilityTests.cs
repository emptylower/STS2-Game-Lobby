using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby;

public sealed class LanConnectAbandonRunProgressCompatibilityTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "sts2-lan-connect-abandon-compat-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void Records_abandonment_as_loss_on_legacy_void_method()
    {
        LegacySaveManager manager = new();
        FakeRun run = new();

        LanConnectMultiplayerSaveCompatibility.UpdateProgressWithAbandonedRun(manager, run);

        Assert.Same(run, manager.Run);
        Assert.False(manager.Victory);
    }

    [Fact]
    public void Records_abandonment_as_loss_on_current_result_method()
    {
        CurrentSaveManager manager = new();
        FakeRun run = new();

        LanConnectMultiplayerSaveCompatibility.UpdateProgressWithAbandonedRun(manager, run);

        Assert.Same(run, manager.Run);
        Assert.False(manager.Victory);
    }

    [Fact]
    public async Task Scenario_53B_legacy_four_arg_run_history_abandons_with_verified_backup_and_cleans_up()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("legacy-save-bytes");
        LegacySaveManager saveManager = new();
        FakeRun run = new() { Platform = FakePlatform.Steam, HasDailyTime = true };
        FakeFourArgHistory.Reset();
        bool bindingRemoved = false;
        bool uiRefreshed = false;
        List<string> infos = [];
        List<string> errors = [];
        List<string> warns = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 3, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: r => r.HasDailyTime,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-legacy",
            removeSaveRoomBinding: key =>
            {
                bindingRemoved = key == "save-key-legacy";
                return bindingRemoved;
            },
            refreshUi: () => uiRefreshed = true,
            showInfo: infos.Add,
            logError: errors.Add,
            logWarn: warns.Add,
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.Completed, result.Status);
        Assert.True(result.BackupVerifiedReadable);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal("legacy-save-bytes", File.ReadAllText(result.BackupPath));
        Assert.Null(result.CapturedDreadStreak);
        Assert.True(result.ProgressUpdated);
        Assert.True(result.HistoryWritten);
        Assert.True(result.DailyScoreSubmitted);
        Assert.True(result.SaveDeleted);
        Assert.False(File.Exists(savePath));
        Assert.True(result.BindingRemoved);
        Assert.True(bindingRemoved);
        Assert.True(uiRefreshed);
        Assert.Empty(errors);

        Assert.Same(run, FakeFourArgHistory.LastRun);
        Assert.False(FakeFourArgHistory.LastVictory);
        Assert.True(FakeFourArgHistory.LastAbandoned);
        Assert.Equal(FakePlatform.Steam, FakeFourArgHistory.LastPlatform);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(0)]
    public async Task Scenario_53B_game_0115_five_arg_history_captures_exact_dread_streak_before_progress_reset(int initialStreak)
    {
        (string savePath, string backupRoot) = CreateIsolatedSave($"0115-dread-save-bytes-{initialStreak}");
        List<string> callOrder = [];
        DreadResettingSaveManager saveManager = new(initialStreak, callOrder);
        FakeRun run = new() { Platform = FakePlatform.Steam, HasDailyTime = true };
        FakeFiveArgHistory.Reset(callOrder);
        FakeDreadStreakHelper.Configure(saveManager, callOrder);
        bool bindingRemoved = false;
        bool uiRefreshed = false;
        List<string> errors = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 5, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFiveArgHistory),
            ascensionHelperType: typeof(FakeDreadStreakHelper),
            uploadDailyScore: r =>
            {
                callOrder.Add("daily_score");
                return r.HasDailyTime;
            },
            deleteCurrentRun: () =>
            {
                callOrder.Add("delete_save");
                File.Delete(savePath);
            },
            buildSaveKey: _ => $"save-key-0115-{initialStreak}",
            removeSaveRoomBinding: key =>
            {
                callOrder.Add("remove_binding");
                bindingRemoved = key == $"save-key-0115-{initialStreak}";
                return bindingRemoved;
            },
            refreshUi: () =>
            {
                callOrder.Add("refresh_ui");
                uiRefreshed = true;
            },
            showInfo: _ => { },
            logError: errors.Add,
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.Completed, result.Status);
        Assert.Equal(initialStreak, result.CapturedDreadStreak);
        Assert.Equal(0, saveManager.CurrentMultiplayerDreadWinStreak);
        Assert.Equal(initialStreak, FakeFiveArgHistory.LastDreadStreak);
        Assert.Same(run, FakeFiveArgHistory.LastRun);
        Assert.False(FakeFiveArgHistory.LastVictory);
        Assert.True(FakeFiveArgHistory.LastAbandoned);
        Assert.Equal(FakePlatform.Steam, FakeFiveArgHistory.LastPlatform);
        Assert.Equal(
            ["get_dread_streak", "update_progress", "create_history", "daily_score", "delete_save", "remove_binding", "refresh_ui"],
            callOrder);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal($"0115-dread-save-bytes-{initialStreak}", File.ReadAllText(result.BackupPath));
        Assert.False(File.Exists(savePath));
        Assert.True(bindingRemoved);
        Assert.True(uiRefreshed);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Scenario_53B_five_arg_history_aborts_before_progress_when_GetDreadStreak_is_absent_instead_of_faking_zero()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("0115-missing-streak-bytes");
        CurrentSaveManager saveManager = new();
        FakeRun run = new() { Platform = FakePlatform.None };
        FakeFiveArgHistory.Reset([]);
        bool bindingRemoved = false;
        List<string> errors = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 1, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFiveArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-missing-streak",
            removeSaveRoomBinding: _ => bindingRemoved = true,
            refreshUi: () => { },
            showInfo: _ => { },
            logError: errors.Add,
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.AbortedBeforeProgress, result.Status);
        Assert.Equal("dread_streak", result.MetricsFailureStage);
        Assert.IsType<MissingMethodException>(result.MetricsException);
        Assert.Null(result.CapturedDreadStreak);
        Assert.False(result.ProgressUpdated);
        Assert.False(result.HistoryWritten);
        Assert.False(result.SaveDeleted);
        Assert.False(bindingRemoved);
        Assert.Null(saveManager.Run);
        Assert.Null(FakeFiveArgHistory.LastRun);
        Assert.True(File.Exists(savePath));
        Assert.True(File.Exists(result.BackupPath));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task Scenario_53C_user_cancel_keeps_save_binding_and_skips_progress_and_backup()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("keep-on-cancel");
        CurrentSaveManager saveManager = new();
        bool bindingRemoved = false;

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(false),
            tryLoadRun: () => throw new InvalidOperationException("Load must not run after cancel."),
            tryCreateBackup: () => throw new InvalidOperationException("Backup must not run after cancel."),
            verifyBackupReadable: _ => false,
            saveManager: saveManager,
            getPlatform: (FakeRun r) => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-cancel",
            removeSaveRoomBinding: _ => bindingRemoved = true,
            refreshUi: () => throw new InvalidOperationException("UI must not refresh after cancel."),
            showInfo: _ => { },
            logError: _ => { },
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.Cancelled, result.Status);
        Assert.False(result.ProgressUpdated);
        Assert.False(result.SaveDeleted);
        Assert.False(bindingRemoved);
        Assert.Null(saveManager.Run);
        Assert.True(File.Exists(savePath));
        Assert.False(Directory.Exists(backupRoot));
    }

    [Fact]
    public async Task Scenario_53C_load_failure_keeps_save_binding_and_skips_progress_and_backup()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("keep-on-load-fail");
        CurrentSaveManager saveManager = new();
        bool bindingRemoved = false;
        List<string> errors = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (false, (FakeRun?)null, "corrupt_json"),
            tryCreateBackup: () => throw new InvalidOperationException("Backup must not run on load failure."),
            verifyBackupReadable: _ => false,
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-load-fail",
            removeSaveRoomBinding: _ => bindingRemoved = true,
            refreshUi: () => throw new InvalidOperationException("UI must not refresh on load failure."),
            showInfo: _ => { },
            logError: errors.Add,
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.LoadFailed, result.Status);
        Assert.Equal("corrupt_json", result.ErrorMessage);
        Assert.False(result.ProgressUpdated);
        Assert.False(result.SaveDeleted);
        Assert.False(bindingRemoved);
        Assert.Null(saveManager.Run);
        Assert.True(File.Exists(savePath));
        Assert.False(Directory.Exists(backupRoot));
        Assert.Contains(errors, err => err.Contains("corrupt_json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scenario_53C_backup_failure_keeps_save_binding_and_skips_progress()
    {
        (string savePath, _) = CreateIsolatedSave("keep-on-backup-fail");
        CurrentSaveManager saveManager = new();
        FakeRun run = new();
        bool bindingRemoved = false;
        List<string> errors = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () => (false, string.Empty, savePath, "disk_full"),
            verifyBackupReadable: _ => false,
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-backup-fail",
            removeSaveRoomBinding: _ => bindingRemoved = true,
            refreshUi: () => throw new InvalidOperationException("UI must not refresh on backup failure."),
            showInfo: _ => { },
            logError: errors.Add,
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.BackupFailed, result.Status);
        Assert.Equal("disk_full", result.ErrorMessage);
        Assert.False(result.ProgressUpdated);
        Assert.False(result.SaveDeleted);
        Assert.False(bindingRemoved);
        Assert.Null(saveManager.Run);
        Assert.True(File.Exists(savePath));
        Assert.Contains(errors, err => err.Contains("disk_full", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scenario_53C_history_write_failure_reports_stage_warning_preserves_backup_and_does_not_report_clean_success()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("backup-when-history-fails");
        DreadResettingSaveManager saveManager = new(initialStreak: 4, []);
        FakeRun run = new() { Platform = FakePlatform.Steam };
        FakeDreadStreakHelper.Configure(saveManager, []);
        List<string> errors = [];
        List<string> warnings = [];
        List<string> popups = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 2, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeThrowingFiveArgHistory),
            ascensionHelperType: typeof(FakeDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-history-fail",
            removeSaveRoomBinding: _ => true,
            refreshUi: () => { },
            showInfo: popups.Add,
            logError: errors.Add,
            logWarn: warnings.Add,
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.CompletedWithMetricsError, result.Status);
        Assert.Equal("run_history", result.MetricsFailureStage);
        Assert.IsType<IOException>(result.MetricsException);
        Assert.Equal(4, result.CapturedDreadStreak);
        Assert.True(result.ProgressUpdated);
        Assert.False(result.HistoryWritten);
        Assert.True(result.BackupVerifiedReadable);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal("backup-when-history-fails", File.ReadAllText(result.BackupPath));
        Assert.True(result.SaveDeleted);
        Assert.False(File.Exists(savePath));
        Assert.True(result.BindingRemoved);
        Assert.Contains(errors, err => err.Contains("stage=run_history", StringComparison.Ordinal));
        Assert.Contains(warnings, warn => warn.Contains("stage=run_history", StringComparison.Ordinal));
        Assert.Contains(popups, msg => msg.Contains("run_history", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scenario_53C_delete_failure_preserves_backup_and_does_not_remove_binding()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("keep-binding-on-delete-fail");
        CurrentSaveManager saveManager = new();
        FakeRun run = new() { Platform = FakePlatform.Steam };
        FakeFourArgHistory.Reset();
        bool bindingRemoved = false;
        bool uiRefreshed = false;

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 4, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => throw new IOException("save locked"),
            buildSaveKey: _ => "save-key-delete-fail",
            removeSaveRoomBinding: _ => bindingRemoved = true,
            refreshUi: () => uiRefreshed = true,
            showInfo: _ => { },
            logError: _ => { },
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.DeleteFailed, result.Status);
        Assert.True(result.BackupVerifiedReadable);
        Assert.True(File.Exists(result.BackupPath));
        Assert.True(File.Exists(savePath));
        Assert.False(result.SaveDeleted);
        Assert.False(result.BindingRemoved);
        Assert.False(bindingRemoved);
        Assert.False(uiRefreshed);
    }

    [Fact]
    public async Task Scenario_53C_delete_failure_then_retry_does_not_repeat_progress_history_or_daily_score()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("retry-idempotent-save");
        List<string> callOrder = [];
        DreadResettingSaveManager saveManager = new(initialStreak: 7, callOrder);
        FakeRun run = new() { Platform = FakePlatform.Steam, HasDailyTime = true };
        FakeFiveArgHistory.Reset(callOrder);
        FakeDreadStreakHelper.Configure(saveManager, callOrder);
        int dailyCalls = 0;
        bool bound = true;
        int refreshes = 0;

        async Task<LanConnectAbandonRunResult> AttemptAsync(bool failDelete) =>
            await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
                confirmAbandonAsync: () => Task.FromResult(true),
                tryLoadRun: () => (true, run, string.Empty),
                tryCreateBackup: () =>
                {
                    bool ok = LanConnectSaveBackup.TryCreate(
                        savePath, backupRoot, profileId: 6, DateTimeOffset.UnixEpoch, out string path, out string err);
                    return (ok, path, savePath, err);
                },
                verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
                saveManager: saveManager,
                getPlatform: r => r.Platform,
                runHistoryUtilitiesType: typeof(FakeFiveArgHistory),
                ascensionHelperType: typeof(FakeDreadStreakHelper),
                uploadDailyScore: r =>
                {
                    dailyCalls++;
                    callOrder.Add("daily_score");
                    return r.HasDailyTime;
                },
                deleteCurrentRun: () =>
                {
                    callOrder.Add("delete_save");
                    if (failDelete)
                    {
                        throw new IOException("save locked");
                    }
                    File.Delete(savePath);
                },
                buildSaveKey: _ => "save-key-retry-idempotent",
                removeSaveRoomBinding: _ =>
                {
                    bound = false;
                    return true;
                },
                refreshUi: () => refreshes++,
                showInfo: _ => { },
                logError: _ => { },
                logWarn: _ => { },
                logInfo: _ => { });

        LanConnectAbandonRunResult first = await AttemptAsync(failDelete: true);
        Assert.Equal(LanConnectAbandonRunStatus.DeleteFailed, first.Status);
        Assert.True(File.Exists(savePath));
        Assert.True(bound);
        Assert.Equal(0, refreshes);
        Assert.Equal(7, FakeFiveArgHistory.LastDreadStreak);
        Assert.Equal(1, dailyCalls);

        LanConnectAbandonRunResult second = await AttemptAsync(failDelete: false);
        Assert.Equal(LanConnectAbandonRunStatus.Completed, second.Status);
        Assert.False(File.Exists(savePath));
        Assert.False(bound);
        Assert.Equal(1, refreshes);
        Assert.Equal(1, callOrder.Count(static e => e == "get_dread_streak"));
        Assert.Equal(1, callOrder.Count(static e => e == "update_progress"));
        Assert.Equal(1, callOrder.Count(static e => e == "create_history"));
        Assert.Equal(1, dailyCalls);
        Assert.Equal(7, FakeFiveArgHistory.LastDreadStreak);
        Assert.Equal(7, second.CapturedDreadStreak);
    }

    [Fact]
    public async Task Scenario_53C_unbind_failure_after_delete_is_contained_refreshes_ui_and_supports_recovery_without_replaying_progress()
    {
        (string savePath, string backupRoot) = CreateIsolatedSave("unbind-failure-save");
        CurrentSaveManager saveManager = new();
        FakeRun run = new() { Platform = FakePlatform.Steam };
        FakeFourArgHistory.Reset();
        bool bound = true;
        int refreshes = 0;
        List<string> popups = [];

        LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => Task.FromResult(true),
            tryLoadRun: () => (true, run, string.Empty),
            tryCreateBackup: () =>
            {
                bool ok = LanConnectSaveBackup.TryCreate(
                    savePath, backupRoot, profileId: 8, DateTimeOffset.UtcNow, out string path, out string err);
                return (ok, path, savePath, err);
            },
            verifyBackupReadable: path => LanConnectSaveBackup.TryVerifyReadable(path, expectedLength: null, out _),
            saveManager: saveManager,
            getPlatform: r => r.Platform,
            runHistoryUtilitiesType: typeof(FakeFourArgHistory),
            ascensionHelperType: typeof(FakeNoDreadStreakHelper),
            uploadDailyScore: _ => false,
            deleteCurrentRun: () => File.Delete(savePath),
            buildSaveKey: _ => "save-key-unbind-fail",
            removeSaveRoomBinding: _ => throw new IOException("config write denied"),
            refreshUi: () => refreshes++,
            showInfo: popups.Add,
            logError: _ => { },
            logWarn: _ => { },
            logInfo: _ => { });

        Assert.Equal(LanConnectAbandonRunStatus.CompletedWithUnbindError, result.Status);
        Assert.True(result.SaveDeleted);
        Assert.False(result.BindingRemoved);
        Assert.False(File.Exists(savePath));
        Assert.True(File.Exists(result.BackupPath));
        Assert.True(bound);
        Assert.Equal(1, refreshes);
        Assert.NotEmpty(popups);

        string backupDir = Path.GetDirectoryName(result.BackupPath)!;
        bool recovered = LanConnectMultiplayerSaveCompatibility.TryCompletePendingAbandonUnbind(
            backupDir,
            "save-key-unbind-fail",
            _ =>
            {
                bound = false;
                return true;
            },
            out string recoveryError);
        Assert.True(recovered, recoveryError);
        Assert.False(bound);
    }

    [Fact]
    public async Task Scenario_53C_backup_tampered_between_create_and_verify_blocks_progress_and_delete()
    {
        foreach (string tamper in new[] { "zero", "truncate", "rewrite" })
        {
            (string savePath, string backupRoot) = CreateIsolatedSave($"tamper-{tamper}-save");
            CurrentSaveManager saveManager = new();
            FakeRun run = new() { Platform = FakePlatform.Steam };
            bool bound = true;

            LanConnectAbandonRunResult result = await LanConnectMultiplayerSaveCompatibility.ExecuteSafeAbandonAsync(
                confirmAbandonAsync: () => Task.FromResult(true),
                tryLoadRun: () => (true, run, string.Empty),
                tryCreateBackup: () =>
                {
                    bool ok = LanConnectSaveBackup.TryCreate(
                        savePath, backupRoot, profileId: 11, DateTimeOffset.UtcNow, out string path, out string err);
                    return (ok, path, savePath, err);
                },
                verifyBackupReadable: path =>
                {
                    byte[] before = File.ReadAllBytes(path);
                    if (tamper == "zero")
                    {
                        File.WriteAllBytes(path, []);
                    }
                    else if (tamper == "truncate")
                    {
                        File.WriteAllBytes(path, before[..3]);
                    }
                    else
                    {
                        before[0] ^= 0xFF;
                        File.WriteAllBytes(path, before);
                    }
                    // Even if caller callback blindly returns true, ExecuteSafeAbandonAsync enforces SHA-256 + length integrity.
                    return true;
                },
                saveManager: saveManager,
                getPlatform: r => r.Platform,
                runHistoryUtilitiesType: typeof(FakeFourArgHistory),
                ascensionHelperType: typeof(FakeNoDreadStreakHelper),
                uploadDailyScore: _ => false,
                deleteCurrentRun: () => File.Delete(savePath),
                buildSaveKey: _ => $"save-key-tamper-{tamper}",
                removeSaveRoomBinding: _ => bound = false,
                refreshUi: () => { },
                showInfo: _ => { },
                logError: _ => { },
                logWarn: _ => { },
                logInfo: _ => { });

            Assert.Equal(LanConnectAbandonRunStatus.BackupFailed, result.Status);
            Assert.Null(saveManager.Run);
            Assert.False(result.ProgressUpdated);
            Assert.False(result.SaveDeleted);
            Assert.True(File.Exists(savePath));
            Assert.True(bound);
        }
    }

    [Fact]
    public void ResolveRunHistoryEntryMethod_throws_MissingMethodException_for_unknown_signature()
    {
        Assert.Throws<MissingMethodException>(() =>
            LanConnectMultiplayerSaveCompatibility.ResolveRunHistoryEntryMethod(
                typeof(FakeIncompatibleHistory),
                typeof(FakeRun),
                typeof(FakePlatform),
                out _));
    }

    private (string SavePath, string BackupRoot) CreateIsolatedSave(string content)
    {
        Directory.CreateDirectory(_tempDirectory);
        string savePath = Path.Combine(_tempDirectory, "current_run_mp.save");
        File.WriteAllText(savePath, content);
        return (savePath, Path.Combine(_tempDirectory, "save-backups"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private enum FakePlatform
    {
        None = 0,
        Steam = 1
    }

    private sealed class FakeRun
    {
        public FakePlatform Platform { get; init; } = FakePlatform.Steam;
        public bool HasDailyTime { get; init; }
    }

    private sealed class LegacySaveManager
    {
        public object? Run { get; private set; }
        public bool Victory { get; private set; } = true;

        public void UpdateProgressWithRunData(object run, bool victory)
        {
            Run = run;
            Victory = victory;
        }
    }

    private sealed class CurrentSaveManager
    {
        public object? Run { get; private set; }
        public bool Victory { get; private set; } = true;

        public object UpdateProgressWithRunData(object run, bool victory)
        {
            Run = run;
            Victory = victory;
            return new object();
        }
    }

    private sealed class DreadResettingSaveManager
    {
        private readonly List<string> _callOrder;

        public DreadResettingSaveManager(int initialStreak, List<string> callOrder)
        {
            CurrentMultiplayerDreadWinStreak = initialStreak;
            _callOrder = callOrder;
        }

        public int CurrentMultiplayerDreadWinStreak { get; private set; }

        public object UpdateProgressWithRunData(FakeRun run, bool victory)
        {
            _callOrder.Add("update_progress");
            if (!victory)
            {
                CurrentMultiplayerDreadWinStreak = 0;
            }
            return new object();
        }
    }

    private static class FakeDreadStreakHelper
    {
        private static DreadResettingSaveManager? _manager;
        private static List<string>? _callOrder;

        public static void Configure(DreadResettingSaveManager manager, List<string> callOrder)
        {
            _manager = manager;
            _callOrder = callOrder;
        }

        public static int GetDreadStreak(FakeRun run)
        {
            _callOrder?.Add("get_dread_streak");
            return _manager?.CurrentMultiplayerDreadWinStreak ?? 0;
        }
    }

    private static class FakeNoDreadStreakHelper
    {
    }

    private static class FakeFourArgHistory
    {
        public static FakeRun? LastRun { get; private set; }
        public static bool LastVictory { get; private set; }
        public static bool LastAbandoned { get; private set; }
        public static FakePlatform LastPlatform { get; private set; }

        public static void Reset()
        {
            LastRun = null;
            LastVictory = false;
            LastAbandoned = false;
            LastPlatform = FakePlatform.None;
        }

        public static void CreateRunHistoryEntry(FakeRun run, bool victory, bool isAbandoned, FakePlatform platform)
        {
            LastRun = run;
            LastVictory = victory;
            LastAbandoned = isAbandoned;
            LastPlatform = platform;
        }
    }

    private static class FakeFiveArgHistory
    {
        private static List<string>? _callOrder;
        public static FakeRun? LastRun { get; private set; }
        public static bool LastVictory { get; private set; }
        public static bool LastAbandoned { get; private set; }
        public static int LastDreadStreak { get; private set; }
        public static FakePlatform LastPlatform { get; private set; }

        public static void Reset(List<string> callOrder)
        {
            _callOrder = callOrder;
            LastRun = null;
            LastVictory = false;
            LastAbandoned = false;
            LastDreadStreak = -1;
            LastPlatform = FakePlatform.None;
        }

        public static void CreateRunHistoryEntry(
            FakeRun run,
            bool victory,
            bool isAbandoned,
            int dreadStreak,
            FakePlatform platform)
        {
            _callOrder?.Add("create_history");
            LastRun = run;
            LastVictory = victory;
            LastAbandoned = isAbandoned;
            LastDreadStreak = dreadStreak;
            LastPlatform = platform;
        }
    }

    private static class FakeThrowingFiveArgHistory
    {
        public static void CreateRunHistoryEntry(
            FakeRun run,
            bool victory,
            bool isAbandoned,
            int dreadStreak,
            FakePlatform platform)
        {
            throw new IOException("simulated history write failure");
        }
    }

    private static class FakeIncompatibleHistory
    {
        public static void CreateRunHistoryEntry(FakeRun run)
        {
        }
    }
}
