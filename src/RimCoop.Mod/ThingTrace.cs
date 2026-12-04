using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Desync diagnostics: every thing that appears on or leaves a map (and every filth that thickens or
/// thins) while lockstep owns the clock, with tick, map, cell and the game code that caused it. The
/// events since the previous digest go into the desync breakdown (not into the hash), one line per
/// event, keyed by tick and order within the tick. When two peers disagree, the first differing line
/// names the first event that happened on one peer only, and the method chain that made it.
/// Seen in the 27–28 Nov logs: Filth_Blood, Filth_Slime, GlowPod, Fire and Spark counts differing by
/// one with no hint where they came from.
/// </summary>
internal static class ThingTrace {
 const int MaxEvents = 400, Frames = 4;
 static readonly List<(int tick, string text)> events = new List<(int, string)>();
 static object? game;
 static int lastTick = -1, seqInTick;
 // Walking the stack costs most of a trace line; the first events of each window carry it, a flood of spawns does not pay for it.
 static int callerBudget = 120;

 /// <summary>Peers start from the same checkpoint: forget what happened before it.</summary>
 internal static void Reset() { events.Clear(); game = Current.Game; lastTick = -1; seqInTick = 0; }

 internal static void Record(char op, Thing t, Map? map, string extra = "") {
  try {
   if (map == null || Current.Game == null) return;
   if (!ReferenceEquals(game, Current.Game)) Reset();
   int tick = Find.TickManager.TicksGame;
   if (tick != lastTick) { lastTick = tick; seqInTick = 0; }
   if (events.Count >= MaxEvents) return;
   var pos = t.Position;
   string text = "map" + map.uniqueID + ".trace." + tick.ToString("D8") + "." + (seqInTick++).ToString("D3") + "="
    + op + t.def.defName + "@" + pos.x + "," + pos.z + extra + (Session.InSimulation ? "" : " OUTSIDE-SIM") + " via " + (callerBudget-- > 0 ? Caller() : "-");
   events.Add((tick, text));
  } catch { }
 }

 /// <summary>An event that is not a thing appearing or leaving (a fire start attempt): the line says what the game saw.</summary>
 internal static void RecordText(char op, string what, IntVec3 pos, Map map, string extra) {
  try {
   if (Current.Game == null) return;
   if (!ReferenceEquals(game, Current.Game)) Reset();
   int tick = Find.TickManager.TicksGame;
   if (tick != lastTick) { lastTick = tick; seqInTick = 0; }
   if (events.Count >= MaxEvents) return;
   events.Add((tick, "map" + map.uniqueID + ".trace." + tick.ToString("D8") + "." + (seqInTick++).ToString("D3") + "="
    + op + what + "@" + pos.x + "," + pos.z + extra + (Session.InSimulation ? "" : " OUTSIDE-SIM")));
  } catch { }
 }

 /// <summary>Cheap pre-check for callers that build text: room left, and at most 4 lines per tick so a big fire cannot crowd out other events.</summary>
 internal static bool RoomForText(int tick) {
  if (events.Count >= MaxEvents - 100) return false;
  if (tick != textTick) { textTick = tick; textInTick = 0; }
  return ++textInTick <= 4;
 }
 static int textTick = -1, textInTick;

 static readonly HashSet<string> skipTypes = new HashSet<string>(StringComparer.Ordinal) {
  "RimCoop.ThingTrace", "Verse.Thing", "Verse.ThingWithComps", "RimWorld.Filth", "Verse.GenSpawn", "Verse.GenPlace",
  "Verse.Building", "Verse.Pawn", "RimWorld.Fire", "Verse.AttachableThing", "RimWorld.Plant", "Verse.Projectile",
 };

 static string Caller() {
  var frames = new StackTrace(2, false).GetFrames() ?? Array.Empty<StackFrame>();
  var names = new List<string>(Frames);
  foreach (var f in frames) {
   var m = f.GetMethod();
   if (m == null) continue;
   string type = m.DeclaringType?.FullName ?? "";
   string name = type.Length == 0 ? m.Name : type + "." + m.Name;
   if (name.StartsWith("HarmonyLib.", StringComparison.Ordinal) || skipTypes.Contains(type)) continue;
   int dmd = name.IndexOf("_Patch", StringComparison.Ordinal);
   if (dmd > 0) name = name.Substring(0, dmd);
   // Leave out the namespaces: shorter lines, the class and method are enough to find the code.
   int dot = name.LastIndexOf('.', Math.Max(0, name.LastIndexOf('.') - 1));
   names.Add(dot >= 0 ? name.Substring(dot + 1) : name);
   if (names.Count >= Frames) break;
  }
  return string.Join("<", names);
 }

 /// <summary>Breakdown lines for the digest at <paramref name="tick"/>; the window then starts over.</summary>
 internal static void Flush(int tick, int window, List<string> detail) {
  if (!ReferenceEquals(game, Current.Game)) { Reset(); return; }
  int from = tick - window;
  bool full = events.Count >= MaxEvents;
  foreach (var e in events) if (e.tick >= from && e.tick <= tick) detail.Add(e.text);
  if (full) detail.Add("trace.full=" + MaxEvents + " events, later ones not listed");
  events.RemoveAll(e => e.tick <= tick);
  callerBudget = 120;
 }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.SpawnSetup))]
