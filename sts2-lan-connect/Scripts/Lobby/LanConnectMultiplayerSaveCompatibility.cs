using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Daily;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Nodes.Screens.DailyRun;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2LanConnect.Scripts;

internal enum LanConnectAbandonRunStatus
{
    Completed,
    CompletedWithMetricsError,
    CompletedWithUnbindError,
    Cancelled,
    LoadFailed,
    BackupFailed,
    AbortedBeforeProgress,
    ProgressFailed,
    DeleteFailed
}

internal sealed record LanConnectAbandonRunResult(
    LanConnectAbandonRunStatus Status,
    string BackupPath,
    bool BackupVerifiedReadable,
    int? CapturedDreadStreak,
    bool ProgressUpdated,
    bool HistoryWritten,
    bool DailyScoreSubmitted,
    bool SaveDeleted,
    bool BindingRemoved,
    string? MetricsFailureStage,
    Exception? MetricsException,
    string? ErrorMessage,
    string? BackupSourceKind = null,
    string? BackupSha256 = null);

internal static class LanConnectMultiplayerSaveCompatibility
{
    private static bool _cachedInterceptDecision;
    private static int _cachedProfileId = -1;
    private static bool _cachedHasRunSave;
    private static long _cachedSaveWriteTicks = long.MinValue;

    private static class RunManagerReflectionHolder
    {
        // RunManager.CleanUp clears State but intentionally retains its disconnected NetService.
        // RitsuLib observes that stale property while a replacement lobby service is connecting.
        internal static readonly FieldInfo? NetServiceField = typeof(RunManager).GetField(
            "<NetService>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);
    }

    private static class MultiplayerSubmenuReflectionHolder
    {
        // The explicit cctor prevents beforefieldinit from resolving sts2 types until first use.
        static MultiplayerSubmenuReflectionHolder()
        {
        }

        internal static readonly FieldInfo? LoadingOverlayField = typeof(NMultiplayerSubmenu).GetField(
            "_loadingOverlay",
            BindingFlags.Instance | BindingFlags.NonPublic);
        internal static readonly FieldInfo? StackField = typeof(NSubmenu).GetField(
            "_stack",
            BindingFlags.Instance | BindingFlags.NonPublic);
    }

    private static class BindingCoordinatorHolder
    {
        // The explicit cctor prevents beforefieldinit from resolving sts2 types until first use.
        static BindingCoordinatorHolder()
        {
        }

        internal static readonly LanConnectRunBindingCoordinator<SerializableRun> Instance = new(
            LoadSafeRunForCoordinator,
            LanConnectMultiplayerSaveRoomBinding.BuildSaveKey,
            LanConnectConfig.TryGetSaveRoomBinding,
            static (_, _) => throw new InvalidOperationException(
                "Safe-load binding coordinator must not persist save bindings."));
    }

    public static bool ShouldInterceptOfficialLoadButtons()
    {
        // If a required host guard could not be installed, hide the vanilla load
        // action even on platforms that normally use it for LAN saves.
        if (LanConnectDegradedMode.IsActive)
        {
            return true;
        }

        if (PlatformUtil.PrimaryPlatform == PlatformType.None)
        {
            return false;
        }

        bool hasRunSave = SaveManager.Instance.HasMultiplayerRunSave;
        int profileId = SaveManager.Instance.CurrentProfileId;
        string globalSavePath = ProjectSettings.GlobalizePath(SaveManager.Instance.GetProfileScopedPath(Path.Combine("saves", "current_run_mp.save")));
        long saveWriteTicks = File.Exists(globalSavePath)
            ? File.GetLastWriteTimeUtc(globalSavePath).Ticks
            : long.MinValue;
        if (_cachedProfileId == profileId &&
            _cachedHasRunSave == hasRunSave &&
            _cachedSaveWriteTicks == saveWriteTicks)
        {
            return _cachedInterceptDecision;
        }

        _cachedProfileId = profileId;
        _cachedHasRunSave = hasRunSave;
        _cachedSaveWriteTicks = saveWriteTicks;
        if (!hasRunSave)
        {
            _cachedInterceptDecision = false;
            return false;
        }

        if (!LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(out SerializableRun? run, out string failureReason) ||
            run == null)
        {
            GD.Print($"sts2_lan_connect save_compat: skip load interception because current save could not be loaded safely: {failureReason}");
            _cachedInterceptDecision = false;
            return false;
        }

        ulong steamLocalPlayerId = PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
        bool missingSteamPlayerId = run.Players.All(static player => player != null)
            && run.Players.All(player => player.NetId != steamLocalPlayerId);
        _cachedInterceptDecision = missingSteamPlayerId;
        return _cachedInterceptDecision;
    }

