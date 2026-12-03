#if RIMCOOP_QA
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// QA games must never open a browser, the Steam overlay or a folder: the main menu has links (the game's site, the
/// workshop, Discord), and the UI monkey presses every button it finds. Every method that opens an address is
/// replaced by a log line "[RimCoop QA LINK] blocked ...". Installed as early as the first frame, also in the main menu.
/// </summary>
static class QaNoLinks {
 static bool installed;
 static readonly string[] Names = { "OpenURL", "OpenUrl", "OpenWorkshopPage", "OpenSteamWorkshopPage", "OpenSteamWebPage", "ActivateGameOverlayToWebPage", "ActivateGameOverlayToStore", "ActivateGameOverlay" };

 static bool Block(MethodBase __originalMethod, object[] __args) {
  Log.Message("[RimCoop QA LINK] blocked " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + "(" + string.Join(", ", __args.Select(a => a?.ToString() ?? "null")) + ")");
  return false;
 }

 internal static void Update() {
  if (installed) return;
  installed = true;
  var h = new Harmony("stickeers.rimcoop.qa.nolinks");
  var block = new HarmonyMethod(typeof(QaNoLinks), nameof(Block)) { priority = Priority.First };
  int n = 0;
  foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) {
   string an = asm.GetName().Name ?? "";
   if (!(an == "Assembly-CSharp" || an.StartsWith("UnityEngine", StringComparison.Ordinal) || an.IndexOf("Steamworks", StringComparison.OrdinalIgnoreCase) >= 0 || an.IndexOf("Facepunch", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
   Type[] types;
   try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
   foreach (var t in types) {
    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)) {
     if (!Names.Contains(m.Name) || m.IsAbstract || m.ContainsGenericParameters) continue;
     try { h.Patch(m, prefix: block); n++; } catch (Exception e) { Log.Warning("[RimCoop QA LINK] cannot block " + t.Name + "." + m.Name + ": " + e.Message); }
    }
   }
  }
  Log.Message("[RimCoop QA LINK] blocked " + n + " methods that open an address");
 }
}
}
#endif
