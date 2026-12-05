using PKHeX.Core;
using PokemonManager.Core;
using Xunit;

namespace PokemonManager.Tests;

public sealed class PartyTransferTests : IDisposable
{
    private readonly TestSaves _saves = new();

    public void Dispose() => _saves.Dispose();

    /// <summary>A save made in a Pokémon Center (FireRed: Indigo Plateau, Emerald: Ever Grande City), or outside one.</summary>
    private SaveEntry Gen3(GameVersion version, string trainer, bool inCenter)
    {
        var entry = _saves.Create(version, $"{version}.sav", trainer);
        var sav = (SAV3)entry.Sav;
        TestSaves.Progress(sav); // past the point where the games can link
        (sav.Large[4], sav.Large[5]) = !inCenter ? ((byte)0, (byte)0) : version is GameVersion.FR or GameVersion.LG ? ((byte)13, (byte)1) : ((byte)16, (byte)10);
        sav.SetPartySlotAtIndex(TestSaves.Make(sav, Species.Pikachu, 20), 0);
        return entry;
    }

    [Fact]
    public void APokemonSentToAGameSavedInAPokemonCenterJoinsItsParty()
    {
        var fireRed = Gen3(GameVersion.FR, "STEFFEN", inCenter: true);
        var emerald = Gen3(GameVersion.E, "JUNIPER", inCenter: true);
        fireRed.Sav.SetBoxSlotAtIndex(TestSaves.Make(fireRed.Sav, Species.Electabuzz, 30), 0, 0);

        var result = TransferService.Transfer(fireRed, new SlotRef(0, 0), emerald, TransferMode.Move, false, out var placed);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(SlotRef.Party(1), placed);
        Assert.Equal(2, emerald.Sav.PartyCount);
        var electabuzz = (PK3)emerald.Sav.GetPartySlotAtIndex(1);
        Assert.Equal((ushort)Species.Electabuzz, electabuzz.Species);
        Assert.True(electabuzz.Stat_HPMax > 0 && electabuzz.Stat_HPCurrent == electabuzz.Stat_HPMax);
        Assert.Equal(-1, electabuzz.HeldMailID); // no letter
    }

    [Fact]
    public void OutsideAPokemonCenterItGoesToThePc()
    {
        var fireRed = Gen3(GameVersion.FR, "STEFFEN", inCenter: true);
        var emerald = Gen3(GameVersion.E, "JUNIPER", inCenter: false);
        fireRed.Sav.SetBoxSlotAtIndex(TestSaves.Make(fireRed.Sav, Species.Electabuzz, 30), 0, 0);

        Assert.True(TransferService.Transfer(fireRed, new SlotRef(0, 0), emerald, TransferMode.Move, false, out var placed).Ok);
        Assert.False(placed.IsParty);
        Assert.Equal(1, emerald.Sav.PartyCount);
    }

    [Fact]
    public void MailGoesAlongWithItsLetterIntoTheParty()
    {
        var fireRed = (SAV3)Gen3(GameVersion.FR, "STEFFEN", inCenter: true).Sav;
        var source = _saves.Reload(Path.Combine(_saves.Dir, "FR.sav"));
        fireRed = (SAV3)source.Sav;
        TestSaves.Progress(fireRed);
        var emerald = Gen3(GameVersion.E, "JUNIPER", inCenter: true);
        (fireRed.Large[4], fireRed.Large[5]) = ((byte)13, (byte)1);
        fireRed.SetPartySlotAtIndex(TestSaves.Make(fireRed, Species.Pikachu, 20), 0);

        // a party Jynx holding Harbor Mail with a letter in the party's second letter
        var letter = Gen3Mail.Blank((PK3)TestSaves.Make(fireRed, Species.Jynx, 30, heldItem: 122));
        letter[0] = 0x34; letter[1] = 0x12; // a word of its message
        Gen3Mail.Write(fireRed, 1, letter);
        var jynx = (PK3)TestSaves.Make(fireRed, Species.Jynx, 30, heldItem: 122);
        jynx.HeldMailID = 1;
        fireRed.SetPartySlotAtIndex(jynx, 1);
        Assert.NotNull(Gen3Mail.Read(fireRed, (PK3)fireRed.GetPartySlotAtIndex(1)));

        var result = TransferService.Transfer(source, SlotRef.Party(1), emerald, TransferMode.Move, false, out var placed);
        Assert.True(result.Ok, result.Message);
        Assert.True(placed.IsParty);

        _saves.Library.Write(emerald);
        var received = (PK3)_saves.Reload(emerald.Path).Sav.GetPartySlotAtIndex(placed.Slot);
        var d3 = (SAV3)_saves.Reload(emerald.Path).Sav;
        Assert.Equal(122, received.HeldItem);
        var arrived = Gen3Mail.Read(d3, received);
        Assert.NotNull(arrived);
        Assert.Equal(letter, arrived);
        Assert.Equal(1, fireRed.PartyCount);
        Assert.Equal(0, Gen3Mail.FreePartyLetter(fireRed)); // the letter left with the Jynx
    }

