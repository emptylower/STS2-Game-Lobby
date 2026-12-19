using System.Text;
using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby;

public sealed class LanConnectSaveBackupTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "sts2-lan-connect-backup-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void CreatesProfileScopedNonOverwritingBackup()
    {
        Directory.CreateDirectory(_tempDirectory);
        string source = Path.Combine(_tempDirectory, "current_run_mp.save");
        File.WriteAllText(source, "save-content");
        string backupRoot = Path.Combine(_tempDirectory, "backups");
        DateTimeOffset timestamp = new(2026, 7, 25, 1, 2, 3, 456, TimeSpan.Zero);

        Assert.True(LanConnectSaveBackup.TryCreate(source, backupRoot, 7, timestamp, out string first, out string firstError), firstError);
        Assert.True(LanConnectSaveBackup.TryCreate(source, backupRoot, 7, timestamp, out string second, out string secondError), secondError);

        Assert.NotEqual(first, second);
        Assert.Equal("save-content", File.ReadAllText(first));
        Assert.Equal("save-content", File.ReadAllText(second));
        Assert.Contains("profile-7", first);
    }

    [Fact]
    public void MissingSourceFailsWithoutCreatingBackup()
    {
        Assert.False(LanConnectSaveBackup.TryCreate(
            Path.Combine(_tempDirectory, "missing.save"),
            Path.Combine(_tempDirectory, "backups"),
            1,
            DateTimeOffset.UtcNow,
            out string backupPath,
            out string error));

        Assert.Empty(backupPath);
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t")]
    [InlineData("\uFEFF  \r\n")]
    public void EmptyOrWhitespaceSourceIsRejectedByTryCreateAndTryVerifyReadable(string content)
    {
        Directory.CreateDirectory(_tempDirectory);
        string source = Path.Combine(_tempDirectory, "empty_or_blank.save");
        File.WriteAllBytes(source, Encoding.UTF8.GetBytes(content));
        string backupRoot = Path.Combine(_tempDirectory, "backups");

        Assert.False(LanConnectSaveBackup.TryCreate(
            source, backupRoot, 2, DateTimeOffset.UtcNow, out string backupPath, out string createError));
        Assert.Empty(backupPath);
        Assert.NotEmpty(createError);

        Assert.False(LanConnectSaveBackup.TryVerifyReadable(source, expectedLength: null, out string readError));
        Assert.NotEmpty(readError);
    }

    [Fact]
    public void IntegrityVerificationDetectsZeroTruncationPartialTruncationAndSameLengthRewrite()
    {
        Directory.CreateDirectory(_tempDirectory);
        string source = Path.Combine(_tempDirectory, "current_run_mp.save");
        byte[] original = [0x41, 0x42, 0x43, 0x44];
        File.WriteAllBytes(source, original);
        string backupRoot = Path.Combine(_tempDirectory, "backups");
        string expectedSha = LanConnectSaveBackup.ComputeSha256Hex(original);

        Assert.True(LanConnectSaveBackup.TryCreate(
            source, backupRoot, 3, DateTimeOffset.UtcNow, out string backupPath, out string createError), createError);
        Assert.True(LanConnectSaveBackup.TryVerifyIntegrity(
            backupPath, original.LongLength, expectedSha, validateRecoverableBytes: null, out _));

        // 1. Truncate to zero
        File.WriteAllBytes(backupPath, []);
        Assert.False(LanConnectSaveBackup.TryVerifyReadable(backupPath, expectedLength: null, out _));
        Assert.False(LanConnectSaveBackup.TryVerifyIntegrity(backupPath, original.LongLength, expectedSha, null, out _));

        // 2. Non-empty truncation
        File.WriteAllBytes(backupPath, original[..2]);
        Assert.False(LanConnectSaveBackup.TryVerifyIntegrity(backupPath, original.LongLength, expectedSha, null, out _));

        // 3. Same-length rewrite
        File.WriteAllBytes(backupPath, [0x44, 0x43, 0x42, 0x41]);
        Assert.False(LanConnectSaveBackup.TryVerifyIntegrity(backupPath, original.LongLength, expectedSha, null, out _));

        // 4. Missing file
        File.Delete(backupPath);
        Assert.False(LanConnectSaveBackup.TryVerifyIntegrity(backupPath, original.LongLength, expectedSha, null, out _));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("corrupt")]
    [InlineData("missing")]
    public void RecoverableBackupFallsBackFromBadPrimaryToValidGameBackup(string primaryVariant)
    {
        Directory.CreateDirectory(_tempDirectory);
        string primary = Path.Combine(_tempDirectory, "current_run_mp.save");
        string secondary = primary + ".backup";
        string validPayload = "{\"valid\":true,\"seed\":\"FALLBACK\"}";
        File.WriteAllText(secondary, validPayload);

        switch (primaryVariant)
        {
            case "empty":
                File.WriteAllText(primary, string.Empty);
                break;
            case "whitespace":
                File.WriteAllText(primary, " \n\t");
                break;
            case "corrupt":
                File.WriteAllText(primary, "{\"valid\":false}");
                break;
            case "missing":
                break;
        }

        bool ok = LanConnectSaveBackup.TryCreateRecoverableBackup(
            [("primary", primary), ("game_backup", secondary)],
            Path.Combine(_tempDirectory, "backups"),
            profileId: 9,
            DateTimeOffset.UtcNow,
            bytes => Encoding.UTF8.GetString(bytes) == validPayload
                ? (true, string.Empty)
                : (false, "invalid_payload"),
            out string backupPath,
            out string selectedSourceKind,
            out string selectedSourcePath,
            out long backupLength,
            out string backupSha256,
            out string error);

        Assert.True(ok, error);
        Assert.Equal("game_backup", selectedSourceKind);
        Assert.Equal(secondary, selectedSourcePath);
        Assert.Equal(Encoding.UTF8.GetByteCount(validPayload), backupLength);
        Assert.Equal(validPayload, File.ReadAllText(backupPath));
        Assert.Equal(LanConnectSaveBackup.ComputeSha256Hex(Encoding.UTF8.GetBytes(validPayload)), backupSha256);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
