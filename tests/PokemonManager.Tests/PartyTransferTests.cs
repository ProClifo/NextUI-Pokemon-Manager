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
        Assert.True(machoke.Stat_HPMax > 0 && machoke.Stat_HPCurrent == machoke.Stat_HPMax);
        Assert.Equal((ushort)Species.Machoke, _saves.Roundtrip(dest).Sav.GetPartySlotAtIndex(1).Species);
    }
}
