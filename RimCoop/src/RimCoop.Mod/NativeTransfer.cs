using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Loading transporters (pods, shuttles) and forming caravans in co-op. The window works as usual for
/// the player who opened it; its accept (Dialog_LoadTransporters.TryAccept,
/// Dialog_FormCaravan.TryFormAndSendCaravan / TryReformCaravan) becomes a Dialog command with the chosen
/// counts named by thing ID. Every peer builds the same window's list of things inside the shared
/// simulation (never shown), sets the same counts and runs the same accept at the same tick.
/// Before this, accepting changed the world on one computer only.
/// </summary>
internal static class TransferSync {
 internal static bool Replaying;

 static readonly AccessTools.FieldRef<Dialog_LoadTransporters, Map> ltMap = AccessTools.FieldRefAccess<Dialog_LoadTransporters, Map>("map");
 static readonly AccessTools.FieldRef<Dialog_LoadTransporters, List<CompTransporter>> ltTransporters = AccessTools.FieldRefAccess<Dialog_LoadTransporters, List<CompTransporter>>("transporters");
 static readonly AccessTools.FieldRef<Dialog_LoadTransporters, List<TransferableOneWay>> ltTransferables = AccessTools.FieldRefAccess<Dialog_LoadTransporters, List<TransferableOneWay>>("transferables");
 static readonly MethodInfo ltRecache = AccessTools.Method(typeof(Dialog_LoadTransporters), "CalculateAndRecacheTransferables");
 static readonly MethodInfo ltCheck = AccessTools.Method(typeof(Dialog_LoadTransporters), "CheckForErrors");
 static readonly MethodInfo ltAccept = AccessTools.Method(typeof(Dialog_LoadTransporters), "TryAccept");

 static readonly AccessTools.FieldRef<Dialog_FormCaravan, Map> fcMap = AccessTools.FieldRefAccess<Dialog_FormCaravan, Map>("map");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, bool> fcReform = AccessTools.FieldRefAccess<Dialog_FormCaravan, bool>("reform");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, bool> fcAboutToBeRemoved = AccessTools.FieldRefAccess<Dialog_FormCaravan, bool>("mapAboutToBeRemoved");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, IntVec3> fcMeeting = AccessTools.FieldRefAccess<Dialog_FormCaravan, IntVec3>("designatedMeetingPoint");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, PlanetTile> fcDestination = AccessTools.FieldRefAccess<Dialog_FormCaravan, PlanetTile>("destinationTile");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, PlanetTile> fcStart = AccessTools.FieldRefAccess<Dialog_FormCaravan, PlanetTile>("startingTile");
 static readonly AccessTools.FieldRef<Dialog_FormCaravan, List<TransferableOneWay>> fcTransferables = AccessTools.FieldRefAccess<Dialog_FormCaravan, List<TransferableOneWay>>("transferables");
 static readonly MethodInfo fcRecache = AccessTools.Method(typeof(Dialog_FormCaravan), "CalculateAndRecacheTransferables");
 static readonly MethodInfo fcCheck = AccessTools.Method(typeof(Dialog_FormCaravan), "CheckForErrors");
 static readonly MethodInfo fcSend = AccessTools.Method(typeof(Dialog_FormCaravan), "TryFormAndSendCaravan");
 static readonly MethodInfo fcReformCaravan = AccessTools.Method(typeof(Dialog_FormCaravan), "TryReformCaravan");

 const int MaxOption = 7800;

 // ---- counts ----

 static string Counts(List<TransferableOneWay> list) =>
  string.Join(";", list.Where(t => t.CountToTransfer > 0 && t.AnyThing != null && t.AnyThing.thingIDNumber > 0)
   .Select(t => t.AnyThing.thingIDNumber.ToString(CultureInfo.InvariantCulture) + "=" + t.CountToTransfer.ToString(CultureInfo.InvariantCulture)));

