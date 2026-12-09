#if RIMCOOP_QA
using HarmonyLib;
using RimWorld;
using System.Linq;
using UnityEngine;
using Verse;
namespace RimCoop {
// -rimcoopqamoveprobe: the guest picks up a building with the move tool; both sides log what the cursor carries.
static class QaMovePreview {
 static double next, start;
 static bool picked;
 static IntVec3 origin;
 static int shots, step;
 internal static void Update() {
  if (!GenCommandLine.CommandLineArgPassed("rimcoopqamoveprobe") || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
  double now = Time.realtimeSinceStartup;
  if (start == 0) start = now;
  if (now < next) return;
  next = now + 3;
  if (Session.Hosting) {
   foreach (var c in Session.OtherCursors)
    Log.Message("[RimCoop QA MOVE HOST] other map=" + c.Map + " (mine " + Find.CurrentMap.uniqueID + ") at=" + c.X.ToString("F1") + "," + c.Z.ToString("F1") + " def='" + c.PlacingDef + "' stuff='" + c.PlacingStuff + "' tool=" + c.UsingTool + " selected=" + c.Things.Count);
   // Look where the guest points and save a picture of what the host sees.
   var mover = Session.OtherCursors.FirstOrDefault(c => c.PlacingDef.Length > 0 && c.Map == Find.CurrentMap.uniqueID);
   if (mover != null && shots < 3) {
    Find.CameraDriver.SetRootPosAndSize(new Vector3(mover.X, 0f, mover.Z), 12f);
    if (step++ > 0) { shots++; ScreenshotTaker.QueueSilentScreenshot(); Log.Message("[RimCoop QA MOVE HOST] screenshot " + shots); }
   }
   return;
  }
  if (!Session.Connected || now - start < 8) return;
  if (!picked) {
   var building = Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist).FirstOrDefault(b => b.def.Minifiable && b.def.installBlueprintDef != null);
   if (building == null) { Log.Message("[RimCoop QA MOVE CLIENT] no minifiable building"); return; }
   picked = true;
   Current.Game.CurrentMap = building.Map;
   Find.CameraDriver.JumpToCurrentMapLoc(building.Position);
   origin = building.Position;
   Find.Selector.ClearSelection();
   Find.Selector.Select(building, false, false);
   Find.DesignatorManager.Select(InstallationDesignatorDatabase.DesignatorFor(building.def));
   Log.Message("[RimCoop QA MOVE CLIENT] moving " + building.def.defName);
  }
  // The window is not under the real mouse: point near the building, one cell further each time.
  DevTools.CheatMouse = (origin + new IntVec3(2 + step++ % 4, 0, 2)).ToVector3Shifted();
  string sent;
  try {
   var own = (Core.CursorInfo?)AccessTools.Method(typeof(Session), "OwnCursor").Invoke(null, null);
   sent = own == null ? "nothing" : "def='" + own.PlacingDef + "' at=" + own.X.ToString("F1") + "," + own.Z.ToString("F1");
   var probe = new Core.CursorInfo();
   PlacementPreview.Capture(probe);
  } catch (System.Exception e) { sent = "threw " + e; }
  Log.Message("[RimCoop QA MOVE CLIENT] tool=" + (Find.DesignatorManager.SelectedDesignator?.GetType().Name ?? "none") + " sends " + sent);
 }
}
}
#endif
