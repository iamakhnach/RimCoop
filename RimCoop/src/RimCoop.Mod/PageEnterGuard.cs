using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's setup pages press "Next" on Enter wherever the keyboard focus is (Page.DoBottomButtons reads
/// the Accept key while the page draws; the starting site page does it in OnAcceptKeyPressed). Enter in a
/// text field — the lobby chat of the host bar, a pawn's name — then moved the setup on, and a few Enters
/// started the colony. While a text field has the focus, Enter only finishes the typing.
/// </summary>
internal static class PageEnterGuard {
 internal static bool Typing => GUIUtility.keyboardControl != 0;
}

[HarmonyPatch(typeof(Page), "DoBottomButtons")]
static class PageEnterGuardButtonsPatch {
 // The sixth argument is doNextOnKeypress.
 static void Prefix(ref bool __5) { if (PageEnterGuard.Typing) __5 = false; }
}

[HarmonyPatch]
static class PageEnterGuardAcceptPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(Page) }.Concat(GenTypes.AllSubclasses(typeof(Page)))) {
   var m = AccessTools.DeclaredMethod(t, nameof(Window.OnAcceptKeyPressed));
   if (m != null && !m.IsAbstract && m.GetMethodBody() != null) yield return m;
  }
 }
 static bool Prefix() => !PageEnterGuard.Typing;
}

/// <summary>
/// The starting site page draws Back / Next (and its other buttons) in ExtraOnGUI, before the windows: a
/// click on a window above them — the tile preview, the co-op bar — pressed the page's button underneath
/// too. While the mouse is over another window, those buttons get no clicks.
/// </summary>
[HarmonyPatch(typeof(Page_SelectStartingSite), nameof(Page_SelectStartingSite.ExtraOnGUI))]
static class SiteButtonsUnderWindowPatch {
 static void Prefix(out bool __state) {
  __state = false;
  var ev = Event.current;
  if (ev == null || !(ev.isMouse || ev.type == EventType.ScrollWheel)) return;
  if (!Find.WindowStack.MouseObscuredNow) return;
  ev.type = EventType.Ignore;
  __state = true;
 }
 static void Finalizer(bool __state) { if (__state && Event.current != null) Event.current.type = EventType.Used; }
}
}
