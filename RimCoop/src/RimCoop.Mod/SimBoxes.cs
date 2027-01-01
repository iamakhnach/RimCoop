using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimCoop {
/// <summary>
/// "Are you sure?" windows and amount sliders that the shared simulation opens: a button, a right-click order or a
/// letter answer replayed on every peer, or a job. What their buttons do is a piece of game code that changes the
/// world, so it must run on every peer at the same tick, not only for the player who clicked.
///
/// Every peer keeps such a window with its original actions, numbered in opening order. Only the player who gave the
/// command sees it, and its buttons send the answer as a command. A window opened by the game itself (a job reaching
/// the monolith) becomes an entry of the decisions panel, where the first answer counts.
/// </summary>
internal static class SimBoxes {
 sealed class Box {
  public int Id;
  public string? Issuer;
  public string Map = "";
  public Window Window = null!;
  public readonly Dictionary<string, Action?> Actions = new Dictionary<string, Action?>();
  public Action<int>? Amount;
  public int From, To;
  public Action? Before;
 }

 // A window the player closes without an answer stays here until this many newer ones have opened.
 const int Kept = 64;
 static readonly List<Box> boxes = new List<Box>();
 static int seq;
 static Game? game;
 static readonly AccessTools.FieldRef<Dialog_Slider, Action<int>> sliderAction = AccessTools.FieldRefAccess<Dialog_Slider, Action<int>>("confirmAction");
 static readonly AccessTools.FieldRef<Dialog_Confirm, Action> confirmAction = AccessTools.FieldRefAccess<Dialog_Confirm, Action>("onConfirm");

 internal static void Release() { game = null; boxes.Clear(); }

 static void Check() {
  if (ReferenceEquals(game, Current.Game)) return;
  game = Current.Game; seq = 0; boxes.Clear();
 }

 /// <summary>How many such windows opened so far (changes when one opens).</summary>
 internal static int Opened { get { Check(); return seq; } }
 /// <summary>Runs before the answer to the window opened last: its action works on a list the game shares between windows.</summary>
 internal static void BeforeAnswer(Action prepare) { Check(); if (boxes.Count > 0) boxes[boxes.Count - 1].Before = prepare; }

 internal static bool IsBoxType(Type? type) => type != null && (typeof(Dialog_MessageBox).IsAssignableFrom(type) || typeof(Dialog_Slider).IsAssignableFrom(type) || typeof(Dialog_Confirm).IsAssignableFrom(type));

 /// <summary>A window of this kind with something to do when it is answered.</summary>
 internal static bool Handles(Window window) => window switch {
  Dialog_MessageBox m => m.buttonAAction != null || m.buttonBAction != null || m.buttonCAction != null || m.acceptAction != null || m.cancelAction != null,
  Dialog_Slider s => sliderAction(s) != null,
  Dialog_Confirm c => confirmAction(c) != null,
  _ => false,
 };

 /// <summary>WindowStack.Add inside the shared simulation, on every peer. False when this player must not see the window.</summary>
 internal static bool OnSimWindow(Window window) {
  Check();
  var box = new Box { Id = ++seq, Issuer = Session.CurrentCommandScope, Map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "", Window = window };
  boxes.Add(box);
  if (boxes.Count > Kept) boxes.RemoveAt(0);
  // For a decision of the colony "go back" is an answer too: it closes the entry for everyone.
  bool shared = box.Issuer == null;
  switch (window) {
   case Dialog_MessageBox m:
    m.buttonAAction = Wrap(box, "a", m.buttonAAction, shared);
    m.buttonBAction = Wrap(box, "b", m.buttonBAction, shared && !m.buttonBText.NullOrEmpty());
    m.buttonCAction = Wrap(box, m.buttonCClose ? "c" : "c+", m.buttonCAction, false);
    m.acceptAction = Wrap(box, "y", m.acceptAction, false);
    m.cancelAction = Wrap(box, "n", m.cancelAction, false);
    break;
   case Dialog_Slider s:
    box.Amount = sliderAction(s); box.From = s.from; box.To = s.to;
    sliderAction(s) = value => { if (Session.InSimulation) box.Amount(value); else Send(box, "s" + value.ToString(CultureInfo.InvariantCulture)); };
    break;
   case Dialog_Confirm c:
    confirmAction(c) = Wrap(box, "a", confirmAction(c), false)!;
    break;
  }
  if (!shared) return Session.IsLocalScope(box.Issuer!);
  Decisions.AddPending(window, "box:" + box.Id, Label(window));
  return false;
 }

 static Action? Wrap(Box box, string answer, Action? action, bool always) {
  if (action == null && !always) return null;
  box.Actions[answer] = action;
  return () => { if (Session.InSimulation) action?.Invoke(); else Send(box, answer); };
 }

 static void Send(Box box, string answer) {
  if (!ReferenceEquals(game, Current.Game)) return;
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.BoxAnswer, def: Decisions.PlayerName, target: box.Id, mapId: box.Map, option: answer);
 }

 static string Label(Window window) {
  string text = window is Dialog_MessageBox m ? (m.title.NullOrEmpty() ? m.text.ToString() : m.title) : "";
  text = text.StripTags().Replace('\n', ' ').Trim();
  return text.Length == 0 ? "A decision" : text.Length > 70 ? text.Substring(0, 70) + "…" : text;
 }

 /// <summary>The answer, on every peer at the same tick.</summary>
 internal static string? Apply(Intent c) {
  Check();
  Decisions.NoteName(c.Scope, c.Def);
  var box = boxes.FirstOrDefault(b => b.Id == c.Target);
  if (box == null) return "This was already answered";
  if (box.Issuer != null && box.Issuer != c.Scope) return "This was already answered";
  string answer = c.Option ?? "";
  Delegate? action; int amount = 0;
  if (box.Amount != null) {
   if (answer.Length < 2 || answer[0] != 's' || !int.TryParse(answer.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) || amount < box.From || amount > box.To) return "Invalid value";
   action = box.Amount;
  } else {
   if (!box.Actions.TryGetValue(answer, out var chosen)) return "Invalid value";
   action = chosen;
  }
  if (answer != "c+") {
   boxes.Remove(box);
   if (box.Issuer == null) Decisions.Resolve("box:" + box.Id);
  }
  if (action == null) return null;
  // The game stopped while such a window was open; here it went on, and what the answer is about may be gone.
  if (Gone(action.Target, 0)) return "The target no longer exists";
  box.Before?.Invoke();
  if (action is Action<int> set) set(amount); else ((Action)action)();
  return null;
 }

 static bool Gone(object? target, int depth) {
  if (target == null || depth > 2) return false;
  if (GoneObject(target)) return true;
  if (!target.GetType().Name.Contains("<>")) return false;
  foreach (var field in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
   var value = field.GetValue(target);
   if (value == null) continue;
   if (GoneObject(value) || value.GetType().Name.Contains("<>") && Gone(value, depth + 1)) return true;
  }
  return false;
 }

 static bool GoneObject(object value) => value switch {
  Thing t => t.Destroyed && !(t is Pawn { Corpse: { Destroyed: false } }),
  ThingComp comp => comp.parent == null || comp.parent.Destroyed,
  WorldObject o => o.Destroyed,
  Map map => !Find.Maps.Contains(map),
  JobDriver driver => driver.pawn?.jobs?.curDriver != driver,
  Lord lord => lord.Map == null || !lord.Map.lordManager.lords.Contains(lord),
  LordJob job => job.lord?.Map == null || !job.lord.Map.lordManager.lords.Contains(job.lord),
  Gene gene => gene.pawn?.genes == null || !gene.pawn.genes.GenesListForReading.Contains(gene),
  _ => false,
 };
}
}