 static string? SetCounts(List<TransferableOneWay> list, string text) {
  if (string.IsNullOrEmpty(text)) return null;
  var byId = new Dictionary<int, TransferableOneWay>();
  foreach (var t in list) foreach (var thing in t.things) if (thing != null && !byId.ContainsKey(thing.thingIDNumber)) byId[thing.thingIDNumber] = t;
  foreach (var entry in text.Split(';')) {
   int eq = entry.IndexOf('=');
   if (eq <= 0 || !int.TryParse(entry.Substring(0, eq), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || !int.TryParse(entry.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)) return "Invalid value";
   if (!byId.TryGetValue(id, out var t)) return "A thing to send is no longer available";
   var can = t.CanAdjustTo(count);
   if (!can.Accepted) return can.Reason.NullOrEmpty() ? "A thing to send is no longer available" : can.Reason;
   t.AdjustTo(count);
  }
  return null;
 }

 static string Tile(PlanetTile tile) => tile.Valid ? tile.tileId.ToString(CultureInfo.InvariantCulture) + ":" + (tile.Layer?.LayerID ?? 0).ToString(CultureInfo.InvariantCulture) : "-";
 static PlanetTile Tile(string text) {
  if (text == "-") return PlanetTile.Invalid;
  var p = text.Split(':');
  return p.Length == 2 && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int layer) ? new PlanetTile(id, layer) : PlanetTile.Invalid;
 }

