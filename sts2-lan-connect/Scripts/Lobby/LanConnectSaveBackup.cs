using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sts2LanConnect.Scripts;

internal sealed record LanConnectAbandonCheckpoint(
    string SaveKey,
    string BackupPath,
    string BackupSha256,
    long BackupLength,
    string BackupSourceKind,
    int? CapturedDreadStreak,
    bool ProgressUpdated,
    bool HistoryWritten,
    bool DailyStepCompleted,
    bool DailyScoreSubmitted,
    bool SaveDeleted,
    DateTimeOffset UpdatedAtUtc);

internal static class LanConnectSaveBackup
{
    private static readonly JsonSerializerOptions CheckpointJsonOptions = new()
    {
        WriteIndented = true
    };

    internal static bool TryCreate(
        string sourcePath,
        string backupRoot,
        int profileId,
        DateTimeOffset timestamp,
        out string backupPath,
        out string error)
    {
        return TryCreateCore(
            sourcePath,
            backupRoot,
            profileId,
            timestamp,
            validateRecoverableBytes: null,
            out backupPath,
            out _,
            out _,
            out error);
    }

    internal static bool TryCreateRecoverableBackup(
        IReadOnlyList<(string SourceKind, string Path)> candidates,
        string backupRoot,
        int profileId,
        DateTimeOffset timestamp,
        Func<byte[], (bool Valid, string Reason)> validateRecoverableBytes,
        out string backupPath,
        out string selectedSourceKind,
        out string selectedSourcePath,
        out long backupLength,
        out string backupSha256,
        out string error)
    {
        backupPath = string.Empty;
        selectedSourceKind = string.Empty;
        selectedSourcePath = string.Empty;
        backupLength = 0;
        backupSha256 = string.Empty;
        error = string.Empty;

        if (candidates == null || candidates.Count == 0)
        {
            error = "未提供可供备份的存档路径。";
            return false;
        }

        List<string> diagnostics = [];
        foreach ((string sourceKind, string candidatePath) in candidates)
        {
            if (TryCreateCore(
                    candidatePath,
                    backupRoot,
                    profileId,
                    timestamp,
                    validateRecoverableBytes,
                    out string createdPath,
                    out long createdLength,
                    out string createdSha256,
                    out string candidateError))
            {
                backupPath = createdPath;
                selectedSourceKind = sourceKind;
                selectedSourcePath = candidatePath;
                backupLength = createdLength;
                backupSha256 = createdSha256;
                return true;
            }

            diagnostics.Add($"{sourceKind}({candidateError})");
        }

        error = $"未能找到并通过可恢复校验的存档源：{string.Join("；", diagnostics)}";
        return false;
    }

    private static bool TryCreateCore(
        string sourcePath,
        string backupRoot,
        int profileId,
        DateTimeOffset timestamp,
        Func<byte[], (bool Valid, string Reason)>? validateRecoverableBytes,
        out string backupPath,
        out long backupLength,
        out string backupSha256,
        out string error)
    {
        backupPath = string.Empty;
        backupLength = 0;
        backupSha256 = string.Empty;
        error = string.Empty;
        string candidateTarget = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                error = "当前多人存档文件不存在。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(backupRoot))
            {
                error = "备份目录不可用。";
                return false;
            }

            byte[] sourceBytes = File.ReadAllBytes(sourcePath);
            if (IsEmptyOrWhitespace(sourceBytes))
            {
                error = sourceBytes.Length == 0
                    ? "当前多人存档文件为空（0 字节），无法创建可恢复备份。"
                    : $"当前多人存档文件仅包含空白字符（{sourceBytes.Length} 字节），无法创建可恢复备份。";
                return false;
            }

            if (validateRecoverableBytes != null)
            {
                (bool valid, string reason) = validateRecoverableBytes(sourceBytes);
                if (!valid)
                {
                    error = $"存档内容未通过可恢复校验：{reason}";
                    return false;
                }
            }

            string sourceSha256 = ComputeSha256Hex(sourceBytes);
            string profileDirectory = Path.Combine(
                backupRoot,
                $"profile-{profileId.ToString(CultureInfo.InvariantCulture)}");
            Directory.CreateDirectory(profileDirectory);
            string timestampToken = timestamp.UtcDateTime.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string baseName = $"{timestampToken}-current_run_mp.save";
            candidateTarget = Path.Combine(profileDirectory, baseName);
            int collision = 1;
            while (File.Exists(candidateTarget))
            {
                candidateTarget = Path.Combine(
                    profileDirectory,
                    $"{timestampToken}-{collision.ToString(CultureInfo.InvariantCulture)}-current_run_mp.save");
                collision++;
            }

            using (FileStream output = new(candidateTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(sourceBytes, 0, sourceBytes.Length);
                output.Flush(flushToDisk: true);
            }

            if (!TryVerifyIntegrity(
                    candidateTarget,
                    sourceBytes.LongLength,
                    sourceSha256,
                    validateRecoverableBytes,
                    out string verifyError))
            {
                TryDeleteQuietly(candidateTarget);
                error = verifyError;
                return false;
            }

            backupPath = candidateTarget;
            backupLength = sourceBytes.LongLength;
            backupSha256 = sourceSha256;
            return true;
        }
        catch (Exception ex)
        {
            TryDeleteQuietly(candidateTarget);
            backupPath = string.Empty;
            backupLength = 0;
            backupSha256 = string.Empty;
            error = ex.Message;
            return false;
        }
    }

