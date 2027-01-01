using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop.MpApi {
/// <summary>The smaller parts of the Multiplayer API: pause locks, default choices of letters, thing filters drawn by a mod,
/// and the counts of a session's transferables.</summary>
internal static partial class MpBridge {
 const string FilterKind = "mpapi.filter", TransferKind = "mpapi.transfer";

 // ---- pause locks ----

 static readonly List<Delegate> pauseLocks = new List<Delegate>();

 static void RegisterPauseLock(Delegate pauseLock) { if (!pauseLocks.Contains(pauseLock)) pauseLocks.Add(pauseLock); }

 /// <summary>A mod's session or pause lock holds the shared clock (the host asks every frame).</summary>
 internal static bool HoldsClock() {
  if (!Installed || Current.Game == null || Current.ProgramState != ProgramState.Playing) return false;
  foreach (var pauseLock in pauseLocks)
   try { if (Find.Maps.Any(m => Invoke(pauseLock, m) is true)) return true; }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] A mod's pause lock failed: " + e, pauseLock.Method.GetHashCode()); }
  return MpSessions.Pausing();
 }

 // ---- default letter choices ----

 static readonly Dictionary<Type, MethodInfo> letterDefaults = new Dictionary<Type, MethodInfo>();
 static readonly HashSet<MethodBase> letterPatched = new HashSet<MethodBase>();

 static void RegisterDefaultLetterChoice(MethodInfo? method, Type? letterType) {
  letterType ??= method?.DeclaringType;
  if (method == null || letterType == null) return;
  var open = AccessTools.Method(letterType, nameof(ChoiceLetter.OpenLetter));
  if (open == null || !typeof(Letter).IsAssignableFrom(letterType)) { WarnOnce("not a letter: " + letterType.FullName); return; }
  letterDefaults[letterType] = method;
  open = AccessTools.DeclaredMethod(open.DeclaringType, nameof(ChoiceLetter.OpenLetter));
  if (letterPatched.Add(open)) harmony.Patch(open, prefix: new HarmonyMethod(typeof(MpBridge), nameof(LetterTimeoutPrefix)));
 }

 /// <summary>A letter about to run out in the shared simulation takes the mod's default choice instead of opening.</summary>
 static bool LetterTimeoutPrefix(Letter __instance) {
  if (!Session.InSimulation || !letterDefaults.TryGetValue(__instance.GetType(), out var method) || !__instance.ShouldAutomaticallyOpenLetter) return true;
  try {
   if (method.IsStatic) method.Invoke(null, method.GetParameters().Length == 0 ? null : new object[] { __instance });
   else method.Invoke(__instance, null);
  } catch (Exception e) { Log.Warning("[RimCoop] A mod's default letter choice failed: " + (e.InnerException ?? e)); }
  return false;
 }

 // ---- thing filters ----

 sealed class FilterEdit { public string Key = ""; public object Context = null!; public Type Declared = null!; public string SimValue = "", ToSend = ""; public float ChangedAt; public bool Sent; }
 static readonly Dictionary<string, FilterEdit> filterEdits = new Dictionary<string, FilterEdit>(StringComparer.Ordinal);
 static (FilterEdit edit, ThingFilter filter, string shown)? drawnFilter;

 static ThingFilter FilterOf(object context) => (ThingFilter)context.GetType().GetProperty("Filter")!.GetValue(context)!;

 static void Apply(ThingFilter filter, string xml) {
  var loaded = ScribeSync.Load<ThingFilter>(xml) ?? throw new InvalidOperationException("The filter could not be read");
  filter.CopyAllowancesFrom(loaded);
 }

 /// <summary>SetThingFilterContext: between the call with a context and the call with null the mod draws the filter.</summary>
 static void SetThingFilterContext(object? context) {
  if (context == null) {
   if (drawnFilter is not { } drawn) return;
   drawnFilter = null;
   string now = ScribeSync.Save(drawn.filter) ?? drawn.shown;
   var e = drawn.edit;
   // The shared game keeps its own value until the change comes back as a command.
   if (now != e.SimValue) Apply(drawn.filter, e.SimValue);
   if (now == drawn.shown) return;
   e.ToSend = now; e.ChangedAt = Time.realtimeSinceStartup; e.Sent = false;
   filterEdits[e.Key] = e;
   return;
  }
  drawnFilter = null;
  if (!Capturing) return;
  try {
   Type declared = context.GetType();
   while (declared.BaseType != null && declared.FullName != "Multiplayer.API.ThingFilterContext") declared = declared.BaseType;
   string key = Convert.ToBase64String(MpCodec.Pack(w => MpCodec.Write(w, context, declared)));
   var filter = FilterOf(context);
   string value = ScribeSync.Save(filter) ?? throw new InvalidOperationException("The filter could not be saved");
   if (!filterEdits.TryGetValue(key, out var edit)) edit = new FilterEdit { Key = key, Context = context, Declared = declared, SimValue = value };
   else { edit.SimValue = value; Apply(filter, edit.ToSend); value = edit.ToSend; }
   drawnFilter = (edit, filter, value);
  } catch (Exception e) { Log.ErrorOnce("[RimCoop] A mod's thing filter cannot be synchronized: " + e, context.GetType().GetHashCode()); }
 }

 static void UpdateFilters() {
  if (filterEdits.Count == 0) return;
  float now = Time.realtimeSinceStartup;
  foreach (var e in filterEdits.Values.ToList()) {
   if (!Session.LockstepInputActive) { filterEdits.Remove(e.Key); continue; }
   if (e.Sent) { if (now - e.ChangedAt > 1.5f) filterEdits.Remove(e.Key); continue; }
   if (now - e.ChangedAt <= 0.25f) continue;
   byte[] payload = MpCodec.Pack(w => { MpCodec.Write(w, e.Context, e.Declared); w.Write(e.ToSend); });
   Submit(FilterKind, apiCopies.IndexOf(e.Declared.Assembly).ToString(), payload, null);
   e.Sent = true; e.ChangedAt = now;
  }
 }

 static string? ApplyFilter(Intent c) {
  if (!TryPayload(c, out var copy, out var bytes)) return null;
  object context; string xml;
  try {
   (context, xml) = MpCodec.Unpack(bytes, r => {
    var declared = apiCopies[int.Parse(copy)].GetType("Multiplayer.API.ThingFilterContext")!;
    return (MpCodec.Read(r, declared)!, r.ReadString());
   });
  } catch (Exception e) { return "A mod's filter change could not be read: " + e.Message; }
  return Run(c, new CallContext(), () => Apply(FilterOf(context), xml));
 }

 // ---- transferables of a session ----

 static object? transferSession;

 static void SetTransferSession(object? session) {
  if (session != null && transferSession != null && !ReferenceEquals(session, transferSession)) WarnOnce("SetCurrentSessionWithTransferables was not reset to null before another session.");
  transferSession = session;
 }

 /// <summary>The player changes a count while the mod draws its session's list: sent to everyone instead.</summary>
 internal static bool SendCount(Transferable transferable, int count) {
  if (transferSession == null || !Capturing || !transferable.HasAnyThing) return true;
  if (count == transferable.CountToTransfer) return false;
  int id = MpSessions.IdOf(transferSession), thing = transferable.AnyThing.thingIDNumber;
  Submit(TransferKind, "transfer", MpCodec.Pack(w => { w.Write(id); w.Write(thing); w.Write(count); }), null);
  return false;
 }

 static string? ApplyTransfer(Intent c) {
  if (!TryPayload(c, out _, out var bytes)) return null;
  var (id, thing, count) = MpCodec.Unpack(bytes, r => (r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
  var session = MpSessions.ById(id);
  if (session == null) return "The session is already closed";
  return Run(c, new CallContext(), () => {
   var get = AccessTools.Method(session.GetType(), "GetTransferableByThingId");
   if (get.Invoke(session, new object[] { thing }) is not Transferable t || !t.CanAdjustTo(count).Accepted) return;
   t.AdjustTo(count);
   AccessTools.Method(session.GetType(), "Notify_CountChanged").Invoke(session, new object[] { t });
  });
 }

 internal static void DropPending() { parts.Clear(); filterEdits.Clear(); drawnFilter = null; transferSession = null; buffered.Clear(); }
}

[HarmonyPatch]
static class MpTransferCountPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Transferable), nameof(Transferable.AdjustTo));
  yield return AccessTools.Method(typeof(Transferable), nameof(Transferable.ForceTo));
 }
 static bool Prefix(Transferable __instance, object[] __args) => MpBridge.SendCount(__instance, (int)__args[0]);
}
}