 static bool Send(DialogSync.Op op, Map map, int value, string option) {
  if (option.Length > MaxOption) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return false; }
  Session.SubmitLockstep(ActionKind.Dialog, 0, x: value, value: (int)op, mapId: map.uniqueID.ToString(), option: option);
  return true;
 }

 // ---- transporters ----

 /// <summary>The accept button of the transporter window. Returns what TryAccept should return.</summary>
 internal static bool CaptureLoad(Dialog_LoadTransporters dialog) {
  var transferables = ltTransferables(dialog);
  var pawns = TransferableUtility.GetPawnsFromTransferables(transferables);
  if (!(bool)ltCheck.Invoke(dialog, new object[] { pawns })) return false;
  string ids = string.Join(",", ltTransporters(dialog).Select(t => t.parent.thingIDNumber.ToString(CultureInfo.InvariantCulture)));
  return Send(DialogSync.Op.LoadTransporters, ltMap(dialog), 0, ids + "|" + Counts(transferables));
 }

 internal static string? ApplyLoad(Intent c) {
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (map == null) return "Map no longer exists";
  var parts = (c.Option ?? "").Split('|');
  if (parts.Length != 2) return "Invalid value";
  var transporters = new List<CompTransporter>();
  foreach (var id in parts[0].Split(',')) {
   var comp = int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? EditAddress.FindThing(n)?.TryGetComp<CompTransporter>() : null;
   if (comp == null) return "The target no longer exists";
   transporters.Add(comp);
  }
  var dialog = new Dialog_LoadTransporters(map, transporters);
  ltRecache.Invoke(dialog, null);
  var error = SetCounts(ltTransferables(dialog), parts[1]);
  if (error != null) return error;
  Replaying = true;
  try { return (bool)ltAccept.Invoke(dialog, null) ? null : "The transporters could not be loaded"; }
  finally { Replaying = false; }
 }

 // ---- portals (Anomaly: the void gate, pit gates, …) ----

 static readonly AccessTools.FieldRef<Dialog_EnterPortal, MapPortal> epPortal = AccessTools.FieldRefAccess<Dialog_EnterPortal, MapPortal>("portal");
 static readonly AccessTools.FieldRef<Dialog_EnterPortal, List<TransferableOneWay>> epTransferables = AccessTools.FieldRefAccess<Dialog_EnterPortal, List<TransferableOneWay>>("transferables");
 static readonly MethodInfo epRecache = AccessTools.Method(typeof(Dialog_EnterPortal), "CalculateAndRecacheTransferables");
 static readonly MethodInfo epAccept = AccessTools.Method(typeof(Dialog_EnterPortal), "TryAccept");

 /// <summary>The accept button of the portal window. Returns what TryAccept should return.</summary>
 internal static bool CapturePortal(Dialog_EnterPortal dialog) {
  var portal = epPortal(dialog);
  if (portal == null || portal.thingIDNumber <= 0 || portal.Map == null) return false;
  var counts = Counts(epTransferables(dialog));
  if (counts.Length == 0) { Session.Notify("Nothing is selected to send"); return false; }
  return Send(DialogSync.Op.EnterPortal, portal.Map, 0, portal.thingIDNumber.ToString(CultureInfo.InvariantCulture) + "|" + counts);
 }

 internal static string? ApplyPortal(Intent c) {
  var parts = (c.Option ?? "").Split('|');
  if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) return "Invalid value";
  if (!(EditAddress.FindThing(id) is MapPortal portal) || !portal.Spawned) return "The target no longer exists";
  var dialog = new Dialog_EnterPortal(portal);
  epRecache.Invoke(dialog, null);
  var error = SetCounts(epTransferables(dialog), parts[1]);
  if (error != null) return error;
  Replaying = true;
  try { return (bool)epAccept.Invoke(dialog, null) ? null : "Could not send through the portal"; }
  finally { Replaying = false; }
 }

 // ---- caravans ----

 /// <summary>The send or reform button of the caravan window. Returns what the method should return.</summary>
 internal static bool CaptureCaravan(Dialog_FormCaravan dialog, bool reform) {
  var transferables = fcTransferables(dialog);
  var pawns = TransferableUtility.GetPawnsFromTransferables(transferables);
  if (!(bool)fcCheck.Invoke(dialog, new object[] { pawns })) return false;
  return Send(DialogSync.Op.FormCaravan, fcMap(dialog), reform ? 1 : 0, CaravanOption(dialog));
 }

 /// <summary>Everything chosen in the caravan window, as text. BuildCaravan makes the same window again from it.</summary>
 internal static string CaravanOption(Dialog_FormCaravan dialog) {
  var meeting = fcMeeting(dialog);
  return (fcReform(dialog) ? "1" : "0") + "|" + (fcAboutToBeRemoved(dialog) ? "1" : "0") + "|"
   + (meeting.IsValid ? meeting.x.ToString(CultureInfo.InvariantCulture) + "," + meeting.z.ToString(CultureInfo.InvariantCulture) : "-") + "|"
   + Tile(fcDestination(dialog)) + "|" + Tile(fcStart(dialog)) + "|" + Counts(fcTransferables(dialog));
 }

 internal static string? ApplyCaravan(Intent c) {
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (map == null) return "Map no longer exists";
  var error = BuildCaravan(map, c.Option ?? "", out var dialog);
  if (error != null) return error;
  Replaying = true;
  try { return (bool)(c.X == 1 ? fcReformCaravan : fcSend).Invoke(dialog, null) ? null : "The caravan could not be formed"; }
  finally { Replaying = false; }
 }

 internal static string? BuildCaravan(Map map, string option, out Dialog_FormCaravan dialog) {
  dialog = null!;
  var parts = option.Split('|');
  if (parts.Length != 6) return "Invalid value";
  IntVec3? meeting = null;
  if (parts[2] != "-") {
   var xz = parts[2].Split(',');
   if (xz.Length == 2 && int.TryParse(xz[0], out int mx) && int.TryParse(xz[1], out int mz)) meeting = new IntVec3(mx, 0, mz);
  }
  dialog = new Dialog_FormCaravan(map, parts[0] == "1", null, parts[1] == "1", meeting);
  fcDestination(dialog) = Tile(parts[3]);
  fcStart(dialog) = Tile(parts[4]);
  fcRecache.Invoke(dialog, null);
  return SetCounts(fcTransferables(dialog), parts[5]);
 }
}

[HarmonyPatch(typeof(Dialog_LoadTransporters), "TryAccept")]
static class LoadTransportersAcceptPatch {
 static bool Prefix(Dialog_LoadTransporters __instance, ref bool __result) {
  if (TransferSync.Replaying || !EditWatch.Active) return true;
  __result = TransferSync.CaptureLoad(__instance);
  return false;
 }
}

[HarmonyPatch(typeof(Dialog_EnterPortal), "TryAccept")]
static class EnterPortalAcceptPatch {
 static bool Prefix(Dialog_EnterPortal __instance, ref bool __result) {
  if (TransferSync.Replaying || !EditWatch.Active) return true;
  __result = TransferSync.CapturePortal(__instance);
  return false;
 }
}

[HarmonyPatch(typeof(Dialog_FormCaravan), "TryFormAndSendCaravan")]
static class FormCaravanSendPatch {
 static bool Prefix(Dialog_FormCaravan __instance, ref bool __result) {
  if (TransferSync.Replaying || !EditWatch.Active) return true;
  __result = TransferSync.CaptureCaravan(__instance, false);
  return false;
 }
}