static class ThingTraceSpawn {
 static void Postfix(Thing __instance, Map map, bool respawningAfterLoad) {
  if (respawningAfterLoad || !Session.LockstepControllingClock) return;
  if (__instance is Pawn) return; // pawns are compared one by one in the breakdown already
  var t = __instance;
  if (t.def.category == ThingCategory.Mote) return;
  if (t.def.category == ThingCategory.Projectile && !(t is Spark)) return;
  ThingTrace.Record('+', t, map, t is Filth f ? " x" + f.thickness : "");
 }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.DeSpawn))]
static class ThingTraceDespawn {
 static void Prefix(Thing __instance, DestroyMode mode) {
  if (!Session.LockstepControllingClock || __instance is Pawn || !__instance.Spawned) return;
  var t = __instance;
  if (t.def.category == ThingCategory.Mote) return;
  if (t.def.category == ThingCategory.Projectile && !(t is Spark)) return;
  ThingTrace.Record('-', t, t.Map, " " + mode);
 }
}

[HarmonyPatch(typeof(Filth), nameof(Filth.ThickenFilth))]
static class ThingTraceThicken {
 static void Postfix(Filth __instance) {
  if (Session.LockstepControllingClock && __instance.Spawned) ThingTrace.Record('^', __instance, __instance.Map, " x" + __instance.thickness);
 }
}

[HarmonyPatch(typeof(Filth), nameof(Filth.ThinFilth))]
static class ThingTraceThin {
 static void Prefix(Filth __instance) {
  if (Session.LockstepControllingClock && __instance.Spawned) ThingTrace.Record('v', __instance, __instance.Map, " x" + __instance.thickness);
 }
}

/// <summary>
/// A fire start attempt, with the numbers the game decided it by (the chance and what lies in the cell): when two peers
/// disagree about one fire, the first differing line shows which input of FireUtility.ChanceToStartFireIn differed.
/// </summary>
[HarmonyPatch(typeof(FireUtility), nameof(FireUtility.TryStartFireIn))]
static class ThingTraceFireStart {
 static void Prefix(IntVec3 c, Map map) {
  if (!Session.LockstepControllingClock || !Session.InSimulation || Current.Game == null) return;
  if (!ThingTrace.RoomForText(Find.TickManager.TicksGame)) return;
  try {
   float chance = FireUtility.ChanceToStartFireIn(c, map);
   var things = c.GetThingList(map);
   var text = new System.Text.StringBuilder(" chance=" + chance.ToString("F4") + " terrain=" + c.GetTerrain(map).defName + " [");
   for (int i = 0; i < things.Count && i < 8; i++) {
    var t = things[i];
    if (t.def.category == ThingCategory.Mote) continue;
    text.Append(t.def.defName).Append(':').Append(t.GetStatValue(StatDefOf.Flammability).ToString("F3")).Append(t.FlammableNow ? "" : "!").Append(' ');
   }
   ThingTrace.RecordText('?', "TryStartFireIn", c, map, text.Append(']').ToString());
  } catch { }
 }
}
}
