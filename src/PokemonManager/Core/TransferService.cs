using PKHeX.Core;

namespace PokemonManager.Core;

public enum TransferMode
{
    /// <summary>Remove the Pokémon from the source save (the default; prevents cloning).</summary>
    Move,
    /// <summary>Leave the original in the source save.</summary>
    Copy,
}

/// <summary>
/// Moves Pokémon between save files, converting the data format when the games differ.
/// </summary>
public static class TransferService
{
    /// <summary>
    /// Whether the Pokémon holds Mail. It can't be transferred: a transfer lands in the PC, where the games never let
    /// Mail go (their PCs refuse a Pokémon holding it), and the message stays behind in the other game's save. In
    /// Ruby/Sapphire/Emerald/FireRed/LeafGreen, such a Pokémon withdrawn to the party has mail number 255, past the
    /// save's 16; "send Mail to PC" then copies garbage from there and clears it, writing two zero bytes into the PC
    /// (in Emerald, the PID of box 2's 28th Pokémon, which damaged it on a player's handheld).
    /// </summary>
    /// <summary>
    /// Whether a Pokémon sent to <paramref name="dest"/> joins its party, as one received in a trade does: the game
    /// was saved in a Pokémon Center (where the link room is) and the party has room. Otherwise it goes to the PC.
    /// </summary>
    public static bool JoinsParty(SaveFile dest) => dest.HasParty && dest.PartyCount < 6 && TradeLocation.InPokemonCenter(dest) == true;

    /// <summary>
    /// Whether a Pokémon's Mail can go with it: Gen 3 to Gen 3 only (no game carries Mail between generations), and
    /// into the party, with its letter, as a trade between those games does. Its letter is the source party's, or a
    /// blank one when it has none (a Pokémon left in a PC box with Mail by Pokémon Manager before v0.2.59).
    /// </summary>
    public static bool MailGoesAlong(PKM pk, SaveFile dest)
        => pk.Format == 3 && dest is SAV3 d3 && JoinsParty(dest) && Gen3Mail.FreePartyLetter(d3) is not null;

    public static bool HoldsMail(PKM pk) => pk.HeldItem != 0 && pk.Format switch
    {
        2 => pk.HeldItem is 0x9E or (>= 0xB5 and <= 0xBD), // Flower Mail; Surf Mail to Mirage Mail
        3 => pk.HeldItem is >= 121 and <= 132,              // Orange Mail to Retro Mail
        4 or 5 => pk.HeldItem is >= 137 and <= 148,         // Grass Mail to Brick Mail (Gen 5: Greet Mail to RSVP Mail)
        _ => false,
    };

    public sealed record Prepared(PKM Converted, string Notes);

    /// <summary>
    /// Converts <paramref name="pk"/> to the destination save's format without changing either save.
    /// </summary>
    /// <param name="allowUnofficial">Allow routes the games never supported (e.g. Gen 4 back to Gen 3).</param>
    public static OpResult Prepare(PKM pk, SaveFile dest, bool allowUnofficial, out Prepared? prepared)
    {
        prepared = null;
        if (pk.Species == 0)
            return OpResult.Fail("That slot is empty.");
        if (pk.IsEgg && pk.Format != dest.Generation && !allowUnofficial)
            return OpResult.Fail("Eggs can't be transferred to a different generation. Hatch it first.");

        if (pk.Species > dest.MaxSpeciesID)
            return OpResult.Fail($"{Names.Species(pk)} doesn't exist in {Names.Game(dest)}.");
        if (HoldsMail(pk) && !MailGoesAlong(pk, dest))
            return OpResult.Fail($"{Names.Species(pk)} is holding Mail. It can only go into the party of a Ruby, Sapphire, Emerald, FireRed or LeafGreen game saved in a Pokémon Center. Take it off in the game first.");

        var previous = EntityConverter.AllowIncompatibleConversion;
        EntityConverter.AllowIncompatibleConversion = allowUnofficial
            ? EntityCompatibilitySetting.AllowIncompatibleSane
            : EntityCompatibilitySetting.DisallowIncompatible;
        try
        {
            var blank = dest.BlankPKM;
            if (!EntityConverter.IsCompatibleGB(blank, blank.Japanese, pk.Japanese))
                return OpResult.Fail("Japanese and international Gen 1/2 games can't trade with each other.");

            var converted = EntityConverter.ConvertToType(pk.Clone(), dest.PKMType, out var result);
            if (converted is null)
                return OpResult.Fail(Describe(result, pk, dest));

            if (converted.Species != pk.Species)
                return OpResult.Fail($"PKHeX couldn't convert {Names.Species(pk)} for {Names.Game(dest)}.");

            var issues = dest.EvaluateCompatibility(converted);
            if (issues.Count != 0)
                return OpResult.Fail("Not compatible with this game:\n" + string.Join('\n', issues));

            var notes = result == EntityConverterResult.SuccessIncompatibleReflection
                ? "Unofficial transfer: this Pokémon will likely be flagged as illegal."
                : "";
            prepared = new Prepared(converted, notes);
            return OpResult.Success(notes);
        }
        finally
        {
            EntityConverter.AllowIncompatibleConversion = previous;
        }
    }