    [Fact]
    public void APokemonLeftInABoxWithMailGetsABlankLetterInTheParty()
    {
        var fireRed = Gen3(GameVersion.FR, "STEFFEN", inCenter: true);
        var emerald = Gen3(GameVersion.E, "JUNIPER", inCenter: true);
        fireRed.Sav.SetBoxSlotAtIndex(TestSaves.Make(fireRed.Sav, Species.Jynx, 30, heldItem: 122), 0, 0);

        Assert.True(TransferService.Transfer(fireRed, new SlotRef(0, 0), emerald, TransferMode.Move, false, out var placed).Ok);
        var jynx = (PK3)emerald.Sav.GetPartySlotAtIndex(placed.Slot);
        var letter = Gen3Mail.Read((SAV3)emerald.Sav, jynx);
        Assert.NotNull(letter);
        Assert.All(letter.AsSpan(0, 18).ToArray(), b => Assert.Equal(0xFF, b)); // no words
    }

    [Fact]
    public void MailDoesNotGoIntoAPcOrToAnotherGeneration()
    {
        var fireRed = Gen3(GameVersion.FR, "STEFFEN", inCenter: true);
        var outside = Gen3(GameVersion.E, "JUNIPER", inCenter: false);
        var jynx = TestSaves.Make(fireRed.Sav, Species.Jynx, 30, heldItem: 122);
        Assert.False(TransferService.Prepare(jynx, outside.Sav, false, out _).Ok);

        var platinum = BlankSaveFile.Get(GameVersion.Pt, "LUCAS", LanguageID.English);
        Assert.False(TransferService.Prepare(jynx, platinum, true, out _).Ok);
    }

    [Theory]
    [InlineData(GameVersion.RD)]
    [InlineData(GameVersion.C)]
    [InlineData(GameVersion.Pt)]
    [InlineData(GameVersion.B2)]
    public void EveryGenerationsPartyTakesThePokemonInAPokemonCenter(GameVersion version)
    {
        var source = _saves.Create(version, $"{version}-source.sav", "BLUE");
        var dest = _saves.Create(version, $"{version}-dest.sav", "RED");
        TestSaves.Progress(source.Sav); // far enough in the games to trade
        TestSaves.Progress(dest.Sav);
        switch (dest.Sav)
        {
            case SAV1 s1: s1.Data[0x260A] = 41; break;                         // Viridian City's Pokémon Center
            case SAV2 s2: new byte[] { 11, 20 }.CopyTo(s2.Data[0x2843..]); break; // a Crystal Pokémon Center
            case SAV4 s4: s4.M = 496; break;                                     // Pokémon League lobby
            case SAV5 s5: s5.PlayerPosition.M = 435; break;                      // Aspertia City's
        }
        Assert.True(TradeLocation.InPokemonCenter(dest.Sav));
        dest.Sav.SetPartySlotAtIndex(TestSaves.Make(dest.Sav, Species.Pikachu, 20), 0);
        source.Sav.SetBoxSlotAtIndex(TestSaves.Make(source.Sav, Species.Machoke, 30), 0, 0);

        var result = TransferService.Transfer(source, new SlotRef(0, 0), dest, TransferMode.Move, false, out var placed);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(SlotRef.Party(1), placed);
        Assert.Equal(2, dest.Sav.PartyCount);
        var machoke = dest.Sav.GetPartySlotAtIndex(1);
        Assert.Equal((ushort)Species.Machoke, machoke.Species);
        Assert.Equal(30, machoke.Stat_Level);
        Assert.True(machoke.Stat_HPMax > 0);
        if (version != GameVersion.RD) // Gen 1 keeps the HP its box record holds (AGameBoyBoxPokemonKeepsItsHpOnlyInGen1)
            Assert.Equal(machoke.Stat_HPMax, machoke.Stat_HPCurrent);
        Assert.Equal((ushort)Species.Machoke, _saves.Roundtrip(dest).Sav.GetPartySlotAtIndex(1).Species);
    }

