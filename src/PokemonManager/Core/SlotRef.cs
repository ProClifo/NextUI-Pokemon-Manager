using PKHeX.Core;

namespace PokemonManager.Core;

/// <summary>
/// Points at a party slot (<see cref="Box"/> == -1) or a PC box slot.
/// </summary>
public readonly record struct SlotRef(int Box, int Slot)
{
    public const int PartyBox = -1;

    public bool IsParty => Box == PartyBox;

    public static SlotRef Party(int slot) => new(PartyBox, slot);

    public override string ToString() => IsParty ? $"Party {Slot + 1}" : $"Box {Box + 1}, slot {Slot + 1}";

    public PKM Get(SaveFile sav) => IsParty ? sav.GetPartySlotAtIndex(Slot) : sav.GetBoxSlotAtIndex(Box, Slot);

    public void Set(SaveFile sav, PKM pk)
    {
        if (IsParty)
            sav.SetPartySlotAtIndex(pk, Slot);
        else
            sav.SetBoxSlotAtIndex(pk, Box, Slot);
    }

    /// <summary>
    /// Empties the slot. Party slots are compacted the way the games do it, and so are Gen 1/2 boxes: they're
    /// lists in those games, and their PC screens stop at the first empty slot.
    /// </summary>
    public void Clear(SaveFile sav)
    {
        if (IsParty)
        {
            sav.DeletePartySlot(Slot);
            return;
        }
        if (sav.Generation <= 2)
        {
            for (int i = Slot; i + 1 < sav.BoxSlotCount; i++)
                sav.SetBoxSlotAtIndex(sav.GetBoxSlotAtIndex(Box, i + 1), Box, i);
            sav.SetBoxSlotAtIndex(sav.BlankPKM, Box, sav.BoxSlotCount - 1);
            return;
        }
        sav.SetBoxSlotAtIndex(sav.BlankPKM, Box, Slot);
    }

    public bool IsLocked(SaveFile sav) => !IsParty && sav.IsBoxSlotOverwriteProtected(Box, Slot);

    public static string BoxName(SaveFile sav, int box)
    {
        if (sav is IBoxDetailName named)
        {
            // a box the game never named reads as unset characters (0xFFFF) in a fresh DS save
            var name = named.GetBoxName(box).Replace("\uffff", "");
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        return sav.Generation <= 2 ? $"BOX{box + 1}" : $"Box {box + 1}"; // the Game Boy games' "BOX1"
    }

    /// <summary>Where the slot is, for messages: "your party" or "BOX 1, slot 3".</summary>
    public string Describe(SaveFile sav) => IsParty ? "your party" : $"{BoxName(sav, Box)}, slot {Slot + 1}";

    /// <summary>Where a distribution Pokémon goes: the first free PC slot, never the party.</summary>
    public static OpResult<SlotRef> ForDistribution(SaveFile sav)
        => FirstEmptyBoxSlot(sav) is { } box
            ? OpResult<SlotRef>.Success(box)
            : OpResult<SlotRef>.Fail("Every PC box is full.");

    /// <summary>
    /// Finds the first empty, writable PC slot, as a Pokémon caught with a full party goes: the box the player last
    /// had open in the game, then the ones after it, round to Box 1. (Gen 1/2 refuse to catch with that box full;
    /// here the next box just takes it.)
    /// </summary>
    public static SlotRef? FirstEmptyBoxSlot(SaveFile sav)
    {
        int current = sav.CurrentBox is var c && c >= 0 && c < sav.BoxCount ? c : 0;
        for (int i = 0; i < sav.BoxCount; i++)
        {
            int box = (current + i) % sav.BoxCount;
            for (int slot = 0; slot < sav.BoxSlotCount; slot++)
            {
                if (sav.IsBoxSlotOverwriteProtected(box, slot))
                    continue;
                var pk = sav.GetBoxSlotAtIndex(box, slot);
                if (IsFree(pk))
                    return new SlotRef(box, slot);
                if (IsDamaged(pk))
                    Console.Error.WriteLine($"{new SlotRef(box, slot).Describe(sav)} holds a damaged Pokémon (PID {pk.PID:x8}, checksum fails): left as it is");
            }
        }
        return null;
    }

    /// <summary>
    /// Whether a slot holds nothing. A damaged Pokémon (its checksum fails, say a PID with bytes lost) reads as species
    /// 0 but isn't nothing: its record is still there, and writing over it would lose the last chance of recovering it.
    /// An empty slot's record is all zeros, or decrypts to a valid blank.
    /// </summary>
    public static bool IsFree(PKM pk)
        => pk.Species == 0 && (pk.ChecksumValid || !pk.Data.ContainsAnyExcept((byte)0));

    /// <summary>A damaged Pokémon: not free (<see cref="IsFree"/>), but no species to show either.</summary>
    public static bool IsDamaged(PKM pk) => pk.Species == 0 && !IsFree(pk);

    /// <summary>Every occupied party and box slot.</summary>
    public static IEnumerable<SlotRef> AllOccupied(SaveFile sav)
    {
        for (int i = 0; i < sav.PartyCount; i++)
            yield return Party(i);
        for (int box = 0; box < sav.BoxCount; box++)
        {
            for (int slot = 0; slot < sav.BoxSlotCount; slot++)
            {
                if (sav.GetBoxSlotAtIndex(box, slot).Species != 0)
                    yield return new SlotRef(box, slot);
            }
        }
    }
}

/// <summary>A value, or why there isn't one.</summary>
public readonly record struct OpResult<T>(T? Value, string Message) where T : struct
{
    public bool Ok => Value.HasValue;
    public static OpResult<T> Success(T value) => new(value, "");
    public static OpResult<T> Fail(string message) => new(null, message);
}

public readonly record struct OpResult(bool Ok, string Message)
{
    public static OpResult Success(string message) => new(true, message);
    public static OpResult Fail(string message) => new(false, message);
}
