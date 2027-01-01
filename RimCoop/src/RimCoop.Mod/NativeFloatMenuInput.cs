using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Right-click orders (the map float menu): equip, rescue, tend, haul, prioritize work, capture,
/// ingest and everything else a mod adds there. The chosen option is not run locally. Instead the
/// selected pawns, the exact click position and the option's index in the generated list become a
/// <see cref="ActionKind.FloatOption"/> command; every peer regenerates the same menu from the same
/// state and runs that option. Labels are not compared (players may use different languages).
/// </summary>
internal static class NativeFloatMenuInput {
 // True while Selector.HandleMapClicks runs: an option it picks automatically (single obvious order)
 // is chosen there with no menu window.
 internal static bool InMapClick;
 // Click position of the last menu the game generated for the player. An option picked without a
 // window must use it: the mouse may have moved since (and is meaningless for scripted input).
 internal static Vector3? LastClick;
 static readonly AccessTools.FieldRef<FloatMenuMap, Vector3> clickPosRef = AccessTools.FieldRefAccess<FloatMenuMap, Vector3>("clickPos");
 static readonly AccessTools.FieldRef<FloatMenu, List<FloatMenuOption>> optionsRef = AccessTools.FieldRefAccess<FloatMenu, List<FloatMenuOption>>("options");

 internal static int Bits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
 internal static float Float(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

 /// <summary>Returns false when the choice was turned into a command (and must not run locally).</summary>
 internal static bool Capture(FloatMenuOption option, FloatMenu? menu) {
  if (!Session.LockstepInputActive || Session.ApplyingNativeSnapshot || !NativeInputEvent.IsPlayerInput()) return true;
  bool mapMenu = menu is FloatMenuMap;
  if (!mapMenu && !(menu == null && InMapClick)) return true;
  if (option.Disabled || option.action == null) return true;
  var map = Find.CurrentMap;
  var pawns = Find.Selector.SelectedPawns.ToList();
  if (map == null || pawns.Count == 0 || pawns.Any(p => p.Map != map)) return true;
  Vector3 click = mapMenu ? clickPosRef((FloatMenuMap)menu!) : LastClick ?? UI.MouseMapPosition();
  // The window sorts its options; find the chosen one in the unsorted generated list by its label
  // and its position among options with the same label.
  int occurrence = 0;
  if (menu != null) {
   foreach (var o in optionsRef(menu)) { if (ReferenceEquals(o, option)) break; if (o.Label == option.Label) occurrence++; }
  }
  List<FloatMenuOption> generated;
  try { generated = FloatMenuMakerMap.GetOptions(pawns, click, out _); }
  catch (Exception e) { Log.Warning("[RimCoop] Could not rebuild the order menu: " + e.Message); return true; }
  int index = -1, seen = 0;
  for (int i = 0; i < generated.Count; i++) {
   if (generated[i].Label != option.Label) continue;
   if (seen++ == occurrence) { index = i; break; }
  }
  if (index < 0) { Session.Notify("This order changed before it was chosen; open the menu again"); return false; }
  string pawnList = TargetList.Encode(pawns.Select(p => new BatchTarget { Thing = p.thingIDNumber }).ToList());
  Session.SubmitLockstep(ActionKind.FloatOption, pawns[0].thingIDNumber, Bits(click.x), Bits(click.z), value: index, def: Clip(option.Label), target: generated.Count, mapId: map.uniqueID.ToString(), x2: Bits(click.y), option: pawnList);
  return false;
 }

 static string Clip(string text) => text == null ? "" : text.Length > 200 ? text.Substring(0, 200) : text;

 /// <summary>Executes a <see cref="ActionKind.FloatOption"/> command on this peer.</summary>
 internal static string? Apply(Intent c, Map map) {
  List<BatchTarget> ids;
  try { ids = TargetList.Decode(c.Option); } catch (System.IO.InvalidDataException) { return "Invalid pawn list"; }
  var pawns = new List<Pawn>();
  foreach (var id in ids) {
   var pawn = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id.Thing);
   if (pawn == null) return "A selected pawn is no longer on this map";
   pawns.Add(pawn);
  }
  var click = new Vector3(Float(c.X), Float(c.X2), Float(c.Z));
  var options = FloatMenuMakerMap.GetOptions(pawns, click, out _);
  if (options.Count != c.Target || c.Value < 0 || c.Value >= options.Count) return "Order menu differs on this peer (" + options.Count + " vs " + c.Target + " options)";
  var option = options[c.Value];
  // The same count with another order or content: the order goes by its name, never by the place alone.
  if (Clip(option.Label) != c.Def) {
   var named = options.Where(o => Clip(o.Label) == c.Def).ToList();
   if (named.Count != 1) return "This order changed before it was chosen; open the menu again";
   option = named[0];
  }
  if (option.Disabled || option.action == null) return "Order is no longer available: " + option.Label;
  // An option may only start aiming ("Administer X to...", "Carry to..."): that cursor belongs to the player
  // who chose it. The order it gives afterwards is sent from that player's own click.
  OthersChoice = !Session.IsLocalScope(c.Scope);
  try { option.Chosen(true, null); }
  finally { OthersChoice = false; }
  return null;
 }

 /// <summary>True while another player's chosen menu option runs here.</summary>
 internal static bool OthersChoice;
}

[HarmonyPatch(typeof(FloatMenuOption), nameof(FloatMenuOption.Chosen))]
static class NativeFloatMenuChosenPatch {
 static bool Prefix(FloatMenuOption __instance, FloatMenu floatMenu) => NativeFloatMenuInput.Capture(__instance, floatMenu);
}

[HarmonyPatch(typeof(Selector), "HandleMapClicks")]
static class NativeMapClickScopePatch {
 static void Prefix() { NativeFloatMenuInput.InMapClick = true; NativeFloatMenuInput.LastClick = null; }
 static Exception? Finalizer(Exception __exception) { NativeFloatMenuInput.InMapClick = false; NativeFloatMenuInput.LastClick = null; return __exception; }
}

[HarmonyPatch(typeof(FloatMenuMakerMap), nameof(FloatMenuMakerMap.GetOptions))]
static class NativeFloatMenuClickPatch {
 // Only menus built for the local player; replays inside the shared simulation must not touch it.
 static void Prefix(object[] __args) { if (!Session.InSimulation) NativeFloatMenuInput.LastClick = (Vector3)__args[1]; }
}
}
