using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// Mods with code of their own, played without RimCoop Connector: nothing supports them, so the games may
/// drift apart. Shown in the co-op window and in the lobby; hosting and joining stay possible. Translations
/// and mods of XML only need nothing and are not named. The same banner warns, with the connector present, about mods
/// whose co-op support comes from Multiplayer Compatibility when that mod is missing.
/// </summary>
internal static class NoConnectorWarning {
 static string[]? names;

 static string[] Names => names ??= ModHooks.Connected ? Array.Empty<string>() : LoadedModManager.RunningModsListForReading
  .Where(m => !m.IsOfficialMod && m.assemblies.loadedAssemblies.Count > 0 && !Own(m.PackageIdPlayerFacing))
  .Select(m => m.Name).ToArray();

 static bool Own(string id) {
  var plain = ModListDiff.Normalize(id);
  return plain == "brrainz.harmony" || plain == ModListDiff.RimCoopId || plain == ModListDiff.ConnectorId;
 }

 /// <summary>Draws the banner at the top of <paramref name="r"/> when there is something to warn about; returns its height.</summary>
 internal static float Draw(Rect r) {
  var mods = Names;
  string titleKey = "NoConnector.Title", textKey = "NoConnector.Text";
  if (mods.Length == 0) {
   // The connector is there, but mods that lean on Multiplayer Compatibility run without it.
   mods = ModHooks.NeedsMpCompat?.Invoke() ?? Array.Empty<string>();
   titleKey = "NoMpCompat.Title"; textKey = "NoMpCompat.Text";
  }
  if (mods.Length == 0) return 0f;
  const float button = 130f;
  float textWidth = r.width - button - 34f;
  string title = T(titleKey, mods.Length);
  string text = T(textKey, string.Join(", ", mods.Take(3)) + (mods.Length > 3 ? ", …" : ""));
  float height = Math.Max(54f, 30f + Text.CalcHeight(text, textWidth) + 8f);
  var box = new Rect(r.x, r.y, r.width, height);
  Widgets.DrawBoxSolid(box, new Color(Warn.r, Warn.g, Warn.b, 0.10f));
  Widgets.DrawBoxSolid(new Rect(box.x, box.y, 4f, box.height), Warn);
  Colored(new Rect(box.x + 16f, box.y + 6f, textWidth, 24f), title, Warn);
  Widgets.Label(new Rect(box.x + 16f, box.y + 28f, textWidth, height - 28f), text);
  if (Widgets.ButtonText(new Rect(box.xMax - button - 10f, box.y + (height - 30f) / 2f, button, 30f), T("Dup.Details")))
   Find.WindowStack.Add(new Dialog_MessageBox(title + "\n\n" + string.Join("\n", mods)));
  return height;
 }
}
}
