#if RIMCOOP_QA
using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// tests/Integration/run.sh --chareditor (needs Character Editor in QA_MODS), with the --setup walk. On the
/// starting pawns page the guest opens the editor, every window of the guest's panel and every tab, presses
/// Enter in each and closes them; its pawns must stay unchanged. The host then changes the first pawn's hair
/// colour, and the guest must see it:
///   [RimCoop QA CE] window=AAddTrait opened=True
///   [RimCoop QA CE] PASS|FAIL …
/// </summary>
static class QaCharacterEditor {
 static readonly bool host = GenCommandLine.CommandLineArgPassed("rimcoopqacehost");
 static readonly bool guest = GenCommandLine.CommandLineArgPassed("rimcoopqaceguest");
 static float next, since = -1f;
 static int step;
 static bool done;
 static readonly Color Marked = new Color(0.9f, 0.1f, 0.8f);

 static Pawn? First => Current.Game?.InitData?.startingAndOptionalPawns.FirstOrDefault();
 static bool OnPawnsPage => Session.Hosting ? Find.WindowStack.Windows.Any(w => w is RimWorld.Page_ConfigureStartingPawns)
  : SetupMirror.Active && SetupMirror.MirrorType == "RimWorld.Page_ConfigureStartingPawns";
 static string Print() => (string)AccessTools.Method(typeof(SetupMirror), "PawnPrint").Invoke(null, new object[] { Current.Game.InitData });
 static bool changed;
 // The host may change its pawns meanwhile: only a difference from the last copy it sent is the guest's doing.
 static void Compare(string after) {
  string now_ = Print(), sent = (string)AccessTools.Field(typeof(SetupMirror), "loadedPrint").GetValue(null);
  if (now_ == sent) return;
  Log.Message("[RimCoop QA CE] pawns differ from the host's copy after " + after);
  changed = true;
 }

 // --chareditor-edit: in a running game the guest takes its turn, changes a colonist's hair and places a new
 // stack of steel (as the editor does: straight into its own game), applies; both must have it and stay in step.
 static readonly bool editHost = GenCommandLine.CommandLineArgPassed("rimcoopqaceedithost");
 static readonly bool editGuest = GenCommandLine.CommandLineArgPassed("rimcoopqaceeditguest");
 static readonly bool cancel = GenCommandLine.CommandLineArgPassed("rimcoopqacecancel");
 static int editedAtTick, editStep;

 static Pawn? Colonist => Find.CurrentMap?.mapPawns.FreeColonists.OrderBy(p => p.thingIDNumber).FirstOrDefault();
 static bool Marked_(Color c) => Mathf.Abs(c.r - Marked.r) < 0.01f && Mathf.Abs(c.b - Marked.b) < 0.01f;
 static string Steel() => string.Join(",", Find.CurrentMap.listerThings.ThingsOfDef(RimWorld.ThingDefOf.Plasteel).Select(t => t.thingIDNumber + "x" + t.stackCount).OrderBy(x => x));