    internal static bool ShouldClearStaleRunNetServiceForRestart(
        bool isRunInProgress,
        object? runNetService) =>
        !isRunInProgress && runNetService != null;

    internal static bool TryClearStaleRunNetServiceForRestart()
    {
        FieldInfo? field = RunManagerReflectionHolder.NetServiceField;
        if (field == null)
        {
            Log.Warn("sts2_lan_connect restart_net_service: RunManager.NetService backing field was not found.");
            return false;
        }

        RunManager runManager = RunManager.Instance;
        object? staleService = field.GetValue(runManager);
        if (!ShouldClearStaleRunNetServiceForRestart(runManager.IsInProgress, staleService))
        {
            return false;
        }

        field.SetValue(runManager, null);
        GD.Print(
            $"sts2_lan_connect restart_net_service: cleared stale RunManager service type={staleService!.GetType().Name}");
        return true;
    }

    public static Task StartLoadedRunAsLanHostAsync(Control loadingOverlay, NSubmenuStack stack)
    {
        if (LanConnectDegradedMode.CreateBlockingFailure() is { } degradedFailure)
        {
            LanConnectProtocolUiMessages.Present(degradedFailure);
            return Task.CompletedTask;
        }

        NetHostGameService? netService = null;
        LanConnectSessionProtocolLease? protocolLease = null;
        ExecuteSafeLoad(
            BindingCoordinatorHolder.Instance,
            isLoading => loadingOverlay.Visible = isLoading,
            run =>
            {
                LanConnectResolvedRoomBinding binding = LanConnectMultiplayerSaveRoomBinding.Resolve(run);
                if (binding.ProtocolFailure != null || binding.ProtocolSelection == null)
                {
                    LanConnectMultiplayerSaveRoomBinding.PresentContinueRunProtocolFailure(
                        binding.ProtocolFailure
                        ?? LanConnectMultiplayerSaveRoomBinding.MissingProtocolSelectionFailure(
                            "The saved multiplayer run has no validated protocol selection."));
                    return false;
                }
                LanConnectProtocolSelection selection = binding.ProtocolSelection;
                netService = LanConnectNetGameServiceFactory.CreateHost();
                int maxPlayers = selection.MaxPlayers;
                protocolLease = LanConnectSessionProtocolState.Shared.FreezeHost(
                    selection,
                    $"host:{netService.GetHashCode():x8}");
                NetErrorInfo? error = netService.StartENetHost(LanConnectConstants.DefaultPort, maxPlayers);
                if (!error.HasValue)
                {
                    LanConnectLobbyRuntime.Instance?.RegisterHostOrigin(
                        netService,
                        LanConnectHostChannels.Lan,
                        binding.RoomName,
                        binding.Password,
                        binding.GameMode,
                        protocolLease);
                    return true;
                }

                protocolLease.Dispose();

                NErrorPopup? popup = NErrorPopup.Create(error.Value);
                if (popup != null)
                {
                    NModalContainer.Instance?.Add(popup);
                }
                return false;
            },
            run =>
            {
                LanConnectResolvedRoomBinding binding = LanConnectMultiplayerSaveRoomBinding.Resolve(run);
                GD.Print(
                    $"sts2_lan_connect save_compat: preserving host binding during ENet safe load. saveKey={binding.SaveKey}, hostChannel={LanConnectHostChannels.DescribePersisted(binding.HostChannel)}");

                GD.Print(
                    $"sts2_lan_connect save_compat: starting loaded multiplayer run via ENet override. players=[{string.Join(",", run.Players.Select(static player => player.NetId))}]");
                PushLoadedRunScreen(stack, netService!, run);
            },
            failureReason =>
            {
                protocolLease?.Dispose();
                Log.Warn($"sts2_lan_connect save_compat: safe load failed before host start. reason={failureReason}");
                ShowInvalidSavePopup();
            });

        return Task.CompletedTask;
    }

    internal static bool ExecuteSafeLoad<TRun>(
        LanConnectRunBindingCoordinator<TRun> bindingCoordinator,
        Action<bool> setLoading,
        Func<TRun, bool> startHost,
        Action<TRun> startLoadedRun,
        Action<string> loadFailure)
        where TRun : class
    {
        if (!bindingCoordinator.TryLoadForSafeLoad(out TRun? run, out string failureReason) || run == null)
        {
            loadFailure(failureReason);
            return false;
        }

        setLoading(true);
        try
        {
            if (!startHost(run))
            {
                return false;
            }

            startLoadedRun(run);
            return true;
        }
        finally
        {
            setLoading(false);
        }
    }

