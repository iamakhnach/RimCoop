using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Nice Inventory Tab replaces the gear tab. Every action in it — wear, take off to the inventory, drop,
/// equip a weapon from the inventory or put it away, order a piece of apparel at a workbench — calls one of
/// the static NiceInventoryTab.CommandUtility.Command* methods with pawns, things and defs. Those methods
/// are synchronized whole (<see cref="MpApi.MpBridge.SyncMethod"/>): the player's call is sent, every peer
/// runs it at the same tick, and the jobs, drops and bills it makes are the same everywhere.
/// </summary>
internal static class NiceInventoryTabSupport {
 internal const string PackageId = "Andromeda.NiceInventoryTab";

 internal static void Register() {
  var type = AccessTools.TypeByName("NiceInventoryTab.CommandUtility");
  if (type == null) { Log.Warning("[RimCoop] Nice Inventory Tab: CommandUtility not found; its actions are not synchronized."); return; }
  int n = 0;
  foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
   .Where(m => m.Name.StartsWith("Command", StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetMethodBody() != null)) {
   // Inventory Management puts its "drop some" slider in front of CommandDrop (Shift): the slider opens
   // locally and its confirmation is synchronized by QuickUnloadSupport.
   Func<object?[], bool>? local = m.Name == "CommandDrop" ? args => args.Length > 1 && args[1] is Thing t && QuickUnloadSupport.SliderWouldOpen(t) : null;
   MpApi.MpBridge.SyncMethod(m, local); n++;
  }
  Log.Message("[RimCoop] Co-op support for Nice Inventory Tab enabled (" + n + " actions).");
 }
}
}
