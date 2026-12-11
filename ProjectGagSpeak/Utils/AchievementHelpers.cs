using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.GoldSaucer;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace GagSpeak.Utils;

public static class Content
{
    #region Deep Dungeon Helpers
    public static unsafe InstanceContentDeepDungeon* GetDirector()
    {
        var eventFramework = EventFramework.Instance();
        return eventFramework == null ? null : eventFramework->GetInstanceContentDeepDungeon();
    }

    public static unsafe bool InDeepDungeon() => GetDirector() != null;

    public static unsafe byte? GetFloor()
    {
        var director = GetDirector();
        if (director is null) return null;
        return director->Floor;
    }

    public static uint? GetFloorSetId()
    {
        if (GetFloor() is { } floor)
        {
            return (uint)((floor - 1) / 10 * 10 + 1);
        }

        return null;
    }

    public static int GetFloorSetId(int floor)
    {
        return (floor - 1) / 10 * 10 + 1;
    }
    #endregion Deep Dungeon Helpers

    // The Gold Saucer Manager for the GATE Guy that spawns whenever a GATE is Active.
    public static unsafe GoldSaucerManager* GSManager = GoldSaucerManager.Instance();

    /// <summary> Gets the gude that only exists while a GATE is active. </summary>
    public static unsafe GFateDirector* GetFateDirector() => GSManager->CurrentGFateDirector;

    public static unsafe bool GateDirectorIsValid => GetFateDirector() is not null;

    public enum GateType : byte
    {
        CliffHanger = 1,        // the one that spawns bombs fucking everywhere and knocks you off the tower
        AnyWayTheWindBlows = 5, // Fungai event with the giant wind mob that blows you off the platform.
        LeapOfFaith = 6,        // That boring one that spawns all the time compared to everything else
        AirForceOne = 7,        // The one where you go nyoom in a airplane around the saucer and stuff.
        SliceIsRight = 8,       // Yojimbo slices the floor and knocks you off the platform.
    }

    /// <summary> If the client has joined an unfinished GATE that can knock them back. </summary>
    public static unsafe bool IsInGateWithKnockback()
    {
        var director = GetFateDirector();
        return director is not null
            && (GateType)director->GateType is GateType.CliffHanger or GateType.AnyWayTheWindBlows or GateType.SliceIsRight
            && (director->Flags & (GFateDirectorFlag.IsJoined | GFateDirectorFlag.IsFinished)) == GFateDirectorFlag.IsJoined;
    }
}