    [Fact]
    public void FromAPartyItArrivesAsItLeftFromABoxHealed()
    {
        var fireRed = Gen3(GameVersion.FR, "STEFFEN", inCenter: true);
        var emerald = Gen3(GameVersion.E, "JUNIPER", inCenter: true);
        var hurt = TestSaves.Make(fireRed.Sav, Species.Electabuzz, 30);
        hurt.ResetPartyStats();
        hurt.Stat_HPCurrent = 5;
        hurt.Status_Condition = 8; // poisoned
        fireRed.Sav.SetPartySlotAtIndex(hurt, 1);
        fireRed.Sav.SetBoxSlotAtIndex(TestSaves.Make(fireRed.Sav, Species.Jynx, 30), 0, 0);

        Assert.True(TransferService.Transfer(fireRed, SlotRef.Party(1), emerald, TransferMode.Move, false, out var traded).Ok);
        var electabuzz = emerald.Sav.GetPartySlotAtIndex(traded.Slot);
        Assert.Equal(5, electabuzz.Stat_HPCurrent);
        Assert.Equal(8, electabuzz.Status_Condition);

        Assert.True(TransferService.Transfer(fireRed, new SlotRef(0, 0), emerald, TransferMode.Move, false, out var withdrawn).Ok);
        var jynx = emerald.Sav.GetPartySlotAtIndex(withdrawn.Slot);
        Assert.Equal(jynx.Stat_HPMax, jynx.Stat_HPCurrent);
        Assert.Equal(0, jynx.Status_Condition);
    }

    [Theory]
    [InlineData(GameVersion.RD, true)]  // Gen 1's box record holds HP and status, kept on withdrawal
    [InlineData(GameVersion.C, false)]  // Gen 2 heals a withdrawn Pokémon
    public void AGameBoyBoxPokemonKeepsItsHpOnlyInGen1(GameVersion version, bool keeps)
    {
        var source = _saves.Create(version, $"{version}-source.sav", "BLUE");
        var dest = _saves.Create(version, $"{version}-dest.sav", "RED");
        TestSaves.Progress(source.Sav);
        TestSaves.Progress(dest.Sav);
        if (dest.Sav is SAV1 s1) s1.Data[0x260A] = 41; else new byte[] { 11, 20 }.CopyTo(dest.Sav.Data[0x2843..]);
        dest.Sav.SetPartySlotAtIndex(TestSaves.Make(dest.Sav, Species.Pikachu, 20), 0);
        var hurt = TestSaves.Make(source.Sav, Species.Machoke, 30);
        hurt.ResetPartyStats();
        hurt.Stat_HPCurrent = 3;
        hurt.Status_Condition = 8;
        source.Sav.SetBoxSlotAtIndex(hurt, 0, 0);
        int boxedHp = source.Sav.GetBoxSlotAtIndex(0, 0).Stat_HPCurrent;

        Assert.True(TransferService.Transfer(source, new SlotRef(0, 0), dest, TransferMode.Move, false, out var placed).Ok);
        var machoke = dest.Sav.GetPartySlotAtIndex(placed.Slot);
        Assert.Equal(keeps ? boxedHp : machoke.Stat_HPMax, machoke.Stat_HPCurrent);
        if (!keeps)
            Assert.Equal(0, machoke.Status_Condition);
    }

    [Theory]
    [InlineData(GameVersion.RD, GameVersion.C, true, true)]   // Time Capsule, from the party
    [InlineData(GameVersion.C, GameVersion.RD, true, true)]
    [InlineData(GameVersion.RD, GameVersion.C, false, true)]  // a Gen 1 box keeps HP on withdrawal, then the trade
    [InlineData(GameVersion.C, GameVersion.RD, false, false)] // a Gen 2 box heals on withdrawal
    public void TheTimeCapsuleKeepsHpAndStatus(GameVersion from, GameVersion to, bool fromParty, bool keeps)
    {
        var source = _saves.Create(from, $"{from}-source.sav", "BLUE");
        var dest = _saves.Create(to, $"{to}-dest.sav", "RED");
        TestSaves.Progress(source.Sav);
        TestSaves.Progress(dest.Sav);
        foreach (var sav in new[] { source.Sav, dest.Sav })
        {
            if (sav is SAV1 s1) s1.Data[0x260A] = 41; else new byte[] { 11, 20 }.CopyTo(sav.Data[0x2843..]);
            sav.SetPartySlotAtIndex(TestSaves.Make(sav, Species.Pikachu, 20), 0);
        }
        var hurt = TestSaves.Make(source.Sav, Species.Machoke, 30);
        hurt.ResetPartyStats();
        hurt.Stat_HPCurrent = 3;
        hurt.Status_Condition = 8; // poisoned, the same bit in both
        var at = fromParty ? SlotRef.Party(1) : new SlotRef(0, 0);
        at.Set(source.Sav, hurt);

        var result = TransferService.Transfer(source, at, dest, TransferMode.Move, false, out var placed);
        Assert.True(result.Ok, result.Message);
        var machoke = dest.Sav.GetPartySlotAtIndex(placed.Slot);
        Assert.Equal(keeps ? 3 : machoke.Stat_HPMax, machoke.Stat_HPCurrent);
        Assert.Equal(keeps ? 8 : 0, machoke.Status_Condition);
    }
}