    /// <summary>
    /// Transfers the Pokémon at <paramref name="from"/> into <paramref name="dest"/>'s party when it joins it
    /// (<see cref="JoinsParty"/>), else its first empty PC slot. Changes are made in memory only; the caller writes
    /// both saves.
    /// </summary>
    public static OpResult Transfer(SaveEntry source, SlotRef from, SaveEntry dest, TransferMode mode, bool allowUnofficial, out SlotRef placedAt)
    {
        placedAt = default;
        if (Path.GetFullPath(source.Path) == Path.GetFullPath(dest.Path))
            return OpResult.Fail("Pick a different save file as the destination.");

        var src = source.Sav;
        var pk = from.Get(src);
        if (pk.Species == 0)
            return OpResult.Fail("That slot is empty.");
        if (from.IsLocked(src))
            return OpResult.Fail("That slot is locked by the game and can't be moved.");
        if (mode == TransferMode.Move && from.IsParty && CountUsableParty(src) <= 1 && !pk.IsEgg)
            return OpResult.Fail("You can't move your last party Pokémon. Put another one in your party first.");

        if (!allowUnofficial)
        {
            var rules = TradeRules.CheckTransfer(pk, src, dest.Sav);
            if (!rules.Ok)
                return rules;
        }
        var check = Prepare(pk, dest.Sav, allowUnofficial, out var prepared);
        if (!check.Ok || prepared is null)
            return check;

        var converted = prepared.Converted;
        SlotRef slot;
        if (JoinsParty(dest.Sav))
        {
            slot = SlotRef.Party(dest.Sav.PartyCount);
            PartyCondition(pk, from, converted);
        }
        else if (SlotRef.FirstEmptyBoxSlot(dest.Sav) is { } box)
            slot = box;
        else
            return OpResult.Fail($"Every PC box in {Names.Game(dest.Sav)} is full.");

        // Gen 3 party Pokémon point at their letter: the one it brings (its Mail's message), or none
        if (converted is PK3 received && dest.Sav is SAV3 d3)
        {
            Gen3Mail.NoLetter(received);
            if (slot.IsParty && HoldsMail(received))
            {
                var letter = (src is SAV3 s3 && from.IsParty && pk is PK3 sent ? Gen3Mail.Read(s3, sent) : null) ?? Gen3Mail.Blank(received);
                int index = Gen3Mail.FreePartyLetter(d3) ?? throw new InvalidOperationException("no free party letter");
                Gen3Mail.Write(d3, index, letter);
                received.HeldMailID = (sbyte)index;
            }
        }

        slot.Set(dest.Sav, converted);
        if (mode == TransferMode.Move)
        {
            // its letter goes with it, as in a trade
            if (src is SAV3 s3 && from.IsParty && pk is PK3 sent && Gen3Mail.Read(s3, sent) is not null)
                Gen3Mail.Free(s3, sent.HeldMailID);
            from.Clear(src);
        }
        placedAt = slot;

        var placed = slot.Get(dest.Sav);
        var verb = mode == TransferMode.Move ? "Moved" : "Copied";
        var where = slot.IsParty ? "the party" : $"{SlotRef.BoxName(dest.Sav, slot.Box)} slot {slot.Slot + 1}";
        var msg = $"{verb} {Names.Summary(placed)} to {Names.Game(dest.Sav)}, {where}.";
        if (prepared.Notes.Length != 0)
            msg += "\n" + prepared.Notes;
        return OpResult.Success(msg);
    }

