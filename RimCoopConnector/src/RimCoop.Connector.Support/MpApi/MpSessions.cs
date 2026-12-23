using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop.MpApi {
/// <summary>
/// Sessions of the Multiplayer API (shared windows of a mod: a deal, a ritual set-up, a custom menu). A session
/// is an object of the mod's own class derived from Multiplayer.API.Session; every peer holds the same list, changed
/// only by synchronized calls and the simulation. Global sessions live in a game component, a map's sessions in a
/// map component: ExposableSession goes into the save with ExposeData, SemiPersistentSession with its Sync method,
/// other sessions are gone after a reload (which everyone does together).
/// </summary>
internal static class MpSessions {
 const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

 internal static Type? ApiBase(Type type, string name) {
  for (Type? t = type; t != null; t = t.BaseType) if (t.FullName == "Multiplayer.API." + name) return t;
  return null;
 }

 internal static bool Is(object o, string api) => o.GetType().GetInterfaces().Any(i => i.FullName == "Multiplayer.API." + api);
 internal static bool IsSessionType(Type t) => ApiBase(t, "Session") != null;

 internal static MpSessionStore? Global => Current.Game?.GetComponent<MpSessionsGlobal>()?.Store;
 internal static MpSessionStore? Local(Map map) => map.GetComponent<MpSessionsMap>()?.Store;

 static IEnumerable<MpSessionStore> Stores() {
  if (Current.Game == null) yield break;
  if (Global is { } global) yield return global;
  foreach (var map in Find.Maps.ToList()) if (Local(map) is { } local) yield return local;
 }

 internal static IEnumerable<object> All() => Stores().SelectMany(s => s.Sessions);

 internal static object? ById(int id) => All().FirstOrDefault(s => IdOf(s) == id);

 static object? Call(object o, string name, params object?[] args) {
  var method = AccessTools.Method(o.GetType(), name) ?? throw new MissingMethodException(o.GetType().FullName, name);
  try { return method.Invoke(o, args); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
 }

 internal static int IdOf(object session) => (int)ApiBase(session.GetType(), "Session")!.GetField("sessionId", Members)!.GetValue(session)!;
 internal static void SetId(object session, int id) => ApiBase(session.GetType(), "Session")!.GetField("sessionId", Members)!.SetValue(session, id);
 internal static Map? MapOf(object session) => AccessTools.Property(session.GetType(), "Map")?.GetValue(session) as Map;
 internal static bool Valid(object session) => AccessTools.Property(session.GetType(), "IsSessionValid")?.GetValue(session) is not false;

 /// <summary>Errors of a mod's session are reported once and do not stop the game.</summary>
 internal static void Guard(object session, string what, Action action) {
  try { action(); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Session " + session.GetType().FullName + " failed in " + what + ": " + e, (session.GetType().FullName + what).GetHashCode()); }
 }

 // ---- the manager ----

 /// <summary>A session that may not exist beside another (ISessionWithCreationRestrictions) returns those it conflicts with.</summary>
 static List<object> Conflicts(MpSessionStore store, object session) =>
  Is(session, "ISessionWithCreationRestrictions") ? store.Sessions.Where(other => !(bool)Call(session, "CanExistWith", other)!).ToList() : new List<object>();

 static void Insert(MpSessionStore store, object session) {
  var component = Current.Game.GetComponent<MpSessionsGlobal>();
  SetId(session, component.NextId++);
  store.Sessions.Add(session);
  Guard(session, "PostAddSession", () => Call(session, "PostAddSession"));
 }

 internal static object SessionManager(Assembly api, Map? map) {
  var type = api.GetType("Multiplayer.API.ISessionManager")!;
  MpSessionStore Store() => (map == null ? Global : Local(map)) ?? throw new InvalidOperationException("No game is loaded");
  return ProxyFactory.Create(type, call => {
   var store = Store();
   object? arg = call.Args.Length > 0 ? call.Args[0] : null;
   switch (call.Name) {
    case "AddSession":
     if (Conflicts(store, arg!).Count > 0) return false;
     Insert(store, arg!); return true;
    case "GetOrAddSessionAnyConflict": {
     var conflicts = Conflicts(store, arg!);
     if (conflicts.Count > 0) return conflicts[0];
     Insert(store, arg!); return arg;
    }
    case "GetOrAddSession": {
     var conflicts = Conflicts(store, arg!);
     if (conflicts.Count > 0) return conflicts.FirstOrDefault(c => call.GenericArguments[0].IsInstanceOfType(c));
     Insert(store, arg!); return arg;
    }
    case "RemoveSession":
     if (arg == null || !store.Sessions.Remove(arg)) return false;
     Guard(arg, "PostRemoveSession", () => Call(arg, "PostRemoveSession"));
     return true;
    case "GetFirstOfType": return store.Sessions.FirstOrDefault(s => call.GenericArguments[0].IsInstanceOfType(s));
    case "GetFirstWithId": return store.Sessions.FirstOrDefault(s => IdOf(s) == (int)arg! && (call.GenericArguments.Length == 0 || call.GenericArguments[0].IsInstanceOfType(s)));
    case "IsAnySessionCurrentlyPausing": return store.Sessions.Any(s => Pausing(s, (Map?)arg));
    case "get_AnySessionActive": return store.Sessions.Count > 0;
    case "get_AllSessions": case "get_ExposableSessions": case "get_SemiPersistentSessions": case "get_TickingSessions": {
     var element = call.Method.ReturnType.GetGenericArguments()[0];
     var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
     foreach (var s in store.Sessions) if (element.IsInstanceOfType(s)) list.Add(s);
     return list;
    }
    default: return null;
   }
  });
 }

 // ---- the clock ----

 static bool Pausing(object session, Map? map) {
  bool pausing = false;
  Guard(session, "IsCurrentlyPausing", () => pausing = (bool)Call(session, "IsCurrentlyPausing", new object?[] { map })!);
  return pausing;
 }

 /// <summary>A session of a mod holds the shared clock (a global session for the world or any map, a map's one for its map).</summary>
 internal static bool Pausing() {
  if (Current.Game == null || Current.ProgramState != ProgramState.Playing) return false;
  if (Global is { } global)
   foreach (var s in global.Sessions.ToList())
    if (Pausing(s, null) || Find.Maps.Any(m => Pausing(s, m))) return true;
  foreach (var map in Find.Maps)
   if (Local(map) is { } local && local.Sessions.ToList().Any(s => Pausing(s, map))) return true;
  return false;
 }

 internal static void Tick(MpSessionStore store) {
  for (int i = store.Sessions.Count - 1; i >= 0; i--) {
   if (i >= store.Sessions.Count) continue;
   var s = store.Sessions[i];
   if (Is(s, "ITickingSession")) Guard(s, "Tick", () => Call(s, "Tick"));
  }
 }

 // ---- the colonist bar button (GetBlockingWindowOptions) ----

 internal static void DrawButton() {
  if (!MpBridge.Installed || Current.ProgramState != ProgramState.Playing || Event.current.type == EventType.Layout) return;
  var sessions = All().ToList();
  if (sessions.Count == 0) return;
  var options = new List<FloatMenuOption>();
  foreach (var s in sessions)
   foreach (var entry in Find.ColonistBar.Entries)
    Guard(s, "GetBlockingWindowOptions", () => {
     if (Call(s, "GetBlockingWindowOptions", entry) is FloatMenuOption o && options.All(x => x.Label != o.Label)) options.Add(o);
    });
  if (options.Count == 0) return;
  if (Widgets.ButtonText(new Rect((UI.screenWidth - 220f) / 2f, 100f, 220f, 28f), CoopUi.T("ModSessions", options.Count)))
   Find.WindowStack.Add(new FloatMenu(options));
 }

 // ---- arguments of synchronized calls ----

 internal sealed class Codec : IMpTypeCodec {
  public bool Handles(Type t) => IsSessionType(t);
  public void Write(BinaryWriter w, object value, Type type) => w.Write(IdOf(value));
  public object? Read(BinaryReader r, Type type) {
   var s = ById(r.ReadInt32()) ?? throw new InvalidDataException("The session is already closed");
   return type.IsInstanceOfType(s) ? s : throw new InvalidDataException("The session is not a " + type.Name);
  }
 }
}

/// <summary>The sessions of one manager, and how they are saved.</summary>
internal sealed class MpSessionStore {
 public List<object> Sessions = new List<object>();
 sealed class Semi : IExposable {
  public string Type = "", Data = ""; public int Id;
  public void ExposeData() { Scribe_Values.Look(ref Type, "type", ""); Scribe_Values.Look(ref Data, "data", ""); Scribe_Values.Look(ref Id, "id"); }
 }
 List<IExposable>? exposable;
 List<Semi>? semi;

 public void ExposeData(Map? map) {
  if (Scribe.mode == LoadSaveMode.Saving) {
   exposable = Sessions.Where(s => s is IExposable && MpSessions.ApiBase(s.GetType(), "ExposableSession") != null && MpSessions.Valid(s)).Cast<IExposable>().ToList();
   semi = new List<Semi>();
   foreach (var s in Sessions.Where(s => MpSessions.ApiBase(s.GetType(), "SemiPersistentSession") != null && MpSessions.Valid(s)))
    MpSessions.Guard(s, "Sync (saving)", () => semi.Add(new Semi { Type = s.GetType().FullName!, Id = MpSessions.IdOf(s), Data = Convert.ToBase64String(MpCodec.Pack(w => MpCodec.CallSynchronizable(s, true, w, null))) }));
  }
  // Nothing is written by a game without sessions.
  if (Scribe.mode != LoadSaveMode.Saving || exposable!.Count > 0) Scribe_Collections.Look(ref exposable, "rimcoopSessions", LookMode.Deep, new object?[] { map });
  if (Scribe.mode != LoadSaveMode.Saving || semi!.Count > 0) Scribe_Collections.Look(ref semi, "rimcoopSemiSessions", LookMode.Deep);
  if (Scribe.mode == LoadSaveMode.Saving) { exposable = null; semi = null; }
 }

 /// <summary>After the maps and their things exist: semi-persistent sessions look their things up by ID.</summary>
 public void FinalizeInit(Map? map) {
  if (exposable != null) Sessions.AddRange(exposable.Where(s => s != null && MpSessions.Valid(s)));
  if (semi != null)
   foreach (var saved in semi) {
    try {
     var type = GenTypes.GetTypeInAnyAssembly(saved.Type) ?? throw new TypeLoadException(saved.Type);
     var s = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object?[] { map }, null)!;
     MpSessions.SetId(s, saved.Id);
     MpBridge.EnsureCore();
     MpCodec.Unpack(Convert.FromBase64String(saved.Data), r => { MpCodec.CallSynchronizable(s, false, null, r); return 0; });
     Sessions.Add(s);
    } catch (Exception e) { Log.Warning("[RimCoop] A mod's session could not be restored (" + saved.Type + "): " + e.Message); }
   }
  exposable = null; semi = null;
 }
}

public sealed class MpSessionsGlobal : GameComponent {
 internal readonly MpSessionStore Store = new MpSessionStore();
 internal int NextId = 1;
 public MpSessionsGlobal(Game game) { }
 public override void ExposeData() { Scribe_Values.Look(ref NextId, "rimcoopNextSession", 1); Store.ExposeData(null); }
 public override void FinalizeInit() => Store.FinalizeInit(null);
 public override void GameComponentTick() => MpSessions.Tick(Store);
}

public sealed class MpSessionsMap : MapComponent {
 internal readonly MpSessionStore Store = new MpSessionStore();
 public MpSessionsMap(Map map) : base(map) { }
 public override void ExposeData() => Store.ExposeData(map);
 public override void FinalizeInit() => Store.FinalizeInit(map);
 public override void MapComponentTick() => MpSessions.Tick(Store);
}

[HarmonyPatch(typeof(ColonistBar), nameof(ColonistBar.ColonistBarOnGUI))]
static class MpSessionButtonPatch {
 static void Postfix() => MpSessions.DrawButton();
}
}
