using PKHeX.Core;
using PokemonManager.Core;
using Xunit;

namespace PokemonManager.Tests;

public sealed class SaveVerifyTests : IDisposable
{
    private readonly TestSaves _saves = new();

    public void Dispose()
    {
        SaveLibrary.AfterWriteForTests = null;
        _saves.Dispose();
    }

    [Fact]
    public void ASaveThatDoesntReadBackIsPutBackFromItsBackup()
    {
        var entry = _saves.Create(GameVersion.E, "Pokemon - Emerald Version (USA, Europe).sav", "MAY");
        var before = File.ReadAllBytes(entry.Path);
        entry.Sav.SetBoxSlotAtIndex(TestSaves.Make(entry.Sav, Species.Mudkip), 0);

        // the card hands back something else than was written
        SaveLibrary.AfterWriteForTests = path =>
        {
            var data = File.ReadAllBytes(path);
            data[0x1000] ^= 0xFF;
            File.WriteAllBytes(path, data);
        };
        var ex = Assert.Throws<IOException>(() => _saves.Library.Write(entry));
        Assert.Contains("backup was put back", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(entry.Path));
    }

    [Fact]
    public void ASaveThatReadsBackIsKept()
    {
        var entry = _saves.Create(GameVersion.FR, "Pokemon - FireRed Version (USA).sav", "RED");
        entry.Sav.SetBoxSlotAtIndex(TestSaves.Make(entry.Sav, Species.Charmander), 0);
        _saves.Library.Write(entry);
        var again = SaveLibrary.Load(entry.Path);
        Assert.NotNull(again);
        Assert.Equal((ushort)Species.Charmander, again.Sav.GetBoxSlotAtIndex(0).Species);
    }

    [Fact]
    public void ADamagedPokemonIsNotOverwrittenByATransferIn()
    {
        var entry = _saves.Create(GameVersion.E, "Pokemon - Emerald Version (USA, Europe).sav", "JUNIPER");
        var growlithe = TestSaves.Make(entry.Sav, Species.Growlithe, 20);
        growlithe.PID = 0x31B774B1;
        growlithe.RefreshChecksum();
        entry.Sav.SetBoxSlotAtIndex(growlithe, 0, 0);
        _saves.Library.Write(entry);
        // the PID's low half lost, as in a save from a player's handheld: the record decrypts to nothing valid
        ZeroPidLowHalf(entry.Path, 0x31B774B1);
        entry = _saves.Reload(entry.Path);
        Assert.True(SlotRef.IsDamaged(entry.Sav.GetBoxSlotAtIndex(0, 0)));

        Assert.Equal(new SlotRef(0, 1), SlotRef.FirstEmptyBoxSlot(entry.Sav));
        new SlotRef(0, 1).Set(entry.Sav, TestSaves.Make(entry.Sav, Species.Pikachu, 10));
        _saves.Library.Write(entry);
        var again = _saves.Reload(entry.Path).Sav;
        Assert.Equal(0x31B70000u, again.GetBoxSlotAtIndex(0, 0).PID); // still there to recover
        Assert.Equal((ushort)Species.Pikachu, again.GetBoxSlotAtIndex(0, 1).Species);
    }

