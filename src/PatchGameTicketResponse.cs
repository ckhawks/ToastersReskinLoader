using HarmonyLib;
using Steamworks;

namespace ToasterReskinLoader;

// The game treats every Steam web API ticket response as the answer to its own login request,
// including the "puckstats" ticket AppearanceAPI asks for (and PuckPhone's). If ours lands while
// the game is waiting for its own, the game logs in with it: the backend checks it without an
// identity and Steam rejects it, and the game's real ticket then arrives as a second login
// ("Already authenticated"). The game retries forever and players see Steam auth fail.
// Hand the game only the ticket it asked for.
[HarmonyPatch(typeof(SteamIntegrationManager), "OnGetTicketForWebApiResponse")]
public static class PatchGameTicketResponse
{
    static readonly AccessTools.FieldRef<HAuthTicket> pendingHandle =
        AccessTools.StaticFieldRefAccess<HAuthTicket>(AccessTools.Field(typeof(SteamIntegrationManager), "pendingTicketHandle"));

    [HarmonyPrefix]
    public static bool Prefix(GetTicketForWebApiResponse_t response)
    {
        HAuthTicket pending = pendingHandle();
        if (pending != HAuthTicket.Invalid && response.m_hAuthTicket == pending)
        {
            return true;
        }
        Plugin.Log("Kept a Steam ticket the game did not ask for away from its login.");
        return false;
    }
}
