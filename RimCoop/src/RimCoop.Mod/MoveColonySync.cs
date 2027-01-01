using System;
using System.Collections.Generic;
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
 static bool begun;
 internal static void Begin() => begun = true;

 /// <summary>The host is on the way (what to take, the cinematic, the tile, the ideoligion): a resync would take the
 /// windows away, so it waits (HostOnlyWindows.AnyOpen).</summary>
 internal static bool Choosing => begun && Current.ProgramState == ProgramState.Playing && Find.WindowStack != null
  && (Find.WindowStack.IsOpen<Dialog_ChooseThingsForNewColony>() || Find.WindowStack.IsOpen<Screen_ArchonexusSettlementCinematics>() || Find.WindowStack.IsOpen<Dialog_ConfigureIdeo>() || Find.TilePicker.Active);

 /// <summary>Turning back sends the quest its "cancelled" signal in the host's game alone: the guests continue from it.</summary>
 internal static Action? Shared(Action? cancel) => cancel == null || !Session.Hosting || !Session.LockstepControllingClock ? cancel : () => {
  cancel();
  begun = false;
  Session.RequestResync("the colony stays where it is", urgent: true);
 };

 static void Postfix() {
  begun = false;
  if (!Session.Hosting || !Session.LockstepControllingClock) return;
  LongEventHandler.ExecuteWhenFinished(() => Session.RequestResync("the colony moved to a new place"));
 }
}

[HarmonyPatch(typeof(Dialog_ChooseThingsForNewColony), MethodType.Constructor, new[] { typeof(Action<List<Thing>>), typeof(int), typeof(int), typeof(int), typeof(int), typeof(Action) })]
static class MoveColonyChooseCancelPatch {
 static void Prefix(ref Action? cancel) => cancel = MoveColonyResyncPatch.Shared(cancel);
}

[HarmonyPatch(typeof(MoveColonyUtility), nameof(MoveColonyUtility.PickNewColonyTile))]
static class MoveColonyTileCancelPatch {
 static void Prefix(ref Action? noTileChosen) => noTileChosen = MoveColonyResyncPatch.Shared(noTileChosen);
}
}