    /// <summary>Zeroes the low 16 bits of a PID in the file and fixes that section's checksum, as the game would have.</summary>
    private static void ZeroPidLowHalf(string path, uint pid)
    {
        var d = File.ReadAllBytes(path);
        for (int i = 0; i + 4 <= d.Length; i += 4)
        {
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(i)) != pid)
                continue;
            d[i] = d[i + 1] = 0;
            int section = i & ~0xFFF;
            int id = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(section + 0xFF4));
            int length = id switch { 0 => 3884, 4 => 3848, 13 => 2000, _ => 3968 };
            uint sum = 0;
            for (int j = 0; j < length; j += 4)
                sum += System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(section + j));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(section + 0xFF6), (ushort)((sum >> 16) + (sum & 0xFFFF)));
        }
        File.WriteAllBytes(path, d);
    }

    [Fact]
    public void ManyChangesInOneRunKeepTheBackupFromBeforeIt()
    {
        var entry = _saves.Create(GameVersion.E, "Pokemon - Emerald Version (USA, Europe).sav", "JUNIPER");
        var library = new SaveLibrary(Path.Combine(_saves.Dir, "FewBackups"), backupsToKeep: 3);
        // a backup an earlier run of the pak made
        var dir = Path.Combine(library.BackupDir, SaveLibrary.FolderName(entry.Sav));
        Directory.CreateDirectory(dir);
        var earlier = Path.Combine(dir, "Pokemon - Emerald Version (USA, Europe).20261205-095953.sav");
        File.Copy(entry.Path, earlier);
        File.SetLastWriteTimeUtc(earlier, DateTime.UtcNow.AddHours(-1));

        for (int i = 0; i < 6; i++)
        {
            entry.Sav.SetBoxSlotAtIndex(TestSaves.Make(entry.Sav, Species.Zigzagoon, 5 + i), 0, i);
            File.SetLastWriteTimeUtc(entry.Path, DateTime.UtcNow.AddMinutes(i));
            library.Write(entry);
        }

        var left = Directory.GetFiles(dir);
        Assert.Contains(earlier, left);
        Assert.Equal(4, left.Length); // the newest 3, and the one from before this run
    }

    [Theory]
    [InlineData(GameVersion.C, 0x9E, 0xB5, 0xBD)]
    [InlineData(GameVersion.E, 121, 121, 132)]
    [InlineData(GameVersion.Pt, 137, 137, 148)]
    [InlineData(GameVersion.B2, 137, 137, 148)]
    public void EveryMailItemIsRecognisedAndNothingElse(GameVersion version, int single, int first, int last)
    {
        var sav = BlankSaveFile.Get(version, "ASH", LanguageID.English);
        var pk = TestSaves.Make(sav, Species.Jynx, 30);
        for (int item = 1; item < 0x200 && item <= sav.MaxItemID; item++)
        {
            pk.HeldItem = item;
            bool mail = Names.Item(item, pk.Context).Contains("Mail", StringComparison.OrdinalIgnoreCase);
            Assert.True(mail == TransferService.HoldsMail(pk), $"{version} item {item} ({Names.Item(item, pk.Context)})");
        }
        pk.HeldItem = single;
        Assert.True(TransferService.HoldsMail(pk));
        pk.HeldItem = first;
        Assert.True(TransferService.HoldsMail(pk));
        pk.HeldItem = last;
        Assert.True(TransferService.HoldsMail(pk));
    }

    [Fact]
    public void APokemonHoldingMailIsNotTransferred()
    {
        var fireRed = _saves.Create(GameVersion.FR, "Pokemon - FireRed Version (USA).sav", "STEFFEN");
        var emerald = _saves.Create(GameVersion.E, "Pokemon - Emerald Version (USA, Europe).sav", "JUNIPER");
        var jynx = TestSaves.Make(fireRed.Sav, Species.Jynx, 30, heldItem: 122); // Harbor Mail
        fireRed.Sav.SetBoxSlotAtIndex(jynx, 0, 0);
        var result = TransferService.Prepare(fireRed.Sav.GetBoxSlotAtIndex(0, 0), emerald.Sav, allowUnofficial: false, out _);
        Assert.False(result.Ok);
        Assert.Contains("holding Mail", result.Message);
    }

    [Theory]
    [InlineData(GameVersion.C)]
    [InlineData(GameVersion.E)]
    [InlineData(GameVersion.Pt)]
    [InlineData(GameVersion.B2)]
    public void PokemonGoToTheBoxLastOpenThenTheNextRoundToBox1(GameVersion version)
    {
        var sav = BlankSaveFile.Get(version, "ASH", LanguageID.English);
        sav.CurrentBox = 3;
        Assert.Equal(new SlotRef(3, 0), SlotRef.FirstEmptyBoxSlot(sav));

        // the last box open and full: round to Box 1
        int last = sav.BoxCount - 1;
        sav.CurrentBox = last;
        for (int slot = 0; slot < sav.BoxSlotCount; slot++)
            sav.SetBoxSlotAtIndex(TestSaves.Make(sav, Species.Pikachu, 5), last, slot);
        Assert.Equal(new SlotRef(0, 0), SlotRef.FirstEmptyBoxSlot(sav));
    }
}
