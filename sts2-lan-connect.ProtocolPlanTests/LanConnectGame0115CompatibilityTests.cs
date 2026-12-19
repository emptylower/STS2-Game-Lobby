using System.Reflection;
using System.Text;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.ProtocolPlanTests;

public sealed class LanConnectGame0115CompatibilityTests
{
    [Fact]
    public void Production_model_port_previews_normal_single_upgrade_and_multi_upgrade_cards_without_mutating_canonical_models()
    {
        LanConnectTestModelDb.EnsureRegistered(typeof(StrikeIronclad), typeof(DingyDagger));
        LanConnectProductionModelDbPort port = new();

        CardModel canonicalStrike = ModelDb.Card<StrikeIronclad>();
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);
        Assert.Equal(1, port.GetSupportedCardUpgradeLevel(canonicalStrike));

        // Normal (unupgraded) preview copy
        CardModel strike0 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalStrike, 0));
        Assert.NotSame(canonicalStrike, strike0);
        Assert.Equal(0, strike0.CurrentUpgradeLevel);
        Assert.False(strike0.IsUpgraded);
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);

        // Single-level upgraded preview copy
        CardModel strike1 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalStrike, 1));
        Assert.NotSame(canonicalStrike, strike1);
        Assert.Equal(1, strike1.CurrentUpgradeLevel);
        Assert.True(strike1.IsUpgraded);
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);

        // Multi-level upgraded preview copy (DingyDagger supports multi-level upgrades)
        CardModel canonicalDagger = ModelDb.Card<DingyDagger>();
        Assert.True(port.GetSupportedCardUpgradeLevel(canonicalDagger) > 1);
        CardModel dagger3 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalDagger, 3));
        Assert.NotSame(canonicalDagger, dagger3);
        Assert.Equal(3, dagger3.CurrentUpgradeLevel);
        Assert.True(dagger3.IsUpgraded);
        Assert.Equal(0, canonicalDagger.CurrentUpgradeLevel);
    }

    [Fact]
    public void Production_RunHistoryUtilities_resolves_current_game_signature_dynamically()
    {
        MethodInfo resolved = LanConnectMultiplayerSaveCompatibility.ResolveRunHistoryEntryMethod(
            typeof(RunHistoryUtilities),
            typeof(SerializableRun),
            typeof(PlatformType),
            out bool requiresDreadStreak);

        Assert.Equal("CreateRunHistoryEntry", resolved.Name);
        int expectedParamCount = requiresDreadStreak ? 5 : 4;
        Assert.Equal(expectedParamCount, resolved.GetParameters().Length);
    }

    [Theory]
    [InlineData("good", "primary")]
    [InlineData("empty", "game_backup")]
    [InlineData("blank", "game_backup")]
    [InlineData("missing", "game_backup")]
    [InlineData("mismatched", "game_backup")]
    public void Recoverable_backup_validates_real_SerializableRun_and_falls_back_to_game_backup_when_primary_is_unrecoverable(
        string primaryVariant,
        string expectedSourceKind)
    {
        SerializableRun run = CreateTwoPlayerSerializableRun("SEED-RECOVER-53");
        string validJson = SerializeRun(run);
        string mismatchedJson = SerializeRun(CreateTwoPlayerSerializableRun("OTHER-RUN-SEED"));

        DirectoryInfo temp = Directory.CreateTempSubdirectory("sts2-53-recover-");
        try
        {
            string primary = Path.Combine(temp.FullName, "current_run_mp.save");
            string secondary = primary + ".backup";
            File.WriteAllText(secondary, validJson, Encoding.UTF8);

            switch (primaryVariant)
            {
                case "good":
                    File.WriteAllText(primary, validJson, Encoding.UTF8);
                    break;
                case "empty":
                    File.WriteAllText(primary, string.Empty, Encoding.UTF8);
                    break;
                case "blank":
                    File.WriteAllText(primary, " \n\t", Encoding.UTF8);
                    break;
                case "mismatched":
                    File.WriteAllText(primary, mismatchedJson, Encoding.UTF8);
                    break;
                case "missing":
                    break;
            }

            bool created = LanConnectSaveBackup.TryCreateRecoverableBackup(
                [("primary", primary), ("game_backup", secondary)],
                Path.Combine(temp.FullName, "save-backups"),
                profileId: 17,
                DateTimeOffset.UnixEpoch,
                bytes => LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, run),
                out string backupPath,
                out string selectedSourceKind,
                out _,
                out long backupLength,
                out string backupSha256,
                out string error);

            Assert.True(created, error);
            Assert.Equal(expectedSourceKind, selectedSourceKind);
            Assert.Equal(new FileInfo(secondary).Length, backupLength);
            Assert.True(LanConnectSaveBackup.TryVerifyIntegrity(
                backupPath,
                backupLength,
                backupSha256,
                bytes => LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, run),
                out string verifyError), verifyError);
            Assert.Equal(validJson, File.ReadAllText(backupPath, Encoding.UTF8));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void Recoverable_backup_rejects_when_both_primary_and_game_backup_are_unrecoverable()
    {
        SerializableRun run = CreateTwoPlayerSerializableRun("SEED-UNRECOVERABLE");
        DirectoryInfo temp = Directory.CreateTempSubdirectory("sts2-53-unrec-");
        try
        {
            string primary = Path.Combine(temp.FullName, "current_run_mp.save");
            string secondary = primary + ".backup";
            File.WriteAllText(primary, " \n\t", Encoding.UTF8);
            File.WriteAllText(secondary, string.Empty, Encoding.UTF8);

            bool created = LanConnectSaveBackup.TryCreateRecoverableBackup(
                [("primary", primary), ("game_backup", secondary)],
                Path.Combine(temp.FullName, "save-backups"),
                profileId: 17,
                DateTimeOffset.UnixEpoch,
                bytes => LanConnectMultiplayerSaveRoomBinding.ValidateRecoverableSaveBytes(bytes, run),
                out string backupPath,
                out _,
                out _,
                out _,
                out _,
                out string error);

            Assert.False(created);
            Assert.Empty(backupPath);
            Assert.NotEmpty(error);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static SerializableRun CreateTwoPlayerSerializableRun(string seed)
    {
        ModelId ironcladId = (ModelId)Activator.CreateInstance(
            typeof(ModelId),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            ["CHARACTER", "IRONCLAD"],
            null)!;

        return new SerializableRun
        {
            SchemaVersion = 1,
            StartTime = 1700000000L,
            SaveTime = 1700000123L,
            CurrentActIndex = 1,
            Ascension = 2,
            PlatformType = PlatformType.None,
            SerializableOdds = new(),
            SerializableRng = new() { Seed = seed },
            SerializableSharedRelicGrabBag = new(),
            Players =
            [
                new SerializablePlayer
                {
                    NetId = 101UL,
                    CharacterId = ironcladId,
                    CurrentHp = 80,
                    MaxHp = 80,
                    MaxEnergy = 3,
                    Rng = new(),
                    Odds = new(),
                    RelicGrabBag = new(),
                    ExtraFields = new(),
                    UnlockState = new()
                },
                new SerializablePlayer
                {
                    NetId = 102UL,
                    CharacterId = ironcladId,
                    CurrentHp = 75,
                    MaxHp = 80,
                    MaxEnergy = 3,
                    Rng = new(),
                    Odds = new(),
                    RelicGrabBag = new(),
                    ExtraFields = new(),
                    UnlockState = new()
                }
            ]
        };
    }

    private static string SerializeRun(SerializableRun run)
    {
        Type utilityType = typeof(SerializableRun).Assembly.GetType("MegaCrit.Sts2.Core.Saves.JsonSerializationUtility", true)!;
        MethodInfo toJson = utilityType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Single(static m => m.Name == "ToJson" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(typeof(SerializableRun));
        return (string)toJson.Invoke(null, [run])!;
    }
}
