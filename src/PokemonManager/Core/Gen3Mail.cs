using System.Buffers.Binary;
using PKHeX.Core;

namespace PokemonManager.Core;

/// <summary>
/// Ruby/Sapphire/Emerald/FireRed/LeafGreen's mail: 16 letters of 36 bytes in SaveBlock1 (PKHeX's
/// <see cref="SAV3.Large"/>), the first 6 for the party (a party Pokémon's mail number, <see cref="PK3.HeldMailID"/>,
/// picks one), the other 10 the PC's mailbox. A letter: 9 Easy Chat words, the author's name (8 bytes) and trainer ID
/// (4), the species drawn on it and its Mail item, 0 when the letter is unused (pokeemerald's struct Mail).
/// </summary>
public static class Gen3Mail
{
    public const int Size = 0x24;
    public const int PartyLetters = 6;
    private const int ItemOffset = 0x20;
    private const byte NoMail = 0xFF; // MAIL_NONE

    /// <summary>Where the letters start in SaveBlock1 (pokeruby, pokeemerald, pokefirered's global.h).</summary>
    private static int Offset(SAV3 sav) => sav switch
    {
        SAV3E => 0x2BE0,
        SAV3FRLG => 0x2CD0,
        _ => 0x2B4C, // Ruby/Sapphire
    };

    private static Span<byte> Letter(SAV3 sav, int index) => sav.Large.Slice(Offset(sav) + index * Size, Size);

    /// <summary>The party Pokémon's letter, or null when it holds none the save knows of.</summary>
    public static byte[]? Read(SAV3 sav, PK3 pk)
    {
        if (!TransferService.HoldsMail(pk) || pk.HeldMailID is < 0 or >= PartyLetters)
            return null;
        var letter = Letter(sav, pk.HeldMailID);
        return BinaryPrimitives.ReadUInt16LittleEndian(letter[ItemOffset..]) == pk.HeldItem ? letter.ToArray() : null;
    }

    /// <summary>The first unused party letter, as the game picks one (GiveMailToMonByItemId), or null.</summary>
    public static int? FreePartyLetter(SAV3 sav)
    {
        for (int i = 0; i < PartyLetters; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(Letter(sav, i)[ItemOffset..]) == 0)
                return i;
        }
        return null;
    }

    public static void Write(SAV3 sav, int index, ReadOnlySpan<byte> letter) => letter.CopyTo(Letter(sav, index));

    /// <summary>Marks a letter unused, as taking the Mail off does (ClearMailItemId).</summary>
    public static void Free(SAV3 sav, int index) => BinaryPrimitives.WriteUInt16LittleEndian(Letter(sav, index)[ItemOffset..], 0);

    /// <summary>
    /// A letter with no words, for a Pokémon holding Mail whose message was lost (put in a PC box by Pokémon Manager
    /// before v0.2.59): written by its trainer, as the game writes a new one (GiveMailToMonByItemId).
    /// </summary>
    public static byte[] Blank(PK3 pk)
    {
        var letter = new byte[Size];
        letter.AsSpan(0, 18).Fill(0xFF);                                     // words: EC_EMPTY_WORD
        letter.AsSpan(0x12, 8).Fill(0xFF);                                   // author: EOS
        StringConverter3.SetString(letter.AsSpan(0x12, 8), pk.OriginalTrainerName, 7, pk.Japanese, StringConverterOption.ClearFF);
        BinaryPrimitives.WriteUInt16LittleEndian(letter.AsSpan(0x1A), pk.TID16);
        BinaryPrimitives.WriteUInt16LittleEndian(letter.AsSpan(0x1C), pk.SID16);
        // the species drawn on it: Gen 3's own number (Unown: 30000 + its letter, SpeciesToMailSpecies)
        ushort species = pk.Species == (ushort)PKHeX.Core.Species.Unown ? (ushort)(30000 + pk.Form) : SpeciesConverter.GetInternal3(pk.Species);
        BinaryPrimitives.WriteUInt16LittleEndian(letter.AsSpan(0x1E), species);
        BinaryPrimitives.WriteUInt16LittleEndian(letter.AsSpan(ItemOffset), (ushort)pk.HeldItem);
        return letter;
    }

    /// <summary>A Pokémon going into a Gen 3 party with no letter, as a withdrawn one has (BoxMonToMon).</summary>
    public static void NoLetter(PK3 pk) => pk.HeldMailID = unchecked((sbyte)NoMail);
}
