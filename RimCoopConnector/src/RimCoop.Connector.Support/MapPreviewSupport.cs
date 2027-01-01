using System;
using System.Reflection;
using HarmonyLib;

namespace RimCoop {
/// <summary>
/// Map Preview (also shipped inside Geological Landforms) draws a tile's map on its own thread, and while it does,
/// the game's "map being generated" and the generator's working data are that throwaway map. Shared ticks running
/// at the same moment would see them on that computer only, so the shared step waits for the picture to be ready.
/// </summary>
[HarmonyPatch]
static class MapPreviewSimulationWait {
 static Func<object?>? instance;
 static MethodInfo? wait;

 static bool Prepare() {
  var type = AccessTools.TypeByName("MapPreview.MapPreviewGenerator");
  if (type == null) return false;
  var getter = AccessTools.PropertyGetter(type, "Instance");
  wait = AccessTools.Method(type, "WaitUntilIdle");
  if (getter == null || wait == null) return false;
  instance = () => getter.Invoke(null, null);
  return true;
 }

 static MethodBase TargetMethod() => AccessTools.Method(typeof(SimMap), "Run");

 static void Prefix() {
  if (!Session.LockstepControllingClock) return;
  var generator = instance!();
  if (generator != null) wait!.Invoke(generator, new object[] { 10 });
 }
}
}
