using System;
using UnityEngine;
using ToasterReskinLoader.core;
using ToasterReskinLoader.swappers;

namespace ToasterReskinLoader;

/// <summary>
/// Resolves which authored team look (the Blue or Red profile slot) is shown on a game
/// side. By default the Blue slot is the Blue side and the Red slot is the Red side. With
/// "my team follows my side" on, the Blue slot is the user's team and is shown on whichever
/// side the local player is on; the Red slot is the opponent.
///
/// The saved profile fields and preset ids stay blue*/red* — they are look slots, not
/// game sides. Every swapper and team-colored UI read goes through this class.
/// </summary>
public static class TeamLooks
{
    private static PlayerTeam _lastLiveSide = PlayerTeam.None;
    private static PlayerTeam _lastAppliedSide = PlayerTeam.None;

    public static bool FollowMySide => Settings.Current != null && Settings.Current.enableTeamLooksFollowSide;

    public static bool IsSide(PlayerTeam team) => team == PlayerTeam.Blue || team == PlayerTeam.Red;

    public static PlayerTeam Opposite(PlayerTeam team)
    {
        if (team == PlayerTeam.Blue) return PlayerTeam.Red;
        if (team == PlayerTeam.Red) return PlayerTeam.Blue;
        return team;
    }

    /// <summary>
    /// The side the local player is on: live player team (including replay clone), or in the
    /// locker room the selected team. Falls back to the last live team seen this scene, then
    /// None so callers use fixed side mapping.
    /// </summary>
    public static PlayerTeam RealSide
    {
        get
        {
            if (ChangingRoomHelper.IsInMainMenu())
            {
                var selected = ChangingRoomHelper.RealSettingsTeam;
                if (IsSide(selected)) return selected;
                return PlayerTeam.None;
            }

            var local = PlayerRegistry.LocalPlayer;
            if (local != null)
            {
                if (IsSide(local.Team))
                {
                    _lastLiveSide = local.Team;
                    return local.Team;
                }

                var replaySide = ResolveReplayLocalSide(local);
                if (IsSide(replaySide))
                {
                    _lastLiveSide = replaySide;
                    return replaySide;
                }
            }

            if (IsSide(_lastLiveSide)) return _lastLiveSide;
            return PlayerTeam.None;
        }
    }

    private static PlayerTeam ResolveReplayLocalSide(Player local)
    {
        if (local == null) return PlayerTeam.None;
        try
        {
            foreach (var player in PlayerRegistry.GetPlayers())
            {
                if (player == null || !player.IsReplay) continue;
                if (player.OwnerClientId != local.OwnerClientId + 1337UL) continue;
                if (IsSide(player.Team)) return player.Team;
            }
        }
        catch { }
        return PlayerTeam.None;
    }

    /// <summary>Profile look slot shown on an actual game side.</summary>
    public static PlayerTeam SlotFor(PlayerTeam actualSide)
    {
        if (!IsSide(actualSide)) return actualSide;
        if (!FollowMySide) return actualSide;

        var mySide = RealSide;
        if (!IsSide(mySide)) return actualSide;

        return actualSide == mySide ? PlayerTeam.Blue : PlayerTeam.Red;
    }

    /// <summary>The actual game side a profile look slot is currently shown on.</summary>
    public static PlayerTeam ActualSideForSlot(PlayerTeam slot)
    {
        if (!IsSide(slot)) return slot;
        if (!FollowMySide) return slot;

        var mySide = RealSide;
        if (!IsSide(mySide)) return slot;

        return slot == PlayerTeam.Blue ? mySide : Opposite(mySide);
    }

    public static TeamLook For(PlayerTeam actualSide) => new TeamLook(SlotFor(actualSide));

    /// <summary>A raw profile slot, ignoring side mapping (used for the side-first team select buttons).</summary>
    public static TeamLook ForSlot(PlayerTeam slot) => new TeamLook(slot);

    public static void OnSceneLoaded(bool lockerRoom)
    {
        _lastAppliedSide = PlayerTeam.None;
        _lastLiveSide = PlayerTeam.None;
    }

    /// <summary>Called every frame from TickDriver: refresh all team-dependent looks on a side swap.</summary>
    public static void Tick()
    {
        try
        {
            if (!FollowMySide) return;
            if (ChangingRoomHelper.IsInMainMenu()) return;

            var side = RealSide;
            if (!IsSide(side)) return;
            if (side == _lastAppliedSide) return;

            bool hadPriorSide = IsSide(_lastAppliedSide);
            _lastAppliedSide = side;
            Plugin.LogDebug($"[TeamLooks] local side is now {side}; refreshing team looks.");
            SwapperManager.RefreshTeamLooks();

            if (hadPriorSide)
            {
                ui.UITools.ShowToast("teamLooksSide",
                    $"You're now on the {side} side. Your team look moved with you.",
                    ToastTone.Info, 4f);
            }
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"TeamLooks.Tick error: {e.Message}");
        }
    }

    /// <summary>Force a refresh after toggling the mode or changing sides manually.</summary>
    public static void RefreshNow()
    {
        var side = RealSide;
        _lastAppliedSide = IsSide(side) ? side : PlayerTeam.None;
        SwapperManager.RefreshTeamLooks();
    }
}

/// <summary>A read-only view of one authored look slot (Blue or Red profile fields).</summary>
public sealed class TeamLook
{
    public PlayerTeam Slot { get; }

    internal TeamLook(PlayerTeam slot)
    {
        Slot = slot;
    }

    private static ReskinProfileManager.Profile P => ReskinProfileManager.currentProfile;
    private bool Blue => Slot == PlayerTeam.Blue;