 static void EditUpdate(float now) {
  if (Colonist == null || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
  if (since < 0) since = now;
  if (now - since > 240f) { done = true; Log.Message("[RimCoop QA CE] FAIL timed out at step " + editStep); return; }
  if (editGuest && editStep < 3) {
   if (editStep == 0 && now - since > 15f) { Session.GuestAskEdit(); if (Session.GuestEditBusy) editStep = 1; return; }
   if (editStep == 1 && Session.GuestEditing) {
    editedAtTick = Find.TickManager.TicksGame;
    Colonist.story.HairColor = Marked;
    Colonist.Drawer.renderer.SetAllGraphicsDirty();
    var thing = ThingMaker.MakeThing(RimWorld.ThingDefOf.Plasteel);
    thing.stackCount = 7;
    GenPlace.TryPlaceThing(thing, Colonist.Position, Find.CurrentMap, ThingPlaceMode.Near);
    Log.Message("[RimCoop QA CE] guest edited at tick " + editedAtTick + " plasteel=" + Steel());
    editStep = 2; next = now + 3f; return;
   }
   if (editStep == 2) { if (cancel) Session.GuestCancelEdit(); else Session.GuestApplyEdit(); editStep = 3; next = now + 15f; return; }
  }
  if (cancel) {
   // Cancelled: both end up without the edit, and the game runs on.
   if (editGuest && editStep < 3 || editHost && now - since < 45f) return;
   if (editedAtTick == 0 || editGuest && editStep == 3) { editStep = 4; editedAtTick = Find.TickManager.TicksGame; }
   if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
   if (Find.TickManager.TicksGame < editedAtTick + 600) return;
   done = true;
   bool gone = !Marked_(Colonist.story.HairColor) && Steel().Length == 0;
   Log.Message("[RimCoop QA CE] " + (gone && !Session.ClockFaulted ? "PASS" : "FAIL") + " " + (editHost ? "host" : "guest") + " is without the cancelled edit, plasteel=" + Steel());
   return;
  }
  // Both: the edit is in, and the game has run on for a while without a fault.
  if (!Marked_(Colonist.story.HairColor)) return;
  if (editGuest && editStep < 3) return;
  if (editedAtTick == 0) editedAtTick = Find.TickManager.TicksGame;
  if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
  if (Find.TickManager.TicksGame < editedAtTick + 900) return;
  done = true;
  Log.Message("[RimCoop QA CE] " + (Session.ClockFaulted ? "FAIL faulted" : "PASS") + " " + (editHost ? "host" : "guest") + " has the edit, plasteel=" + Steel() + " tick=" + Find.TickManager.TicksGame);
 }

 internal static void Update() {
  if ((editHost || editGuest) && !done) {
   if (Time.realtimeSinceStartup < next || editHost && (!Session.Hosting || since < 0 && Session.Players.Count < 2)) return;
   next = Time.realtimeSinceStartup + 1f;
   try { EditUpdate(Time.realtimeSinceStartup); }
   catch (Exception e) { done = true; Log.Message("[RimCoop QA CE] FAIL " + e.GetBaseException()); }
   return;
  }
  if (!host && !guest || done || Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting || Find.WindowStack == null || !OnPawnsPage) return;
  float now = Time.realtimeSinceStartup;
  if (now < next) return;
  next = now + 1f;
  try { if (host) Host(now); else Guest(now); }
  catch (Exception e) { done = true; Log.Message("[RimCoop QA CE] FAIL " + e.GetBaseException()); }
 }

 static void Host(float now) {
  if (!Session.Hosting || Session.Players.Count < 2 || First == null) return;
  if (since < 0) since = now;
  // After the guest's tour (about 70 s).
  if (now - since < 120f) return;
  done = true;
  First.story.HairColor = Marked;
  First.Drawer.renderer.SetAllGraphicsDirty();
  Log.Message("[RimCoop QA CE] host edited " + First.LabelShort);
 }

 static Window? Editor => Find.WindowStack.Windows.FirstOrDefault(CharacterEditorSupport.IsEditor);
 static void CloseOthers() {
  foreach (var w in Find.WindowStack.Windows.Where(w => w.GetType().FullName.StartsWith("CharacterEditor.") && !CharacterEditorSupport.IsEditor(w) || w is FloatMenu).ToList()) w.Close(false);
 }

 static void Shot(string name) {
  if (GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out string path)) ScreenCapture.CaptureScreenshot(path.Replace(".png", "-" + name + ".png"));
 }

 static void Guest(float now) {
  if (Session.Hosting || First == null) return;
  var methods = CharacterEditorSupport.WindowMethods.ToArray();
  if (since < 0) { since = now; next = now + 10f; return; }
  if (step == 0) {
   var api = AccessTools.Property(AccessTools.TypeByName("CharacterEditor.CEditor"), "API").GetValue(null);
   AccessTools.Method(api.GetType(), "StartEditor").Invoke(api, new object[] { First });
   Log.Message("[RimCoop QA CE] view methods=" + CharacterEditorSupport.ViewMethods().Count());
   step = 1; next = now + 3f; return;
  }
  if (step == 1) { Shot("editor"); step = 2; next = now + 2f; return; }
  int window = (step - 2) / 2;
  if (window < methods.Length) {
   var editor = Editor ?? throw new InvalidOperationException("the editor closed");
   if (step % 2 == 0) {
    int before = Find.WindowStack.Windows.Count;
    bool ran = CharacterEditorSupport.Open(editor, methods[window]);
    Log.Message("[RimCoop QA CE] window=" + methods[window] + " ran=" + ran + " opened=" + (Find.WindowStack.Windows.Count > before));
    next = now + 2f;
   } else {
    Compare(methods[window] + " opened");
    if (window < 2 || methods[window] == "AAddItem") Shot(methods[window]);
    Find.WindowStack.Notify_PressedAccept();
    Compare(methods[window] + " Enter");
    next = now + 1f;
   }
   if (step % 2 == 1) step++; else { step++; return; }
   next = now + 1f;
   LongEventHandler.ExecuteWhenFinished(CloseOthers);
   return;
  }
  int tab = step - 2 - methods.Length * 2;
  if (tab <= 8) Compare("tab " + (tab - 1));
  if (tab < 8) {
   var editor = Editor ?? throw new InvalidOperationException("the editor closed");
   var change = AccessTools.Method(editor.GetType(), "ATabwechsel");
   change.Invoke(editor, new[] { Enum.ToObject(change.GetParameters()[0].ParameterType, tab) });
   step++; return;
  }
  if (tab == 8) { Log.Message("[RimCoop QA CE] tour done, pawns unchanged=" + !changed); Shot("after-tour"); step++; return; }
  // Waiting for the host's edit to arrive with the next copy of the pawns.
  var color = First.story.HairColor;
  if (Mathf.Abs(color.r - Marked.r) < 0.01f && Mathf.Abs(color.b - Marked.b) < 0.01f) {
   done = true;
   Log.Message("[RimCoop QA CE] PASS the guest sees the host's edit, editorOpen=" + (Editor != null));
  } else if (now - since > 280f) { done = true; Log.Message("[RimCoop QA CE] FAIL the host's edit did not arrive"); }
 }
}
}
#endif
