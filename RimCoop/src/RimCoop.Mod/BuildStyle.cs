using System;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// What the build tool carries besides the building and its material: the picked style, the ideology precept it
/// belongs to and the glow colour. It travels after the material name in the build command.
/// </summary>
internal static class BuildStyle {
 const char Mark = '\u001e';

 static object? Get(Designator_Build d, string name) => AccessTools.Field(typeof(Designator_Build), name)?.GetValue(d);
 static void Set(Designator_Build d, string name, object? value) => AccessTools.Field(typeof(Designator_Build), name)?.SetValue(d, value);

 internal static string Encode(Designator_Build d) {
  string text = "";
  if (Get(d, "sourcePrecept") is Precept precept) text += Mark + "precept=" + precept.Id.ToString(CultureInfo.InvariantCulture);
  if (Get(d, "styleDef") is ThingStyleDef style) text += Mark + "style=" + style.defName;
  if (Get(d, "styleOverridden") is true) text += Mark + "over=1";
  if (Get(d, "glowerColorOverride") is ColorInt c) text += Mark + "glow=" + string.Join(",", new[] { c.r, c.g, c.b, c.a }.Select(v => v.ToString(CultureInfo.InvariantCulture)));
  return text;
 }

 /// <summary>The material name alone.</summary>
 internal static string Material(string stuff) { int at = stuff.IndexOf(Mark); return at < 0 ? stuff : stuff.Substring(0, at); }

 internal static void Apply(Designator_Build d, string stuff) {
  foreach (var part in stuff.Split(Mark).Skip(1)) {
   int eq = part.IndexOf('=');
   if (eq < 0) continue;
   string key = part.Substring(0, eq), value = part.Substring(eq + 1);
   if (key == "precept" && int.TryParse(value, out int id)) {
    var precept = Find.IdeoManager.IdeosListForReading.SelectMany(i => i.PreceptsListForReading).FirstOrDefault(p => p.Id == id);
    if (precept is Precept_Building building) Set(d, "sourcePrecept", building);
   } else if (key == "style") Set(d, "styleDef", DefDatabase<ThingStyleDef>.GetNamedSilentFail(value));
   else if (key == "over") Set(d, "styleOverridden", true);
   else if (key == "glow") {
    var p = value.Split(',');
    if (p.Length == 4 && int.TryParse(p[0], out int r) && int.TryParse(p[1], out int g) && int.TryParse(p[2], out int b) && int.TryParse(p[3], out int a)) Set(d, "glowerColorOverride", (ColorInt?)new ColorInt(r, g, b, a));
   }
  }
 }
}
}