    /// <summary>
    /// A Pokémon's HP and status as it joins a party, as the games do (pret disassemblies). From a party in the same
    /// generation it arrives as it left, a trade swapping the whole party record (HP, status, PP); between Gen 1 and
    /// Gen 2 the Time Capsule copies the HP and status too (pokecrystal Link_PrepPartyData_Gen1, and after
    /// ConvertMon_1to2), the stats worked out for the new format here. A Gen 1 box record holds HP and status, which
    /// withdrawing keeps (pokered _MoveMon), so one from a Gen 1 box keeps them as well. Otherwise it has full HP and
    /// no status, as a Pokémon withdrawn from the PC in Gen 2 (SendGetMonIntoFromBox) and Gen 3 (BoxMonToMon) does,
    /// and one converted to a later generation, whose stats are worked out anew.
    /// </summary>
    private static void PartyCondition(PKM sent, SlotRef from, PKM received)
    {
        bool sameFormat = sent.GetType() == received.GetType();
        if (sameFormat && from.IsParty)
            return; // the party record as it was
        bool linked = sameFormat || (sent.Format <= 2 && received.Format <= 2);
        bool keep = linked && (from.IsParty || sent.Format == 1);
        int hp = sent.Stat_HPCurrent, status = sent.Status_Condition;
        received.ResetPartyStats();
        received.Stat_HPCurrent = keep ? Math.Min(hp, received.Stat_HPMax) : received.Stat_HPMax;
        received.Status_Condition = keep ? status : 0;
    }

    /// <summary>Whether the Pokémon can leave its slot at all (not locked, not the last party Pokémon).</summary>
    public static OpResult CanMove(SaveFile src, SlotRef from)
    {
        var pk = from.Get(src);
        if (pk.Species == 0)
            return OpResult.Fail("That slot is empty.");
        if (from.IsLocked(src))
            return OpResult.Fail("That slot is locked by the game and can't be moved.");
        if (from.IsParty && CountUsableParty(src) <= 1 && !pk.IsEgg)
            return OpResult.Fail("You can't move your last party Pokémon. Put another one in your party first.");
        return OpResult.Success("");
    }

    private static int CountUsableParty(SaveFile sav)
    {
        int count = 0;
        for (int i = 0; i < sav.PartyCount; i++)
        {
            var pk = sav.GetPartySlotAtIndex(i);
            if (pk.Species != 0 && !pk.IsEgg)
                count++;
        }
        return count;
    }

    private static string Describe(EntityConverterResult result, PKM pk, SaveFile dest) => result switch
    {
        EntityConverterResult.NoTransferRoute =>
            $"There's no official way to send a Gen {pk.Format} Pokémon to Gen {dest.Generation}. " +
            "Turn on \"Illegal transfers\" in Settings to force it.",
        EntityConverterResult.IncompatibleSpecies => $"{Names.Species(pk)} doesn't exist in {Names.Game(dest)}.",
        EntityConverterResult.IncompatibleForm => $"This form of {Names.Species(pk)} doesn't exist in {Names.Game(dest)}.",
        EntityConverterResult.IncompatibleLanguageGB => "Japanese and international Gen 1/2 games can't trade with each other.",
        _ => $"PKHeX couldn't convert this Pokémon ({result}).",
    };
}
