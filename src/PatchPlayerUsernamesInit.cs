namespace ToasterReskinLoader;

// Vanilla bug (b323): UIManager.ShowPhaseViews() called HideAllViews() on every
// phase transition, then only re-Showed a hard-coded subset (Chat, GameState,
// Announcements). Usernames wasn't in that subset, so it stayed hidden until
// the user toggled "Show Player Usernames" off and on. A postfix re-showed it.
//
// b1494: ShowPhaseViews is gone. UIUsernames decides its own visibility every
// frame (UIPhase.Playing && SettingsManager.ShowPlayerUsernames), so the bug
// cannot happen and there is nothing left to patch.
public static class PatchUsernamesInit
{
}
