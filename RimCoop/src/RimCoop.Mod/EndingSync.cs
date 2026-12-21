using System;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's ending countdowns (the ship launch, the Archonexus) count real seconds each frame (Time.deltaTime), outside
/// the shared simulation: every player's countdown ended at a different tick, and what the end does to the world
/// (the ship is destroyed, the colonists leave the map) happened at different ticks, a desync on the way to the credits.
/// In a co-op game the countdown counts ticks instead: the shared clock takes one sixtieth of a second off it every
/// tick, and the end runs inside the simulation at the same tick for everyone. The white fade of the screen stays each
/// player's own picture, started by the same command.
/// </summary>
internal static class EndingSync {
 sealed class Countdown {
  internal readonly string Name; internal readonly FieldInfo? Left; internal readonly MethodInfo? End;
  internal Countdown(Type? type, string end) {
   Name = type?.Name ?? "?";
   Left = type == null ? null : AccessTools.Field(type, "timeLeft");
   End = type == null ? null : AccessTools.Method(type, end);
  }
  internal bool Ready => Left != null && End != null;
 }

 static readonly Countdown[] countdowns = {
  new Countdown(typeof(ShipCountdown), "CountdownEnded"),
  new Countdown(AccessTools.TypeByName("RimWorld.ArchonexusCountdown"), "EndGame"),
 };

 /// <summary>Shared simulation, once per tick (after the game's own tick).</summary>
 internal static void Tick() {
  foreach (var c in countdowns) {
   if (!c.Ready) continue;
   float left = (float)c.Left!.GetValue(null);
   if (left <= 0f) continue;
   left -= 1f / 60f;
   c.Left.SetValue(null, left);
   if (left > 0f) continue;
   CoopLog.Write("MOD", "Ending countdown " + c.Name + " ended at tick " + Find.TickManager.TicksGame + " in the shared simulation.");
   try { c.End!.Invoke(null, null); }
   catch (Exception e) { Log.Error("[RimCoop] Ending " + c.Name + " failed: " + e.GetBaseException().Message); }
  }
 }

 internal static bool Active => Session.LockstepControllingClock;
}

[HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
static class EndingSyncTickPatch {
 static void Postfix() { if (Session.InSimulation) EndingSync.Tick(); }
}

[HarmonyPatch(typeof(ShipCountdown), nameof(ShipCountdown.ShipCountdownUpdate))]
static class ShipCountdownRealtimePatch {
 static bool Prefix() => !EndingSync.Active;
}

[HarmonyPatch]
static class ArchonexusCountdownRealtimePatch {
 static MethodBase? TargetMethod() => AccessTools.Method("RimWorld.ArchonexusCountdown:ArchonexusCountdownUpdate");
 static bool Prepare() => TargetMethod() != null;
 static bool Prefix() => !EndingSync.Active;
}
}
