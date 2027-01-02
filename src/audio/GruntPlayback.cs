using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ToasterReskinLoader.audio;

[HarmonyPatch(typeof(SynchronizedAudio), "Server_PlayRpc")]
internal static class GruntPlayback
{
    // This method both sends and receives. Change only the value consumed by
    // AudioSource.pitch, immediately before playback. A prefix on the RPC argument
    // would also modify the outgoing packet on a listen server and double the shift.
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var setter = AccessTools.PropertySetter(typeof(AudioSource), nameof(AudioSource.pitch));
        var adjust = AccessTools.Method(typeof(PlayerGrunts), nameof(PlayerGrunts.PlaybackPitch));
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(i => i.Calls(setter)))
            .ThrowIfInvalid("Puck no longer sets AudioSource.pitch in Server_PlayRpc")
            .Insert(new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, adjust))
            .InstructionEnumeration();
    }
}