    // Sticks
    public ReskinRegistry.ReskinEntry StickAttacker => Blue ? P.stickAttackerBlue : P.stickAttackerRed;
    public ReskinRegistry.ReskinEntry StickAttackerPersonal => Blue ? P.stickAttackerBluePersonal : P.stickAttackerRedPersonal;
    public ReskinRegistry.ReskinEntry StickGoalie => Blue ? P.stickGoalieBlue : P.stickGoalieRed;
    public ReskinRegistry.ReskinEntry StickGoaliePersonal => Blue ? P.stickGoalieBluePersonal : P.stickGoalieRedPersonal;

    // Jerseys
    public ReskinRegistry.ReskinEntry SkaterTorso => Blue ? P.blueSkaterTorso : P.redSkaterTorso;
    public ReskinRegistry.ReskinEntry SkaterGroin => Blue ? P.blueSkaterGroin : P.redSkaterGroin;
    public ReskinRegistry.ReskinEntry GoalieTorso => Blue ? P.blueGoalieTorso : P.redGoalieTorso;
    public ReskinRegistry.ReskinEntry GoalieGroin => Blue ? P.blueGoalieGroin : P.redGoalieGroin;

    // Goalie pads
    public ReskinRegistry.ReskinEntry LegPadLeft => Blue ? P.blueLegPadLeft : P.redLegPadLeft;
    public ReskinRegistry.ReskinEntry LegPadRight => Blue ? P.blueLegPadRight : P.redLegPadRight;
    public Color LegPadDefaultColor => Blue ? P.blueLegPadDefaultColor : P.redLegPadDefaultColor;

    // Goalie headgear
    public ReskinRegistry.ReskinEntry GoalieHelmet => Blue ? P.blueGoalieHelmet : P.redGoalieHelmet;
    public Color GoalieHelmetColor => Blue ? P.blueGoalieHelmetColor : P.redGoalieHelmetColor;
    public ReskinRegistry.ReskinEntry GoalieMask => Blue ? P.blueGoalieMask : P.redGoalieMask;
    public Color GoalieMaskColor => Blue ? P.blueGoalieMaskColor : P.redGoalieMaskColor;
    public Color GoalieCageColor => Blue ? P.blueGoalieCageColor : P.redGoalieCageColor;

    // Skater helmet
    public ReskinRegistry.ReskinEntry SkaterHelmet => Blue ? P.blueSkaterHelmet : P.redSkaterHelmet;
    public Color SkaterHelmetColor => Blue ? P.blueSkaterHelmetColor : P.redSkaterHelmetColor;

    // Name & number
    public Color SkaterLetteringColor => Blue ? P.blueSkaterLetteringColor : P.redSkaterLetteringColor;
    public Color GoalieLetteringColor => Blue ? P.blueGoalieLetteringColor : P.redGoalieLetteringColor;
    public Color SkaterNumberOutlineColor => Blue ? P.blueSkaterNumberOutlineColor : P.redSkaterNumberOutlineColor;
    public float SkaterNumberOutlineWidth => Blue ? P.blueSkaterNumberOutlineWidth : P.redSkaterNumberOutlineWidth;
    public Color GoalieNumberOutlineColor => Blue ? P.blueGoalieNumberOutlineColor : P.redGoalieNumberOutlineColor;
    public float GoalieNumberOutlineWidth => Blue ? P.blueGoalieNumberOutlineWidth : P.redGoalieNumberOutlineWidth;

    // Skater tape
    public string SkaterBladeTapeMode => Blue ? P.blueSkaterBladeTapeMode : P.redSkaterBladeTapeMode;
    public ReskinRegistry.ReskinEntry SkaterBladeTape => Blue ? P.blueSkaterBladeTape : P.redSkaterBladeTape;
    public Color SkaterBladeTapeColor => Blue ? P.blueSkaterBladeTapeColor : P.redSkaterBladeTapeColor;
    public string SkaterShaftTapeMode => Blue ? P.blueSkaterShaftTapeMode : P.redSkaterShaftTapeMode;
    public ReskinRegistry.ReskinEntry SkaterShaftTape => Blue ? P.blueSkaterShaftTape : P.redSkaterShaftTape;
    public Color SkaterShaftTapeColor => Blue ? P.blueSkaterShaftTapeColor : P.redSkaterShaftTapeColor;

    // Goalie tape
    public string GoalieBladeTapeMode => Blue ? P.blueGoalieBladeTapeMode : P.redGoalieBladeTapeMode;
    public ReskinRegistry.ReskinEntry GoalieBladeTape => Blue ? P.blueGoalieBladeTape : P.redGoalieBladeTape;
    public Color GoalieBladeTapeColor => Blue ? P.blueGoalieBladeTapeColor : P.redGoalieBladeTapeColor;
    public string GoalieShaftTapeMode => Blue ? P.blueGoalieShaftTapeMode : P.redGoalieShaftTapeMode;
    public ReskinRegistry.ReskinEntry GoalieShaftTape => Blue ? P.blueGoalieShaftTape : P.redGoalieShaftTape;
    public Color GoalieShaftTapeColor => Blue ? P.blueGoalieShaftTapeColor : P.redGoalieShaftTapeColor;

    // Team identity
    public bool TeamColorEnabled => Blue ? P.blueTeamColorEnabled : P.redTeamColorEnabled;
    public Color TeamColor => Blue ? P.blueTeamColor : P.redTeamColor;
    public string TeamName => Blue ? P.blueTeamName : P.redTeamName;
}