[HarmonyPatch(typeof(Dialog_FormCaravan), "TryReformCaravan")]
static class FormCaravanReformPatch {
 static bool Prefix(Dialog_FormCaravan __instance, ref bool __result) {
  if (TransferSync.Replaying || !EditWatch.Active) return true;
  __result = TransferSync.CaptureCaravan(__instance, true);
  return false;
 }
}
}

namespace RimCoop {
/// <summary>
/// Moving a caravan on the world map (a click or a world right-click menu ends in
/// Caravan_PathFollower.StartPath with an optional arrival action: enter, trade, attack, visit, offer
/// gifts...). A player's StartPath becomes a Dialog command; every arrival action is rebuilt from its
/// type and the single world object (or world object component) it was made for.
/// </summary>
internal static class CaravanOrders {
 internal static bool Replaying;
 static readonly AccessTools.FieldRef<RimWorld.Planet.Caravan_PathFollower, RimWorld.Planet.Caravan> caravanOf = AccessTools.FieldRefAccess<RimWorld.Planet.Caravan_PathFollower, RimWorld.Planet.Caravan>("caravan");

 /// <summary>"&lt;type&gt;|o&lt;id&gt;" or "&lt;type&gt;|c&lt;id&gt;:&lt;compType&gt;" for an action built from a world object (component); "-" for none; null when it cannot be rebuilt.</summary>
 static string? EncodeAction(RimWorld.Planet.CaravanArrivalAction? action) {
  if (action == null) return "-";
  var type = action.GetType();
  foreach (var field in AccessTools.GetDeclaredFields(type)) {
   var value = field.GetValue(action);
   if (value is RimWorld.Planet.WorldObject wo && type.GetConstructor(new[] { field.FieldType }) != null) return type.FullName + "|o" + wo.ID;
   if (value is RimWorld.Planet.WorldObjectComp comp && comp.parent != null && type.GetConstructor(new[] { field.FieldType }) != null) return type.FullName + "|c" + comp.parent.ID + ":" + comp.GetType().FullName;
  }
  // Any other action (mods, actions with several targets): every field, rebuilt through its save constructor.
  var fields = JobSync.EncodeFields(action);
  return fields == null ? null : "g" + fields;
 }

 static RimWorld.Planet.CaravanArrivalAction? DecodeAction(string text, out string? error) {
  error = null;
  if (text == "-") return null;
  if (text.StartsWith("g", StringComparison.Ordinal)) {
   try { return JobSync.DecodeFields<RimWorld.Planet.CaravanArrivalAction>(text.Substring(1)); }
   catch { error = "The target no longer exists"; return null; }
  }
  var p = text.Split('|');
  var type = p.Length == 2 ? GenTypes.GetTypeInAnyAssembly(p[0]) : null;
  if (type == null || !typeof(RimWorld.Planet.CaravanArrivalAction).IsAssignableFrom(type)) { error = "Invalid value"; return null; }
  object? arg = null;
  if (p[1].StartsWith("o", StringComparison.Ordinal) && int.TryParse(p[1].Substring(1), out int oid)) arg = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == oid);
  else if (p[1].StartsWith("c", StringComparison.Ordinal)) {
   var q = p[1].Substring(1).Split(':');
   var wo = q.Length == 2 && int.TryParse(q[0], out int cid) ? Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == cid) : null;
   arg = wo?.AllComps.FirstOrDefault(c => c.GetType().FullName == q[1]);
  }
  if (arg == null) { error = "The target no longer exists"; return null; }
  var ctor = type.GetConstructors().FirstOrDefault(k => k.GetParameters().Length == 1 && k.GetParameters()[0].ParameterType.IsInstanceOfType(arg));
  if (ctor == null) { error = "Invalid value"; return null; }
  return (RimWorld.Planet.CaravanArrivalAction)ctor.Invoke(new[] { arg });
 }

 /// <summary>StartPath from this player's input: sent instead of run. Returns true when captured.</summary>
 internal static bool Capture(RimWorld.Planet.Caravan_PathFollower pather, RimWorld.Planet.PlanetTile tile, RimWorld.Planet.CaravanArrivalAction? action, bool repath, bool resetPause) {
  if (Replaying || !EditWatch.Active || !NativeInputEvent.IsPlayerInput()) return false;
  var caravan = caravanOf(pather);
  if (caravan == null || caravan.Faction != Faction.OfPlayer) return false;
  var encoded = EncodeAction(action);
  if (encoded == null) { Session.Notify("This caravan order is not synchronized in co-op yet"); return true; }
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, 0, x: repath ? 1 : 0, z: resetPause ? 1 : 0, value: (int)DialogSync.Op.CaravanPath, target: caravan.ID, mapId: map,
   option: WorldTargets.Encode(new RimWorld.Planet.GlobalTargetInfo(tile)) + "\u001f" + encoded);
  return true;
 }

 internal static string? Apply(Intent c) {
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(k => k.ID == c.Target);
  if (caravan == null) return "The target no longer exists";
  var parts = (c.Option ?? "").Split('\u001f');
  if (parts.Length != 2 || !WorldTargets.TryDecode(parts[0], out var tile) || !tile.Tile.Valid) return "Invalid value";
  var action = DecodeAction(parts[1], out var error);
  if (error != null) return error;
  Replaying = true;
  try { return caravan.pather.StartPath(tile.Tile, action, c.X == 1, c.Z == 1) ? null : "The caravan cannot go there"; }
  finally { Replaying = false; }
 }
}

