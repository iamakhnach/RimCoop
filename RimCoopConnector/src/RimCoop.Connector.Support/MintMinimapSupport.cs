using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Dubs Mint Minimap: the player's ping (button or hotkey) is marked for the Multiplayer API's method synchronization,
/// which RimCoop's bridge does not have, so only the player who pinged saw it. It is sent as dmm.ping. The mod's alert
/// ping on an attack comes from the simulation and is left as it is.
/// </summary>
internal static class MintMinimapSupport {
 internal const string PackageId = "dubwise.dubsmintminimap";
 const string PingKind = "dmm.ping";

 internal static readonly MethodInfo? Ping = AccessTools.TypeByName("DubsMintMinimap.MapPingTool") is { } tool
  ? AccessTools.DeclaredMethod(tool, "bint", new[] { typeof(IntVec3), typeof(int) }) : null;

 internal static void Register() { if (Ping != null) ModSupport.Register(PingKind, Apply); }

 internal static bool Send(IntVec3 cell, int mapId) {
  if (!MpApi.MpBridge.Capturing) return true;
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID == mapId);
  if (map == null || !cell.InBounds(map)) return true;
  ModSupport.Submit(PingKind, map, cell.x.ToString(CultureInfo.InvariantCulture) + "," + cell.z.ToString(CultureInfo.InvariantCulture));
  return false;
 }

 static string? Apply(Intent c) {
  var p = c.Option.Split(',');
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (p.Length != 2 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
      || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z) || map == null) return "Invalid command";
  var cell = new IntVec3(x, 0, z);
  if (!cell.InBounds(map)) return "Invalid command";
  try { Ping!.Invoke(null, new object[] { cell, map.uniqueID }); return null; }
  catch (TargetInvocationException e) { return "The ping failed: " + (e.InnerException?.Message ?? e.Message); }
 }
}

[ForMod(MintMinimapSupport.PackageId)]
[HarmonyPatch]
static class MintMinimapPingPatch {
 static bool Prepare() => MintMinimapSupport.Ping != null;
 static MethodBase TargetMethod() => MintMinimapSupport.Ping!;
 static bool Prefix(IntVec3 __0, int __1) => MintMinimapSupport.Send(__0, __1);
}
}
