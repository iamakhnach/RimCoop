using System;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's "DEV: …" buttons on selected pawns and things (finish building, kill, heal, fill a tank…).
/// The game shows them only in its developer mode, which is off in co-op. In a co-op session they appear
/// to a player with god mode on who may use cheats (<see cref="DevTools.CanUse"/>). A press goes through
/// the usual button sync (<see cref="GizmoInput"/>): every peer rebuilds the owner's buttons inside the
/// shared simulation with the presser's god mode, so the DEV buttons exist there too, and presses the same
/// one at the same tick.
/// </summary>
internal static class DevGizmos {
 /// <summary>Host check: build the buttons as the shared simulation would.</summary>
 [ThreadStatic] internal static bool Force;

 internal static bool IsDevLabel(string? label) => label != null && label.TrimStart().StartsWith("DEV", StringComparison.OrdinalIgnoreCase);

 /// <summary>Host: does this guest command press a DEV button? (The guest may press one only with cheats for every player.)</summary>
 internal static bool PressesDevButton(Intent c) {
  if (c.Action != ActionKind.Gizmo || !DevTools.GodOf(c.Scope)) return false;
  try {
   if (!(EditAddress.Resolve(c.Def) is ISelectable owner)) return false;
   string key = c.Option.Split('\u001f')[0];
   Force = true;
   try { return owner.GetGizmos().OfType<Command>().Any(g => !(g is Designator) && GizmoInput.KeyOf(g) == key && IsDevLabel(g.defaultLabel)); }
   finally { Force = false; }
  } catch { return true; }   // could not tell: treat it as a cheat
 }
}

[HarmonyPatch(typeof(DebugSettings), nameof(DebugSettings.ShowDevGizmos), MethodType.Getter)]
static class CoopDevGizmosPatch {
 static bool Prefix(ref bool __result) {
  if (!Session.LockstepControllingClock) return true;   // single player: the game's own rule
  // In the simulation the god mode of the command's sender is set (none during ticks); outside it, this player's own.
  __result = Session.InSimulation ? DebugSettings.godMode : DevGizmos.Force || DebugSettings.godMode && DevTools.CanUse;
  return false;
 }
}
}