[HarmonyPatch(typeof(RimWorld.Planet.Caravan_PathFollower), nameof(RimWorld.Planet.Caravan_PathFollower.StartPath))]
static class CaravanPathInputPatch {
 static bool Prefix(RimWorld.Planet.Caravan_PathFollower __instance, RimWorld.Planet.PlanetTile destTile, RimWorld.Planet.CaravanArrivalAction arrivalAction, bool repathImmediately, bool resetPauseStatus, ref bool __result) {
  if (!CaravanOrders.Capture(__instance, destTile, arrivalAction, repathImmediately, resetPauseStatus)) return true;
  __result = true;
  return false;
 }
}
}

namespace RimCoop {
/// <summary>Splitting a caravan: the split window's accept becomes a Dialog command, like forming one.</summary>
internal static class SplitCaravanSync {
 internal static bool Replaying;
 static readonly AccessTools.FieldRef<RimWorld.Planet.Dialog_SplitCaravan, RimWorld.Planet.Caravan> caravan = AccessTools.FieldRefAccess<RimWorld.Planet.Dialog_SplitCaravan, RimWorld.Planet.Caravan>("caravan");
 static readonly AccessTools.FieldRef<RimWorld.Planet.Dialog_SplitCaravan, List<TransferableOneWay>> transferables = AccessTools.FieldRefAccess<RimWorld.Planet.Dialog_SplitCaravan, List<TransferableOneWay>>("transferables");
 static readonly MethodInfo recache = AccessTools.Method(typeof(RimWorld.Planet.Dialog_SplitCaravan), "CalculateAndRecacheTransferables");
 static readonly MethodInfo split = AccessTools.Method(typeof(RimWorld.Planet.Dialog_SplitCaravan), "TrySplitCaravan");

 internal static bool Capture(RimWorld.Planet.Dialog_SplitCaravan dialog) {
  var counts = string.Join(";", transferables(dialog).Where(t => t.CountToTransfer > 0 && t.AnyThing != null).Select(t => t.AnyThing.thingIDNumber + "=" + t.CountToTransfer));
  if (counts.Length > 7800) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return false; }
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.SplitCaravan, target: caravan(dialog).ID, mapId: map, option: counts);
  return true;
 }

 internal static string? Apply(Intent c) {
  var target = Find.WorldObjects.Caravans.FirstOrDefault(k => k.ID == c.Target);
  if (target == null) return "The target no longer exists";
  var dialog = new RimWorld.Planet.Dialog_SplitCaravan(target);
  recache.Invoke(dialog, null);
  var list = transferables(dialog);
  var byId = new Dictionary<int, TransferableOneWay>();
  foreach (var t in list) foreach (var thing in t.things) if (thing != null && !byId.ContainsKey(thing.thingIDNumber)) byId[thing.thingIDNumber] = t;
  foreach (var entry in (c.Option ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   int eq = entry.IndexOf('=');
   if (eq <= 0 || !int.TryParse(entry.Substring(0, eq), out int id) || !int.TryParse(entry.Substring(eq + 1), out int count)) return "Invalid value";
   if (!byId.TryGetValue(id, out var t)) return "A thing to send is no longer available";
   if (!t.CanAdjustTo(count).Accepted) return "A thing to send is no longer available";
   t.AdjustTo(count);
  }
  Replaying = true;
  try { return (bool)split.Invoke(dialog, null) ? null : "The caravan could not be split"; }
  finally { Replaying = false; }
 }
}

