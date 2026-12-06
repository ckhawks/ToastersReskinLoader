namespace ToasterReskinLoader;

// Vanilla bugs (b323) around the HUD speed/units display:
//
// 1. UIHUDController only called UIHUD.SetUnits() inside Event_OnUnitsChanged,
//    so at startup the saved value was never applied and the speed label kept
//    the UXML default ("KPH") even when the saved unit was Imperial.
//
// 2. Event_OnUnitsChanged only called SetUnits, never SetSpeed, so toggling
//    units while standing still left the number in the old scale until the
//    next speed change event.
//
// b1494: UIHUDController, SetUnits and the public SetSpeed are gone. UIHUD is
// declarative: its Render() writes the units label from SettingsManager.Units
// and re-runs SetSpeed(localPlayer.PlayerBody.Speed), and it marks itself
// dirty on PlayerBodySpawned and UnitsChanged. Both bugs are fixed upstream,
// so there is nothing left to patch.
public static class PatchUnitsLabelInit
{
}
