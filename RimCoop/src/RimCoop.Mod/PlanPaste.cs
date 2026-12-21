using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Pasting copied plans. The paste tool is made from the player's selection and is in no architect menu, so a new one
/// on another computer is empty: the command carries the copied shape (size, rotation and each colour's cells).
/// </summary>
internal static class PlanPaste {
 internal const string Prefix = "planpaste:";
 static readonly Type? tool = GenTypes.GetTypeInAnyAssembly("Designator_Plan_CopySelectionPaste");

 internal static bool Is(Designator d) => tool != null && tool.IsInstanceOfType(d);

 static object Get(Designator d, string name) => AccessTools.Field(tool, name).GetValue(d);
 static void Set(Designator d, string name, object value) => AccessTools.Field(tool, name).SetValue(d, value);

 internal static bool Submit(Designator d, IntVec3 cell, Map map) {
  var grid = (List<ColorDef?>)Get(d, "grid");
  var indices = (CellIndices)Get(d, "indices");
  var rotation = (Rot4)Get(d, "rotation");
  int width = indices[new IntVec3(0, 0, 1)], height = width > 0 ? indices.NumGridCells / width : 0;
  var colors = new Dictionary<ColorDef, StringBuilder>();
  for (int i = 0; i < grid.Count;) {
   var color = grid[i];
   int from = i;
   while (i < grid.Count && grid[i] == color) i++;
   if (color == null) continue;
   if (!colors.TryGetValue(color, out var runs)) colors[color] = runs = new StringBuilder();
   if (runs.Length > 0) runs.Append(',');
   runs.Append(from).Append('.').Append(i - from);
  }
  string shape = width + ";" + height + ";" + rotation.AsInt + string.Concat(colors.Select(c => ";" + c.Key.defName + "=" + c.Value));
  if (colors.Count == 0) return false;
  if (Wire.TextBytes(shape) > Wire.MaxTextBytes) { Session.Notify("This copied plan is too large to synchronize; copy a smaller part"); return false; }
  var targets = new List<BatchTarget> { new BatchTarget { X = cell.x, Z = cell.z } };
  Session.SubmitLockstep(ActionKind.Designator, 0, value: (int)NativeDesignatorInputPatch.Mode.SingleCell, def: Prefix, stuff: shape, mapId: map.uniqueID.ToString(), option: TargetList.Encode(targets));
  return false;
 }

 internal static string? Apply(Intent c, Map map) {
  if (tool == null) return "Designator unavailable on this peer";
  var parts = (c.Stuff ?? "").Split(';');
  if (parts.Length < 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
   || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int rotation) || width < 1 || height < 1 || (long)width * height > 1_000_000) return "Invalid value";
  var grid = new List<ColorDef?>(new ColorDef?[width * height]);
  var colors = new HashSet<ColorDef>();
  foreach (var part in parts.Skip(3)) {
   var pair = part.Split('=');
   var color = pair.Length == 2 ? DefDatabase<ColorDef>.GetNamedSilentFail(pair[0]) : null;
   if (color == null) return "Invalid value";
   colors.Add(color);
   foreach (var run in pair[1].Split(',')) {
    var at = run.Split('.');
    if (at.Length != 2 || !int.TryParse(at[0], out int from) || !int.TryParse(at[1], out int count) || from < 0 || count < 1 || count > grid.Count - from) return "Invalid value";
    for (int i = from; i < from + count; i++) grid[i] = color;
   }
  }
  List<BatchTarget> targets;
  try { targets = TargetList.Decode(c.Option); } catch (System.IO.InvalidDataException) { return "Invalid target list"; }
  if (targets.Count != 1) return "Invalid cell";
  var cell = new IntVec3(targets[0].X, 0, targets[0].Z);
  if (!cell.InBounds(map)) return "Invalid cell";
  var designator = (Designator)Activator.CreateInstance(tool);
  Set(designator, "grid", grid);
  Set(designator, "colors", colors);
  Set(designator, "indices", new CellIndices(width, height));
  Set(designator, "rotation", new Rot4(rotation & 3));
  var accepted = designator.CanDesignateCell(cell);
  if (!accepted.Accepted) return string.IsNullOrEmpty(accepted.Reason) ? "Cannot designate this cell" : accepted.Reason;
  designator.DesignateSingleCell(cell);
  designator.Finalize(true);
  return null;
 }
}
}
