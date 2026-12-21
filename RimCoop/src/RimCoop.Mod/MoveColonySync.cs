using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Moving the colony through the Archonexus (QuestPart_NewColony): the host generates the new map in a long event of its
/// own game. When that event is done, a fresh checkpoint of the host's game restarts every guest, so everyone
/// continues on the new map with the same colonists and things.
/// </summary>
[HarmonyPatch(typeof(QuestPart_NewColony), "InitMoveColony")]
static class MoveColonyResyncPatch {
 static void Postfix() {
  if (!Session.Hosting || !Session.LockstepControllingClock) return;
  LongEventHandler.ExecuteWhenFinished(() => Session.RequestResync("the colony moved to a new place"));
 }
}
}