    internal static bool TryVerifyReadable(string backupPath, long? expectedLength, out string error)
    {
        return TryVerifyIntegrity(
            backupPath,
            expectedLength,
            expectedSha256: null,
            validateRecoverableBytes: null,
            out error);
    }

    internal static bool TryVerifyIntegrity(
        string backupPath,
        long? expectedLength,
        string? expectedSha256,
        Func<byte[], (bool Valid, string Reason)>? validateRecoverableBytes,
        out string error)
    {
        error = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
            {
                error = "备份文件创建后无法读取。";
                return false;
            }

            byte[] bytes = File.ReadAllBytes(backupPath);
            if (IsEmptyOrWhitespace(bytes))
            {
                error = bytes.Length == 0
                    ? "备份文件为空（0 字节），无法恢复。"
                    : $"备份文件仅包含空白字符（{bytes.Length} 字节），无法恢复。";
                return false;
            }

            if (expectedLength.HasValue && bytes.LongLength != expectedLength.Value)
            {
                error = $"备份文件长度异常（期望 {expectedLength.Value} 字节，实际 {bytes.LongLength} 字节）。";
                return false;
            }

            if (!string.IsNullOrEmpty(expectedSha256))
            {
                string actualSha256 = ComputeSha256Hex(bytes);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = "备份文件内容哈希校验失败（文件已被篡改或损坏）。";
                    return false;
                }
            }

            if (validateRecoverableBytes != null)
            {
                (bool valid, string reason) = validateRecoverableBytes(bytes);
                if (!valid)
                {
                    error = $"备份文件复验未通过可恢复校验：{reason}";
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"备份文件读取校验失败：{ex.Message}";
            return false;
        }
    }

    internal static bool IsEmptyOrWhitespace(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return true;
        }

        int start = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            start = 3;
        }

        if (start >= bytes.Length)
        {
            return true;
        }

        for (int i = start; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n')
            {
                return false;
            }
        }

        return true;
    }

    internal static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static string GetCheckpointPath(string directory, string saveKey)
    {
        string keyHash = ComputeSha256Hex(Encoding.UTF8.GetBytes(saveKey))[..16];
        return Path.Combine(directory, $".abandon-state-{keyHash}.json");
    }

    internal static bool TryLoadCheckpoint(string? directory, string saveKey, out LanConnectAbandonCheckpoint? checkpoint)
    {
        checkpoint = null;
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(saveKey))
        {
            return false;
        }

        try
        {
            string path = GetCheckpointPath(directory, saveKey);
            if (!File.Exists(path))
            {
                return false;
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            LanConnectAbandonCheckpoint? parsed = JsonSerializer.Deserialize<LanConnectAbandonCheckpoint>(json, CheckpointJsonOptions);
            if (parsed == null || !string.Equals(parsed.SaveKey, saveKey, StringComparison.Ordinal))
            {
                return false;
            }

            checkpoint = parsed;
            return true;
        }
        catch
        {
            checkpoint = null;
            return false;
        }
    }

    internal static void SaveCheckpoint(string? directory, LanConnectAbandonCheckpoint checkpoint)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            string path = GetCheckpointPath(directory, checkpoint.SaveKey);
            string tempPath = path + ".tmp";
            string json = JsonSerializer.Serialize(checkpoint, CheckpointJsonOptions);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Checkpoint persistence is best-effort; caller still proceeds with explicit in-memory state.
        }
    }

    internal static void ClearCheckpoint(string? directory, string saveKey)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(saveKey))
        {
            return;
        }

        TryDeleteQuietly(GetCheckpointPath(directory, saveKey));
    }

    private static void TryDeleteQuietly(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