    public static bool TryResolveMultiplayerSubmenuContext(
        NMultiplayerSubmenu submenu,
        out Control? loadingOverlay,
        out NSubmenuStack? stack)
    {
        loadingOverlay = MultiplayerSubmenuReflectionHolder.LoadingOverlayField?.GetValue(submenu) as Control;
        stack = MultiplayerSubmenuReflectionHolder.StackField?.GetValue(submenu) as NSubmenuStack;
        return loadingOverlay != null && stack != null;
    }

    public static bool TryStartLoadedRunAsLanHostFromSubmenu(NMultiplayerSubmenu submenu)
    {
        if (LanConnectDegradedMode.CreateBlockingFailure() is { } degradedFailure)
        {
            LanConnectProtocolUiMessages.Present(degradedFailure);
            return true;
        }

        if (!TryResolveMultiplayerSubmenuContext(submenu, out Control? loadingOverlay, out NSubmenuStack? stack)
            || loadingOverlay == null
            || stack == null)
        {
            return false;
        }

        TaskHelper.RunSafely(StartLoadedRunAsLanHostAsync(loadingOverlay, stack));
        return true;
    }

    public static async Task AbandonCurrentRunAsync(NMultiplayerSubmenu submenu)
    {
        SerializableRun? loadedForBackup = null;
        string selectedBackupSourceKind = "primary";
        string selectedBackupSha256 = string.Empty;
        long selectedBackupLength = 0;

        _ = await ExecuteSafeAbandonAsync(
            confirmAbandonAsync: () => ConfirmPermanentAbandonAsync(submenu),
            tryLoadRun: () =>
            {
                bool loaded = TryLoadSafeCurrentRun(out SerializableRun? loadedRun, out string reason);
                loadedForBackup = loaded ? loadedRun : null;
                return (loaded, loadedRun, reason);
            },
            tryCreateBackup: () =>
            {
                string primaryPath = ProjectSettings.GlobalizePath(
                    SaveManager.Instance.GetProfileScopedPath(Path.Combine("saves", "current_run_mp.save")));
                string fallbackPath = primaryPath + ".backup";
                string backupRoot = Path.Combine(LanConnectPaths.ResolveWritableDataDirectory(), "save-backups");
                if (loadedForBackup == null)
                {
                    return (false, string.Empty, primaryPath, "尚未成功载入可校验的多人存档。");
                }

                SerializableRun expectedRun = loadedForBackup;
                bool created = LanConnectSaveBackup.TryCreateRecoverableBackup(
                    [("primary", primaryPath), ("game_backup", fallbackPath)],
                    backupRoot,
                    SaveManager.Instance.CurrentProfileId,
                    DateTimeOffset.UtcNow,
                    bytes => LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, expectedRun),
                    out string path,
                    out selectedBackupSourceKind,
                    out string selectedPath,
                    out selectedBackupLength,
                    out selectedBackupSha256,
                    out string error);
                return (created, path, selectedPath.Length > 0 ? selectedPath : primaryPath, error);
            },
            verifyBackupReadable: backupPath =>
                loadedForBackup != null
                && LanConnectSaveBackup.TryVerifyIntegrity(
                    backupPath,
                    selectedBackupLength > 0 ? selectedBackupLength : null,
                    string.IsNullOrEmpty(selectedBackupSha256) ? null : selectedBackupSha256,
                    bytes => LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, loadedForBackup),
                    out _),
            saveManager: SaveManager.Instance,
            getPlatform: static run => run.PlatformType,
            runHistoryUtilitiesType: typeof(RunHistoryUtilities),
            ascensionHelperType: typeof(AscensionHelper),
            uploadDailyScore: static run =>
            {
                if (!run.DailyTime.HasValue)
                {
                    return false;
                }

                int score = ScoreUtility.CalculateScore(run, won: false);
                _ = TaskHelper.RunSafely(DailyRunUtility.UploadScore(run.DailyTime.Value, score, run.Players));
                return true;
            },
            deleteCurrentRun: static () => SaveManager.Instance.DeleteCurrentMultiplayerRun(),
            buildSaveKey: LanConnectMultiplayerSaveRoomBinding.BuildSaveKey,
            removeSaveRoomBinding: LanConnectConfig.RemoveSaveRoomBinding,
            refreshUi: () => submenu.Call(NMultiplayerSubmenu.MethodName.UpdateButtons),
            showInfo: LanConnectPopupUtil.ShowInfo,
            logError: static message => Log.Error(message),
            logWarn: static message => Log.Warn(message),
            logInfo: static message => GD.Print(message),
            validateRecoverableBackupBytes: static (run, bytes) =>
                LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, run),
            getBackupSourceKind: () => selectedBackupSourceKind);
    }

    internal static async Task<LanConnectAbandonRunResult> ExecuteSafeAbandonAsync<TRun>(
        Func<Task<bool>> confirmAbandonAsync,
        Func<(bool Success, TRun? Run, string FailureReason)> tryLoadRun,
        Func<(bool Success, string BackupPath, string SourceSavePath, string BackupError)> tryCreateBackup,
        Func<string, bool> verifyBackupReadable,
        object saveManager,
        Func<TRun, object> getPlatform,
        Type runHistoryUtilitiesType,
        Type ascensionHelperType,
        Func<TRun, bool> uploadDailyScore,
        Action deleteCurrentRun,
        Func<TRun, string> buildSaveKey,
        Func<string, bool> removeSaveRoomBinding,
        Action refreshUi,
        Action<string> showInfo,
        Action<string> logError,
        Action<string> logWarn,
        Action<string> logInfo,
        Func<TRun, byte[], (bool Valid, string Reason)>? validateRecoverableBackupBytes = null,
        Func<string>? getBackupSourceKind = null)
        where TRun : class
    {
        if (!await confirmAbandonAsync())
        {
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.Cancelled,
                string.Empty,
                BackupVerifiedReadable: false,
                CapturedDreadStreak: null,
                ProgressUpdated: false,
                HistoryWritten: false,
                DailyScoreSubmitted: false,
                SaveDeleted: false,
                BindingRemoved: false,
                MetricsFailureStage: null,
                MetricsException: null,
                ErrorMessage: null);
        }

        (bool loadSuccess, TRun? run, string failureReason) = tryLoadRun();
        if (!loadSuccess || run == null)
        {
            logError($"ERROR: Refusing to delete unreadable multiplayer save: {failureReason}");
            logInfo($"sts2_lan_connect save_compat: abandon blocked because save load failed reason={failureReason}");
            showInfo("无法安全读取当前多人存档，因此没有执行删除。请先复制调试报告并联系开发者。");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.LoadFailed,
                string.Empty,
                BackupVerifiedReadable: false,
                CapturedDreadStreak: null,
                ProgressUpdated: false,
                HistoryWritten: false,
                DailyScoreSubmitted: false,
                SaveDeleted: false,
                BindingRemoved: false,
                MetricsFailureStage: null,
                MetricsException: null,
                ErrorMessage: failureReason);
        }

        string saveKey = buildSaveKey(run);
        (bool backupCreated, string backupPath, string sourceSavePath, string backupError) = tryCreateBackup();
        string? backupSourceKind = getBackupSourceKind?.Invoke();
        long? initialBackupLength = null;
        string? initialBackupSha256 = null;
        if (backupCreated && !string.IsNullOrWhiteSpace(backupPath) && File.Exists(backupPath))
        {
            try
            {
                byte[] initialBytes = File.ReadAllBytes(backupPath);
                initialBackupLength = initialBytes.LongLength;
                initialBackupSha256 = LanConnectSaveBackup.ComputeSha256Hex(initialBytes);
            }
            catch
            {
                initialBackupLength = null;
                initialBackupSha256 = null;
            }
        }

        bool callerVerified = backupCreated && verifyBackupReadable(backupPath);
        string integrityError = string.Empty;
        bool integrityVerified = backupCreated
            && callerVerified
            && LanConnectSaveBackup.TryVerifyIntegrity(
                backupPath,
                initialBackupLength,
                initialBackupSha256,
                validateRecoverableBackupBytes == null ? null : bytes => validateRecoverableBackupBytes(run, bytes),
                out integrityError);

        if (!backupCreated || !callerVerified || !integrityVerified)
        {
            string effectiveError = !backupCreated
                ? backupError
                : !string.IsNullOrWhiteSpace(integrityError)
                    ? integrityError
                    : "备份文件已创建但无法通过可读性与完整性校验。";
            logError($"ERROR: Refusing to delete multiplayer save because backup failed: {effectiveError}");
            logInfo($"sts2_lan_connect save_compat: abandon blocked because backup failed source={sourceSavePath}, reason={effectiveError}");
            showInfo($"删除前备份失败，因此没有删除存档。\n原因：{effectiveError}");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.BackupFailed,
                backupPath,
                BackupVerifiedReadable: false,
                CapturedDreadStreak: null,
                ProgressUpdated: false,
                HistoryWritten: false,
                DailyScoreSubmitted: false,
                SaveDeleted: false,
                BindingRemoved: false,
                MetricsFailureStage: null,
                MetricsException: null,
                ErrorMessage: effectiveError,
                BackupSourceKind: backupSourceKind,
                BackupSha256: initialBackupSha256);
        }

        logInfo(
            $"sts2_lan_connect save_compat: abandon backup created path={backupPath}, sourceKind={backupSourceKind ?? "unknown"}, bytes={initialBackupLength}, sha256={initialBackupSha256}");

        string? checkpointDirectory = Path.GetDirectoryName(backupPath);
        LanConnectSaveBackup.TryLoadCheckpoint(checkpointDirectory, saveKey, out LanConnectAbandonCheckpoint? existingCheckpoint);

        int? capturedDreadStreak = existingCheckpoint?.CapturedDreadStreak;
        bool progressUpdated = existingCheckpoint?.ProgressUpdated == true;
        bool historyWritten = existingCheckpoint?.HistoryWritten == true;
        bool dailyStepCompleted = existingCheckpoint?.DailyStepCompleted == true;
        bool dailyScoreSubmitted = existingCheckpoint?.DailyScoreSubmitted == true;
        string? metricsFailureStage = null;
        Exception? metricsException = null;

        void PersistCheckpoint(bool saveDeleted)
        {
            LanConnectSaveBackup.SaveCheckpoint(
                checkpointDirectory,
                new LanConnectAbandonCheckpoint(
                    saveKey,
                    backupPath,
                    initialBackupSha256 ?? string.Empty,
                    initialBackupLength ?? 0,
                    backupSourceKind ?? "primary",
                    capturedDreadStreak,
                    progressUpdated,
                    historyWritten,
                    dailyStepCompleted,
                    dailyScoreSubmitted,
                    saveDeleted,
                    DateTimeOffset.UtcNow));
        }

        // Phase 1: Pre-progress resolution & dreadStreak capture (ZERO side effects).
        // If any required API or dreadStreak read fails before progress is mutated, abort cleanly
        // without deleting the save or removing its binding.
        object? platform = null;
        MethodInfo? progressMethod = null;
        MethodInfo? historyMethod = null;
        bool requiresDreadStreak = false;
        string preCheckStage = "api_resolve";
        try
        {
            if (!progressUpdated || !historyWritten)
            {
                platform = getPlatform(run);
            }

            if (!progressUpdated)
            {
                progressMethod = ResolveUpdateProgressMethod(saveManager.GetType(), run);
            }

            if (!historyWritten)
            {
                historyMethod = ResolveRunHistoryEntryMethod(
                    runHistoryUtilitiesType,
                    run.GetType(),
                    platform!.GetType(),
                    out requiresDreadStreak);

                if (requiresDreadStreak && !capturedDreadStreak.HasValue)
                {
                    preCheckStage = "dread_streak";
                    // Game 0.115 resets CurrentMultiplayerDreadWinStreak inside UpdateProgressWithRunData(run, false).
                    // Capture the exact pre-reset streak before updating progress; never substitute 0 for an unknown value.
                    capturedDreadStreak = ResolveDreadStreakBeforeProgressUpdate(ascensionHelperType, run);
                }
            }
        }
        catch (Exception ex)
        {
            logError($"ERROR: Aborting safe abandon before progress update (stage={preCheckStage}): {ex}");
            showInfo($"当前游戏版本接口或连胜状态未能确认（阶段：{preCheckStage}），因此未更新进度也未删除存档。备份已保存在：\n{backupPath}");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.AbortedBeforeProgress,
                backupPath,
                BackupVerifiedReadable: true,
                CapturedDreadStreak: capturedDreadStreak,
                ProgressUpdated: progressUpdated,
                HistoryWritten: historyWritten,
                DailyScoreSubmitted: dailyScoreSubmitted,
                SaveDeleted: false,
                BindingRemoved: false,
                MetricsFailureStage: preCheckStage,
                MetricsException: ex,
                ErrorMessage: ex.Message,
                BackupSourceKind: backupSourceKind,
                BackupSha256: initialBackupSha256);
        }

        // Phase 2: Progress update (if not already completed by an earlier retry checkpoint).
        if (!progressUpdated)
        {
            try
            {
                InvokeUnwrapped(progressMethod!, saveManager, [run, false]);
                progressUpdated = true;
                PersistCheckpoint(saveDeleted: false);
            }
            catch (Exception ex)
            {
                logError($"ERROR: Failed to update progress during safe abandon (stage=progress_update): {ex}");
                showInfo($"进度更新失败，因此未删除存档或解除绑定。备份已保存在：\n{backupPath}");
                return new LanConnectAbandonRunResult(
                    LanConnectAbandonRunStatus.ProgressFailed,
                    backupPath,
                    BackupVerifiedReadable: true,
                    CapturedDreadStreak: capturedDreadStreak,
                    ProgressUpdated: false,
                    HistoryWritten: historyWritten,
                    DailyScoreSubmitted: dailyScoreSubmitted,
                    SaveDeleted: false,
                    BindingRemoved: false,
                    MetricsFailureStage: "progress_update",
                    MetricsException: ex,
                    ErrorMessage: ex.Message,
                    BackupSourceKind: backupSourceKind,
                    BackupSha256: initialBackupSha256);
            }
        }

        // Phase 3: Run history & daily score (skipped if already recorded in checkpoint).
        // Progress has already been recorded once; if history/daily throws, log explicit stage and
        // continue to delete with verified backup preserved so retries do not double-count progress.
        string postProgressStage = "run_history";
        try
        {
            if (!historyWritten)
            {
                object[] historyArgs = requiresDreadStreak
                    ? [run, false, true, capturedDreadStreak!.Value, platform!]
                    : [run, false, true, platform!];
                InvokeUnwrapped(historyMethod!, instance: null, historyArgs);
                historyWritten = true;
                PersistCheckpoint(saveDeleted: false);
            }

            if (!dailyStepCompleted)
            {
                postProgressStage = "daily_score";
                dailyScoreSubmitted = uploadDailyScore(run);
                dailyStepCompleted = true;
                PersistCheckpoint(saveDeleted: false);
            }
        }
        catch (Exception ex)
        {
            metricsFailureStage = postProgressStage;
            metricsException = ex;
            logError($"ERROR: Failed to upload run history/metrics (stage={postProgressStage}): {ex}");
        }

        // Phase 4: Delete current multiplayer run save (checkpoint preserved if delete fails).
        try
        {
            deleteCurrentRun();
            PersistCheckpoint(saveDeleted: true);
        }
        catch (Exception ex)
        {
            logError($"ERROR: Failed to delete multiplayer save after backup: {ex}");
            showInfo($"存档删除失败；备份仍保留在：\n{backupPath}");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.DeleteFailed,
                backupPath,
                BackupVerifiedReadable: true,
                CapturedDreadStreak: capturedDreadStreak,
                ProgressUpdated: progressUpdated,
                HistoryWritten: historyWritten,
                DailyScoreSubmitted: dailyScoreSubmitted,
                SaveDeleted: false,
                BindingRemoved: false,
                MetricsFailureStage: metricsFailureStage,
                MetricsException: metricsException,
                ErrorMessage: ex.Message,
                BackupSourceKind: backupSourceKind,
                BackupSha256: initialBackupSha256);
        }

        // Phase 5: Remove save-room binding safely (never let config write error escape after delete).
        bool removedBinding = false;
        Exception? unbindException = null;
        try
        {
            removedBinding = removeSaveRoomBinding(saveKey);
        }
        catch (Exception ex)
        {
            unbindException = ex;
            logError($"ERROR: Failed to remove save-room binding after save deletion (saveKey={saveKey}): {ex}");
        }

        if (unbindException != null)
        {
            logWarn(
                $"sts2_lan_connect save_compat: abandon deleted save but binding cleanup failed saveKey={saveKey}, backupPath={backupPath}, error={unbindException.Message}");
            refreshUi();
            showInfo(
                $"多人存档已删除，但本地房间绑定清理失败（{unbindException.Message}）。\n" +
                $"可稍后重新打开界面或手动清理配置，无需重复放弃进度。删除前备份保存在：\n{backupPath}");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.CompletedWithUnbindError,
                backupPath,
                BackupVerifiedReadable: true,
                CapturedDreadStreak: capturedDreadStreak,
                ProgressUpdated: progressUpdated,
                HistoryWritten: historyWritten,
                DailyScoreSubmitted: dailyScoreSubmitted,
                SaveDeleted: true,
                BindingRemoved: false,
                MetricsFailureStage: metricsFailureStage ?? "unbind",
                MetricsException: metricsException ?? unbindException,
                ErrorMessage: unbindException.Message,
                BackupSourceKind: backupSourceKind,
                BackupSha256: initialBackupSha256);
        }

        LanConnectSaveBackup.ClearCheckpoint(checkpointDirectory, saveKey);

        if (metricsException == null)
        {
            logInfo(
                $"sts2_lan_connect save_compat: abandon completed removedBinding={removedBinding}, saveKey={saveKey}, backupPath={backupPath}, dreadStreak={capturedDreadStreak?.ToString() ?? "n/a"}");
            refreshUi();
            showInfo($"多人存档已放弃。删除前备份保存在：\n{backupPath}");
            return new LanConnectAbandonRunResult(
                LanConnectAbandonRunStatus.Completed,
                backupPath,
                BackupVerifiedReadable: true,
                CapturedDreadStreak: capturedDreadStreak,
                ProgressUpdated: progressUpdated,
                HistoryWritten: historyWritten,
                DailyScoreSubmitted: dailyScoreSubmitted,
                SaveDeleted: true,
                BindingRemoved: removedBinding,
                MetricsFailureStage: null,
                MetricsException: null,
                ErrorMessage: null,
                BackupSourceKind: backupSourceKind,
                BackupSha256: initialBackupSha256);
        }

        logWarn(
            $"sts2_lan_connect save_compat: abandon completed with metrics error stage={metricsFailureStage}, progressUpdated={progressUpdated}, historyWritten={historyWritten}, removedBinding={removedBinding}, saveKey={saveKey}, backupPath={backupPath}");
        refreshUi();
        showInfo($"多人存档已放弃，但历史记录或进度上报出现异常（阶段：{metricsFailureStage}，详见日志）。删除前备份保存在：\n{backupPath}");
        return new LanConnectAbandonRunResult(
            LanConnectAbandonRunStatus.CompletedWithMetricsError,
            backupPath,
            BackupVerifiedReadable: true,
            CapturedDreadStreak: capturedDreadStreak,
            ProgressUpdated: progressUpdated,
            HistoryWritten: historyWritten,
            DailyScoreSubmitted: dailyScoreSubmitted,
            SaveDeleted: true,
            BindingRemoved: removedBinding,
            MetricsFailureStage: metricsFailureStage,
            MetricsException: metricsException,
            ErrorMessage: metricsException.Message,
            BackupSourceKind: backupSourceKind,
            BackupSha256: initialBackupSha256);
    }

    internal static bool TryCompletePendingAbandonUnbind(
        string backupDirectory,
        string saveKey,
        Func<string, bool> removeSaveRoomBinding,
        out string error)
    {
        error = string.Empty;
        if (!LanConnectSaveBackup.TryLoadCheckpoint(backupDirectory, saveKey, out LanConnectAbandonCheckpoint? checkpoint)
            || checkpoint == null
            || !checkpoint.SaveDeleted)
        {
            return false;
        }

        try
        {
            _ = removeSaveRoomBinding(saveKey);
            LanConnectSaveBackup.ClearCheckpoint(backupDirectory, saveKey);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static void UpdateProgressWithAbandonedRun(object saveManager, object run)
    {
        MethodInfo method = ResolveUpdateProgressMethod(saveManager.GetType(), run);
        InvokeUnwrapped(method, saveManager, [run, false]);
    }

    internal static MethodInfo ResolveUpdateProgressMethod(Type saveManagerType, object run)
    {
        // 0.113 changed the return type from void to PostRunProgressUpdateResult.
        // Resolve the unchanged arguments at runtime so either ABI can record a loss.
        return saveManagerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SingleOrDefault(candidate =>
            {
                ParameterInfo[] parameters = candidate.GetParameters();
                return candidate.Name == "UpdateProgressWithRunData"
                    && parameters.Length == 2
                    && parameters[0].ParameterType.IsInstanceOfType(run)
                    && parameters[1].ParameterType == typeof(bool);
            }) ?? throw new MissingMethodException(saveManagerType.FullName, "UpdateProgressWithRunData");
    }

    internal static MethodInfo ResolveRunHistoryEntryMethod(
        Type runHistoryUtilitiesType,
        Type runType,
        Type platformType,
        out bool requiresDreadStreak)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo[] candidates = runHistoryUtilitiesType.GetMethods(flags)
            .Where(static candidate => candidate.Name == "CreateRunHistoryEntry")
            .ToArray();

        // 0.115+ signature: CreateRunHistoryEntry(SerializableRun, bool, bool, int dreadStreak, PlatformType)
        MethodInfo? fiveArg = candidates.SingleOrDefault(candidate =>
        {
            ParameterInfo[] p = candidate.GetParameters();
            return p.Length == 5
                && p[0].ParameterType.IsAssignableFrom(runType)
                && p[1].ParameterType == typeof(bool)
                && p[2].ParameterType == typeof(bool)
                && p[3].ParameterType == typeof(int)
                && p[4].ParameterType.IsAssignableFrom(platformType);
        });
        if (fiveArg != null)
        {
            requiresDreadStreak = true;
            return fiveArg;
        }

        // 0.113/0.114 signature: CreateRunHistoryEntry(SerializableRun, bool, bool, PlatformType)
        MethodInfo? fourArg = candidates.SingleOrDefault(candidate =>
        {
            ParameterInfo[] p = candidate.GetParameters();
            return p.Length == 4
                && p[0].ParameterType.IsAssignableFrom(runType)
                && p[1].ParameterType == typeof(bool)
                && p[2].ParameterType == typeof(bool)
                && p[3].ParameterType.IsAssignableFrom(platformType);
        });
        if (fourArg != null)
        {
            requiresDreadStreak = false;
            return fourArg;
        }

        requiresDreadStreak = false;
        throw new MissingMethodException(runHistoryUtilitiesType.FullName, "CreateRunHistoryEntry");
    }

    internal static int ResolveDreadStreakBeforeProgressUpdate(
        Type ascensionHelperType,
        object run)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo? getDreadStreak = ascensionHelperType.GetMethods(flags)
            .SingleOrDefault(candidate =>
            {
                ParameterInfo[] p = candidate.GetParameters();
                return candidate.Name == "GetDreadStreak"
                    && p.Length == 1
                    && p[0].ParameterType.IsInstanceOfType(run)
                    && candidate.ReturnType == typeof(int);
            });
        if (getDreadStreak == null)
        {
            throw new MissingMethodException(ascensionHelperType.FullName, "GetDreadStreak");
        }

        object? value = InvokeUnwrapped(getDreadStreak, instance: null, [run]);
        if (value is not int streak)
        {
            throw new InvalidOperationException(
                $"{ascensionHelperType.FullName}.GetDreadStreak({run.GetType().Name}) did not return an int.");
        }

        return streak;
    }

    private static object? InvokeUnwrapped(MethodInfo method, object? instance, object?[]? args)
    {
        try
        {
            return method.Invoke(instance, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static async Task<bool> ConfirmPermanentAbandonAsync(NMultiplayerSubmenu submenu)
    {
        int? choice = await LanConnectLobbyChoiceDialog.ShowAsync(
            submenu,
            "确认永久放弃多人存档",
            "此操作会结束当前多人进度，并删除游戏使用的 current_run_mp.save。\n\n" +
            "LAN Connect 会先在 user://sts2_lan_connect/save-backups/ 创建可恢复备份；如果读取或备份失败，删除会自动取消。",
            [
                new LanConnectLobbyDialogChoice(
                    1,
                    "备份并永久放弃",
                    "先创建可恢复备份，再结束当前多人进度。",
                    Danger: true)
            ],
            "保留存档");
        return choice == 1;
    }

    private static bool TryLoadSafeCurrentRun(out SerializableRun? run, out string failureReason)
    {
        if (LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(out run, out failureReason) && run != null)
        {
            return true;
        }

        run = null;
        return false;
    }

    private static LanConnectRunBindingCoordinator<SerializableRun>.LoadResult LoadSafeRunForCoordinator()
    {
        bool success = TryLoadSafeCurrentRun(out SerializableRun? run, out string failureReason);
        return new LanConnectRunBindingCoordinator<SerializableRun>.LoadResult(success, run, failureReason);
    }

    private static void PushLoadedRunScreen(NSubmenuStack stack, NetHostGameService netService, SerializableRun run)
    {
        string mode = LanConnectMultiplayerSaveRoomBinding.GetLobbyGameMode(run);
        if (mode == "daily")
        {
            NDailyRunLoadScreen submenu = stack.GetSubmenuType<NDailyRunLoadScreen>();
            submenu.InitializeAsHost(netService, run);
            stack.Push(submenu);
            return;
        }

        if (mode == "custom")
        {
            NCustomRunLoadScreen submenuCustom = stack.GetSubmenuType<NCustomRunLoadScreen>();
            submenuCustom.InitializeAsHost(netService, run);
            stack.Push(submenuCustom);
            return;
        }

        NMultiplayerLoadGameScreen submenuStandard = stack.GetSubmenuType<NMultiplayerLoadGameScreen>();
        submenuStandard.InitializeAsHost(netService, run);
        stack.Push(submenuStandard);
    }

    private static void ShowInvalidSavePopup()
    {
        NErrorPopup? modalToCreate = NErrorPopup.Create(
            new LocString("main_menu_ui", "INVALID_SAVE_POPUP.title"),
            new LocString("main_menu_ui", "INVALID_SAVE_POPUP.description_run"),
            new LocString("main_menu_ui", "INVALID_SAVE_POPUP.dismiss"),
            showReportBugButton: true);
        if (modalToCreate != null)
        {
            NModalContainer.Instance?.Add(modalToCreate);
            NModalContainer.Instance?.ShowBackstop();
        }
    }
}