[HarmonyPatch(typeof(RimWorld.Planet.Dialog_SplitCaravan), "TrySplitCaravan")]
static class SplitCaravanPatch {
 static bool Prefix(RimWorld.Planet.Dialog_SplitCaravan __instance, ref bool __result) {
  if (SplitCaravanSync.Replaying || !EditWatch.Active) return true;
  __result = SplitCaravanSync.Capture(__instance);
  return false;
 }
}
}

namespace RimCoop {
/// <summary>
/// The world map's right-click menu for a selected caravan: every option comes from one world object
/// under the mouse (WorldObject.GetFloatMenuOptions). The menu stays local; the option the player
/// picks becomes a Dialog "WorldOption" command (op 20) naming the caravan, the world object and the
/// option's place in that object's list, and every peer picks the same option at the same tick.
/// </summary>
internal static class WorldMenuSync {
 internal static bool Make(RimWorld.Planet.Caravan caravan, out bool shown) {
  shown = false;
  if (!EditWatch.Active || !NativeInputEvent.IsPlayerInput() || !caravan.IsPlayerControlled) return false;
  var mouse = UI.MousePositionOnUI;
  var options = Options(caravan, RimWorld.Planet.GenWorldUI.WorldObjectsUnderMouse(mouse));
  if (options.Count > 0) { Find.WindowStack.Add(new FloatMenuWorld(options, caravan.LabelCap, mouse)); shown = true; }
  return true;
 }

 /// <summary>The menu's options for these world objects, each one sending its choice instead of running it.</summary>
 internal static List<FloatMenuOption> Options(RimWorld.Planet.Caravan caravan, IEnumerable<RimWorld.Planet.WorldObject> objects) {
  var options = new List<FloatMenuOption>();
  foreach (var wo in objects) {
   int index = 0;
   foreach (var o in wo.GetFloatMenuOptions(caravan)) {
    int i = index++;
    var original = o; var target = wo;
    if (o.action != null && !o.Disabled) o.action = () => Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.WorldOption, def: original.Label ?? "", target: caravan.ID, mapId: (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "",
     option: target.ID.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
    options.Add(o);
   }
  }
  return options;
 }

 internal static string? Apply(Intent c) {
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(k => k.ID == c.Target);
  var p = (c.Option ?? "").Split('|');
  if (caravan == null || p.Length != 2) return "The target no longer exists";
  var wo = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID.ToString(System.Globalization.CultureInfo.InvariantCulture) == p[0]);
  if (wo == null) return "The target no longer exists";
  var options = wo.GetFloatMenuOptions(caravan).ToList();
  var option = options.ElementAtOrDefault(int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture));
  // The list may have changed while the menu was open: the name must still match (all players share one language).
  if (option == null || (option.Label ?? "") != c.Def) {
   var named = options.Where(o => (o.Label ?? "") == c.Def).ToList();
   if (named.Count != 1) return "This order changed before it was chosen; open the menu again";
   option = named[0];
  }
  if (option.Disabled || option.action == null) return "This choice is no longer available";
  option.action();
  return null;
 }
}

[HarmonyPatch(typeof(RimWorld.Planet.FloatMenuMakerWorld), nameof(RimWorld.Planet.FloatMenuMakerWorld.TryMakeFloatMenu))]
static class WorldMenuPatch {
 static bool Prefix(RimWorld.Planet.Caravan caravan, ref bool __result) {
  if (!WorldMenuSync.Make(caravan, out bool shown)) return true;
  __result = shown;
  return false;
 }
}
}
