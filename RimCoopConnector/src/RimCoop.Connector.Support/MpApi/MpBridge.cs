using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop.MpApi {
/// <summary>
/// RimCoop as the Multiplayer API host. Mods that support the Multiplayer mod declare through its API
/// (Multiplayer.API.MP) which of their methods, fields and lambdas change the game; RimCoop runs those
/// declarations itself, so such mods work in co-op without code of their own in RimCoop.
///
/// How it is found: the API looks for an assembly named "Multiplayer" among the loaded mods and reads
/// Multiplayer.Common.MultiplayerAPIBridge.Instance. RimCoop ships that tiny assembly (RimCoopConnector/src/Multiplayer.Bridge,
/// a single static field) and fills the field at startup with a generated implementation of the API's
/// interfaces (<see cref="ProxyFactory"/>): of every copy of 0MultiplayerAPI.dll the game loaded, so mods
/// built against different API versions all see it.
///
/// What is supported: sync methods (attributes and RegisterSyncMethod, lambdas, contexts: selection,
/// mouse cell, queue key, world selection; cancel rules; transform/expose; pre/post invoke; host-only;
/// min time), sync fields (Watch/WatchBegin/WatchEnd, buffered sliders, pre/post apply), sync delegates
/// (closures: their fields travel with the call), sync workers and ISynchronizable, the queries
/// (IsHosting, IsInMultiplayer, IsExecutingSyncCommand, players, things by id), dialog node trees, sessions
/// (MpSessions.cs), pause locks, default letter choices, thing filters and session transferables (MpExtras.cs).
/// </summary>
internal static partial class MpBridge {
 internal static bool Installed;
 static readonly List<Assembly> apiCopies = new List<Assembly>();
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.mpapi");

 // ---- installation ----

 /// <summary>Called from the RimCoop mod constructor, before any [StaticConstructorOnStartup] (the API's MP class is one).</summary>
 internal static void Install() {
  try {
   apiCopies.Clear();
   apiCopies.AddRange(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.GetType("Multiplayer.API.IAPI", false) != null));
   if (apiCopies.Count == 0) return;
   var own = typeof(MpBridge).Assembly;
   var bridgeAssembly = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.assemblies.loadedAssemblies.Contains(own))?.assemblies.loadedAssemblies.FirstOrDefault(a => a.GetName().Name == "Multiplayer");
   var field = bridgeAssembly?.GetType("Multiplayer.Common.MultiplayerAPIBridge")?.GetField("Instance");
   if (field == null) { Log.Warning("[RimCoop] Multiplayer API found, but RimCoop's Multiplayer.dll bridge is missing; mods that use the API will not synchronize."); return; }
   var otherHost = LoadedModManager.RunningModsListForReading.SelectMany(m => m.assemblies.loadedAssemblies).FirstOrDefault(a => a.GetName().Name == "Multiplayer");
   if (otherHost != bridgeAssembly) { Log.Warning("[RimCoop] Another Multiplayer API host (the Multiplayer mod?) is loaded before RimCoop; RimCoop's Multiplayer API support is off."); return; }
   field.SetValue(null, ProxyFactory.Create(apiCopies.Select(a => a.GetType("Multiplayer.API.IAPI")!).ToArray(), ApiCall));
   EnsureCore();
   Installed = true;
   Log.Message("[RimCoop] Multiplayer API host ready (" + apiCopies.Count + " API cop" + (apiCopies.Count == 1 ? "y" : "ies") + ": " + string.Join(", ", apiCopies.Select(a => a.GetName().Version.ToString())) + ").");
  } catch (Exception e) { Log.Error("[RimCoop] Multiplayer API host could not start: " + e); }
 }

 static bool coreReady;

 /// <summary>The synchronized calls themselves (codecs and command handlers), also used by RimCoop's own
 /// support of mods that do not ship the Multiplayer API (<see cref="SyncStaticMethod"/>).</summary>
 internal static void EnsureCore() {
  if (coreReady) return;
  coreReady = true;
  MpCodec.TypeByName = name => GenTypes.GetTypeInAnyAssembly(name) ?? AccessTools.TypeByName(name);
  MpCodec.WorkerFactory = (type, writing, w, r) => ProxyFactory.Create(type, c => MpCodec.WorkerCall(c, w, r), writing);
  MpGameCodecs.Register();
  // Before the codec of saveable objects: an ExposableSession is one, but travels by its id.
  MpCodec.Codecs.Insert(0, new MpSessions.Codec());
  ModSupport.Register(MethodKind, ApplyMethod);
  ModSupport.Register(FieldKind, ApplyField);
  ModSupport.Register(DelegateKind, ApplyDelegate);
  ModSupport.Register(FilterKind, ApplyFilter);
  ModSupport.Register(TransferKind, ApplyTransfer);
  ModHooks.GuestMayCall = GuestMayCall;
 }

 static bool GuestMayCall(Intent c) {
  if (c.Action != ActionKind.Dialog || c.Value != (int)DialogSync.Op.Mod) return true;
  string key = c.Stuff.Split('\u001f')[0];
  bool debugAllowed = DevTools.GuestAccess == DevTools.Everyone;
  if (c.Def == FieldKind) return !fields.TryGetValue(key, out var field) || !field.HostOnly && (!field.DebugOnly || debugAllowed);
  CallRegistration? call = null;
  if (c.Def == MethodKind && methodsByKey.TryGetValue(key, out var method)) call = method;
  if (c.Def == DelegateKind && delegatesByKey.TryGetValue(key, out var lambda)) call = lambda;
  return call == null || !call.HostOnly && (!call.DebugOnly || debugAllowed);
 }

 /// <summary>
 /// A mod's method, synchronized as if the mod had declared it through the Multiplayer API: called from the
 /// player's interface it is sent instead of run, and every peer runs it at the same tick with the same
 /// arguments (things and pawns by id, defs by name). Messages it shows stay with the player who acted.
 /// </summary>
 /// <param name="runLocally">When it returns true for the call's arguments, the call runs in this player's
 /// interface as usual (another mod's support handles it there, e.g. a dialog it opens).</param>
 internal static void SyncMethod(MethodInfo method, Func<object?[], bool>? runLocally = null) {
  EnsureCore();
  var reg = RegisterMethod(method, null);
  reg.QuietForOthers = true;
  reg.RunLocally = runLocally;
 }

 /// <summary>A mod declared this method synchronized through the Multiplayer API (Multiplayer Compatibility,
 /// the mod itself): RimCoop's own handling of it steps aside, or one click would be sent twice.</summary>
 internal static bool SyncedByMod(MethodBase? method) =>
  method != null && methods.TryGetValue(method, out var reg) && !reg.QuietForOthers;

 /// <summary>A mod declared a field synchronized (type full name and member path, e.g. "CommonSense.CompUnloadChecker", "ShouldUnload").</summary>
 internal static bool FieldSyncedByMod(string typeFullName, string path) => fields.ContainsKey(typeFullName + "/" + path);

 /// <summary>After startup: every copy of the API must have found RimCoop (a mod that touched MP before RimCoop loaded locks it off).</summary>
 internal static void CheckEnabled() {
  if (!Installed) return;
  foreach (var a in apiCopies) {
   var enabled = a.GetType("Multiplayer.API.MP")?.GetField("enabled")?.GetValue(null);
   if (enabled is false) Log.Warning("[RimCoop] Multiplayer API " + a.GetName().Version + " was initialized before RimCoop; mods using that copy will not synchronize. Move RimCoop higher in the mod list.");
  }
  DumpCatalog();
  Log.Message("[RimCoop] Multiplayer API: " + methods.Count + " sync methods, " + fields.Count + " sync fields, " + delegates.Count + " sync delegates registered by mods.");
 }

 // ---- state queries ----

 /// <summary>Above zero while a synchronized call replays: the mods' own patched methods run normally.</summary>
 internal static int Executing;
 static bool executingBySelf;

 /// <summary>A mod's call made now must be sent instead of run (the player's interface, a running co-op game).</summary>
 internal static bool Capturing =>
  Session.LockstepInputActive && !Session.InSimulation && Executing == 0 && ModSupport.Replaying == 0 && !Session.ApplyingNativeSnapshot
  && Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting;

 static bool InCommand => Executing > 0 || Session.InSimulation && Session.CurrentCommandScope != null;

 // ---- the IAPI implementation ----

 static readonly HashSet<string> warned = new HashSet<string>();
 static void WarnOnce(string what) { if (warned.Add(what)) Log.Warning("[RimCoop] Multiplayer API: " + what); }

 static object? ApiCall(ProxyCall c) {
  var api = c.Method.DeclaringType!.Assembly;
  switch (c.Name) {
   case "get_IsHosting": return Session.Hosting;
   case "get_IsInMultiplayer": return Session.LockstepControllingClock || Session.LockstepInputActive;
   case "get_PlayerName": return Session.PlayerName;
   case "get_IsExecutingSyncCommand": return InCommand;
   case "get_IsExecutingSyncCommandIssuedBySelf": return Executing > 0 ? executingBySelf : Session.CurrentCommandScope != null && Session.IsLocalScope(Session.CurrentCommandScope);
   case "get_CanUseDevMode": return !Session.LockstepInputActive && Prefs.DevMode;
   case "get_InInterface": return !Session.InSimulation && Executing == 0;
   case "get_RealPlayerFaction": return Faction.OfPlayer;
   case "WatchBegin": watchStack.Push(null); return null;
   case "Watch": Watch(c); return null;
   case "WatchEnd": WatchEnd(); return null;
   case "RegisterAll": RegisterAll((Assembly)c.Args[0]!); return null;
   case "RegisterSyncField": return Proxy(api, "ISyncField", c.Args[0] is FieldInfo fi ? RegisterField(fi.DeclaringType!, fi.Name, fi.IsStatic) : RegisterField((Type)c.Args[0]!, (string)c.Args[1]!, false));
   case "RegisterSyncMethod": {
    // (MethodInfo, SyncType[]) or (Type, string, SyncType[]); a null method: the caller did not find it (another version of its mod).
    if (c.Args[0] == null) throw new ArgumentNullException("method", "The mod registered no method: the method it looked for does not exist in the installed version of the mod it supports.");
    MethodInfo m = c.Args[0] is MethodInfo mi ? mi : MethodByName((Type)c.Args[0]!, (string)c.Args[1]!, c.Args.Length > 2 ? c.Args[2] as Array : null);
    return Proxy(api, "ISyncMethod", RegisterMethod(m, c.Args.Length > 1 ? (c.Args[c.Args.Length - 1] as Array) : null));
   }
   case "RegisterSyncMethodLambda":
    return Proxy(api, "ISyncMethod", RegisterMethod(MpMethodUtil.GetLambda((Type)c.Args[0]!, (string)c.Args[1]!, ParentType(c, 4), (Type[]?)A(c, 3), (int)c.Args[2]!), null));
   case "RegisterSyncMethodLambdaInGetter":
    return Proxy(api, "ISyncMethod", RegisterMethod(MpMethodUtil.GetLambda((Type)c.Args[0]!, (string)c.Args[1]!, MethodType.Getter, null, (int)c.Args[2]!), null));
   case "RegisterSyncDelegate": {
    var type = (Type)c.Args[0]!; var nested = AccessTools.Inner(type, (string)c.Args[1]!) ?? throw new MissingMemberException(type.FullName, (string)c.Args[1]!);
    var m = A(c, 4) is Type[] argTypes ? AccessTools.Method(nested, (string)c.Args[2]!, argTypes) : AccessTools.Method(nested, (string)c.Args[2]!);
    if (m == null) throw new MissingMethodException(nested.FullName, (string)c.Args[2]!);
    return Proxy(api, "ISyncDelegate", RegisterDelegate(m, (string[]?)A(c, 3)));
   }
   case "RegisterSyncDelegateLambda":
    return Proxy(api, "ISyncDelegate", RegisterDelegate(MpMethodUtil.GetLambda((Type)c.Args[0]!, (string)c.Args[1]!, ParentType(c, 4), (Type[]?)A(c, 3), (int)c.Args[2]!), null));
   case "RegisterSyncDelegateLambdaInGetter":
    return Proxy(api, "ISyncDelegate", RegisterDelegate(MpMethodUtil.GetLambda((Type)c.Args[0]!, (string)c.Args[1]!, MethodType.Getter, null, (int)c.Args[2]!), null));
   case "RegisterSyncDelegateLocalFunc":
    return Proxy(api, "ISyncDelegate", RegisterDelegate(MpMethodUtil.GetLocalFunc((Type)c.Args[0]!, (string)c.Args[1]!, MethodType.Normal, (Type[]?)A(c, 3), (string)c.Args[2]!), null));
   case "RegisterSyncWorker": {
    var t = (Type?)c.Args[1] ?? c.GenericArguments[0];
    MpCodec.RegisterWorker(t, (Delegate)c.Args[0]!, A(c, 2) is true, A(c, 3) is true);
    return null;
   }
   case "GetThingById": return EditAddress.FindThing((int)c.Args[0]!);
   case "TryGetThingById": { var t = EditAddress.FindThing((int)c.Args[0]!); c.Args[1] = t; return t != null; }
   case "GetPlayers": return Players(api);
   case "GetPlayerById": { var list = (IList)Players(api); int id = (int)c.Args[0]!; return id >= 0 && id < list.Count ? list[id] : null; }
   case "GetGlobalSessionManager": return MpSessions.SessionManager(api, null);
   case "GetLocalSessionManager": return MpSessions.SessionManager(api, (Map?)c.Args[0] ?? throw new ArgumentNullException("map"));
   case "SetCurrentSessionWithTransferables": SetTransferSession(c.Args[0]); return null;
   case "SetThingFilterContext": SetThingFilterContext(c.Args[0]); return null;
   case "RegisterDialogNodeTree": {
    // The method is replicated like a sync method; the dialog it then opens inside the shared game has
    // its choices synchronized like the game's own dialogs (NativeDialogs.cs).
    if (c.Args[0] == null) throw new ArgumentNullException("method");
    var m = c.Args[0] is MethodInfo mi ? mi : MethodByName((Type)c.Args[0]!, (string)c.Args[1]!, A(c, 2) as Array);
    RegisterMethod(m, A(c, 2) as Array);
    return null;
   }
   case "RegisterPauseLock": RegisterPauseLock((Delegate)c.Args[0]!); return null;
   case "RegisterDefaultLetterChoice": RegisterDefaultLetterChoice((MethodInfo?)c.Args[0], (Type?)A(c, 1)); return null;
   default: WarnOnce("unknown API call " + c.Name + " (newer API version?)."); return Default(c);
  }
 }

 /// <summary>An argument that older API versions may not pass.</summary>
 static object? A(ProxyCall c, int i) => i < c.Args.Length ? c.Args[i] : null;
 static MethodType ParentType(ProxyCall c, int i) => A(c, i) is object v ? (MethodType)Convert.ToInt32(v) : MethodType.Normal;

 static object? Default(ProxyCall c) {
  var rt = ProxyFactory.Resolve(c.Method.ReturnType, c.Method, c.GenericArguments);
  return rt.IsValueType && rt != typeof(void) ? Activator.CreateInstance(rt) : null;
 }

 static MethodInfo MethodByName(Type type, string name, Array? argTypes) {
  Type[]? types = argTypes == null ? null : argTypes.Cast<object>().Select(SyncTypeOf).ToArray();
  var m = AccessTools.Method(type, name, types);
  if (m == null && AccessTools.Property(type, name) is PropertyInfo p) m = p.GetSetMethod(true);
  return m ?? throw new MissingMethodException(type.FullName, name);
 }

 static Type SyncTypeOf(object syncType) => (Type)syncType.GetType().GetField("type")!.GetValue(syncType)!;
 static bool SyncTypeExpose(object syncType) => syncType.GetType().GetField("expose")?.GetValue(syncType) is true;

 /// <summary>A proxy for one registration, implementing the interface of the API copy that asked.</summary>
 static object Proxy(Assembly api, string iface, IRegistration reg) {
  var type = api.GetType("Multiplayer.API." + iface)!;
  object? self = null;
  self = ProxyFactory.Create(type, call => {
   object? r = reg.Configure(call);
   if (r != null) return r;
   var rt = ProxyFactory.Resolve(call.Method.ReturnType, call.Method, call.GenericArguments);
   return rt.IsInstanceOfType(self) ? self : Default(call);
  });
  return self;
 }

 static object Players(Assembly api) {
  var type = api.GetType("Multiplayer.API.IPlayerInfo")!;
  var names = Session.Players.Select(p => p.Name).DefaultIfEmpty(Session.PlayerName).ToList();
  var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
  for (int i = 0; i < names.Count; i++) {
   int id = i; string name = names[i];
   list.Add(ProxyFactory.Create(type, call => call.Name switch {
    "get_Id" => id, "get_Username" => name,
    "get_CurrentMapIndex" => Find.CurrentMap?.Index ?? -1, "get_CurrentMap" => Find.CurrentMap,
    "get_SelectedThingsByIds" => new List<int>(), "get_SelectedThings" => new List<Thing>(),
    _ => null,
   }));
  }
  return list;
 }

 // ---- registrations ----

 internal interface IRegistration { object? Configure(ProxyCall call); }

 const string MethodKind = "mpapi.method", FieldKind = "mpapi.field", DelegateKind = "mpapi.delegate";

 sealed class Transform {
  public Delegate Writer = null!, Reader = null!; public Type Networked = null!;
  public static Transform From(object serializer, ProxyCall call) {
   var t = serializer.GetType();
   return new Transform { Writer = (Delegate)t.GetProperty("Writer")!.GetValue(serializer)!, Reader = (Delegate)t.GetProperty("Reader")!.GetValue(serializer)!, Networked = call.GenericArguments[1] };
  }
 }

 /// <summary>Options shared by sync methods and delegates (the fluent ISyncMethod/ISyncDelegate calls).</summary>
 abstract class CallRegistration : IRegistration {
  public MethodInfo Method = null!;
  public string Key = "";
  public int Context;   // SyncContext flags
  public bool CancelIfAnyArgNull, CancelIfNoMapSelection, CancelIfNoWorldSelection, HostOnly, DebugOnly;
  public int MinTimeMs; public float LastSent = -100f;
  public Delegate? PreInvoke, PostInvoke;
  public readonly Dictionary<int, Transform> ArgTransforms = new Dictionary<int, Transform>();
  public readonly HashSet<int> Exposed = new HashSet<int>();
  public Transform? TargetTransform;

  public virtual object? Configure(ProxyCall c) {
   switch (c.Name) {
    case "CancelIfAnyArgNull": CancelIfAnyArgNull = true; break;
    case "CancelIfNoSelectedMapObjects": case "CancelIfNoSelectedObjects": CancelIfNoMapSelection = true; break;
    case "CancelIfNoSelectedWorldObjects": CancelIfNoWorldSelection = true; break;
    case "ExposeParameter": Exposed.Add((int)c.Args[0]!); break;
    case "MinTime": MinTimeMs = (int)c.Args[0]!; break;
    case "SetContext": Context = Convert.ToInt32(c.Args[0]); break;
    case "SetDebugOnly": DebugOnly = true; break;
    case "SetHostOnly": HostOnly = true; break;
    case "SetPreInvoke": PreInvoke = (Delegate?)c.Args[0]; break;
    case "SetPostInvoke": PostInvoke = (Delegate?)c.Args[0]; break;
    case "SetVersion": break;
    case "TransformArgument": ArgTransforms[(int)c.Args[0]!] = Transform.From(c.Args[1]!, c); break;
    case "TransformTarget": TargetTransform = Transform.From(c.Args[0]!, c); break;
    case "DoSync": return DoSync(c.Args[0], (object?[])c.Args[1]!);
    case "ToString": return Key;
    default: return null;
   }
   return null;
  }

  /// <summary>ISyncCall.DoSync(target, args): sends the call as if the mod's method had been called.</summary>
  bool DoSync(object? target, object?[] args) { if (!Capturing) return false; return Send(target, args); }

  internal abstract bool Send(object? target, object?[] args);
 }

 // ---- sync methods ----

 sealed class MethodRegistration : CallRegistration {
  public Type?[] ArgTypes = Array.Empty<Type?>();
  /// <summary>RimCoop's own registrations: messages of another player's call are not shown here.</summary>
  public bool QuietForOthers;
  public Func<object?[], bool>? RunLocally;
  internal override bool Send(object? target, object?[] args) => SendMethod(this, target, args);
 }

 static readonly Dictionary<MethodBase, MethodRegistration> methods = new Dictionary<MethodBase, MethodRegistration>();
 static readonly Dictionary<string, MethodRegistration> methodsByKey = new Dictionary<string, MethodRegistration>(StringComparer.Ordinal);

 static string KeyOf(MethodBase m) => m.DeclaringType!.FullName + "::" + m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.FullName)) + ")";

 static MethodRegistration RegisterMethod(MethodInfo method, Array? argTypes) {
  if (methods.TryGetValue(method, out var existing)) {
   if (argTypes != null && existing.ArgTypes.Length == 0) SetArgTypes(existing, argTypes);
   return existing;
  }
  var reg = new MethodRegistration { Method = method, Key = KeyOf(method) };
  if (argTypes != null) SetArgTypes(reg, argTypes);
  methods[method] = reg; methodsByKey[reg.Key] = reg;
  harmony.Patch(method, prefix: new HarmonyMethod(typeof(MpBridge), method.IsStatic ? nameof(StaticMethodPrefix) : nameof(MethodPrefix)) { priority = Priority.First });
  return reg;
 }

 static void SetArgTypes(MethodRegistration reg, Array argTypes) {
  reg.ArgTypes = argTypes.Cast<object>().Select(SyncTypeOf).ToArray();
  int i = 0; foreach (var st in argTypes) { if (SyncTypeExpose(st!)) reg.Exposed.Add(i); i++; }
 }

 static bool MethodPrefix(MethodBase __originalMethod, object? __instance, object?[] __args) {
  if (!Capturing || !methods.TryGetValue(__originalMethod, out var reg)) return true;
  if (reg.RunLocally != null && reg.RunLocally(__args)) return true;
  SendMethod(reg, __instance, __args);
  return false;
 }

 static bool StaticMethodPrefix(MethodBase __originalMethod, object?[] __args) => MethodPrefix(__originalMethod, null, __args);

 // Context flags (Multiplayer.API.SyncContext).
 const int MapMouseCell = 1, MapSelected = 2, WorldSelected = 4, QueueOrderDown = 8;

 sealed class CallContext { public string Selection = "", WorldSelection = ""; public IntVec3 Mouse; public bool Queue; }

 static CallContext? Capture(CallRegistration reg, object?[] args, out bool cancel) {
  cancel = false;
  if (reg.CancelIfAnyArgNull && args.Any(a => a == null)) { cancel = true; return null; }
  if (reg.CancelIfNoMapSelection && Find.Selector.NumSelected == 0) { cancel = true; return null; }
  if (reg.CancelIfNoWorldSelection && Find.WorldSelector.SelectedObjects.Count == 0) { cancel = true; return null; }
  if (reg.HostOnly && !Session.Hosting) { Session.Notify("Only the host can do this"); cancel = true; return null; }
  if (reg.MinTimeMs > 0) { float now = Time.realtimeSinceStartup; if (now - reg.LastSent < reg.MinTimeMs / 1000f) { cancel = true; return null; } reg.LastSent = now; }
  var ctx = new CallContext();
  if ((reg.Context & MapSelected) != 0) ctx.Selection = GizmoInput.EncodeSelection();
  if ((reg.Context & WorldSelected) != 0) ctx.WorldSelection = string.Join(",", Find.WorldSelector.SelectedObjects.Select(o => o.ID));
  if ((reg.Context & MapMouseCell) != 0) ctx.Mouse = UI.MouseCell();
  if ((reg.Context & QueueOrderDown) != 0) ctx.Queue = KeyBindingDefOf.QueueOrder.IsDown;
  return ctx;
 }

 static void WriteContext(BinaryWriter w, CallContext ctx) { w.Write(ctx.Selection); w.Write(ctx.WorldSelection); w.Write(ctx.Mouse.x); w.Write(ctx.Mouse.z); w.Write(ctx.Queue); }
 static CallContext ReadContext(BinaryReader r) => new CallContext { Selection = r.ReadString(), WorldSelection = r.ReadString(), Mouse = new IntVec3(r.ReadInt32(), 0, r.ReadInt32()), Queue = r.ReadBoolean() };

 static void WriteArg(BinaryWriter w, CallRegistration reg, int i, object? value, Type type, object? target, object?[] args) {
  if (reg.ArgTransforms.TryGetValue(i, out var t)) { MpCodec.Write(w, InvokeWriter(t, value, target, args), t.Networked); return; }
  MpCodec.Write(w, value, type, reg.Exposed.Contains(i));
 }

 static object? ReadArg(BinaryReader r, CallRegistration reg, int i, Type type) {
  if (reg.ArgTransforms.TryGetValue(i, out var t)) return Invoke(t.Reader, MpCodec.Read(r, t.Networked));
  return MpCodec.Read(r, type, reg.Exposed.Contains(i));
 }

 /// <summary>The type a parameter travels as: ref and in by their value; an out parameter is not sent.</summary>
 static Type ValueOf(ParameterInfo p, Type? declared = null) => declared ?? (p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType);

 static object? InvokeWriter(Transform t, object? live, object? target, object?[] args) =>
  t.Writer.Method.GetParameters().Length == 3 ? Invoke(t.Writer, live, target, args) : Invoke(t.Writer, live);

 static object? Invoke(Delegate d, params object?[] args) { try { return d.DynamicInvoke(args); } catch (TargetInvocationException e) { throw e.InnerException ?? e; } }

 static bool SendMethod(MethodRegistration reg, object? target, object?[] args) {
  var ctx = Capture(reg, args, out bool cancel);
  if (cancel || ctx == null) return false;
  byte[] payload;
  try {
   payload = MpCodec.Pack(w => {
    WriteContext(w, ctx);
    if (!reg.Method.IsStatic) {
     if (reg.TargetTransform is Transform tt) MpCodec.Write(w, InvokeWriter(tt, target, target, args), tt.Networked);
     else MpCodec.Write(w, target, reg.Method.DeclaringType!);
    }
    var ps = reg.Method.GetParameters();
    for (int i = 0; i < ps.Length; i++) if (!ps[i].IsOut) WriteArg(w, reg, i, args[i], ValueOf(ps[i], reg.ArgTypes.ElementAtOrDefault(i)), target, args);
   });
  } catch (Exception e) { return Refuse(reg.Key, e); }
  Submit(MethodKind, reg.Key, payload, ctx);
  return true;
 }

 static string? ApplyMethod(Intent c) {
  if (!TryPayload(c, out var key, out var bytes)) return null;   // waiting for the other parts
  if (!methodsByKey.TryGetValue(key, out var reg)) return "A mod's synchronized method is unknown on this computer: " + key;
  object? target = null; object?[] args; CallContext ctx;
  try {
   (ctx, target, args) = MpCodec.Unpack(bytes, r => {
    var x = ReadContext(r);
    object? t = null;
    if (!reg.Method.IsStatic) t = reg.TargetTransform is Transform tt ? Invoke(tt.Reader, MpCodec.Read(r, tt.Networked)) : MpCodec.Read(r, reg.Method.DeclaringType!);
    var ps = reg.Method.GetParameters();
    var a = new object?[ps.Length];
    for (int i = 0; i < ps.Length; i++) if (!ps[i].IsOut) a[i] = ReadArg(r, reg, i, ValueOf(ps[i], reg.ArgTypes.ElementAtOrDefault(i)));
    return (x, t, a);
   });
  } catch (Exception e) { return "A mod's synchronized call could not be read: " + e.Message; }
  if (!reg.Method.IsStatic && target == null) return "The object of a mod's synchronized call no longer exists";
  return Run(c, ctx, () => {
   bool quiet = ModSupport.Quiet;
   if (reg.QuietForOthers) ModSupport.Quiet = !Session.IsLocalScope(c.Scope);
   try {
    if (reg.PreInvoke != null) Invoke(reg.PreInvoke, target, args);
    try { reg.Method.Invoke(target, args); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
    if (reg.PostInvoke != null) Invoke(reg.PostInvoke, target, args);
   } finally { ModSupport.Quiet = quiet; }
  });
 }

 /// <summary>Runs a replayed call with the issuing player's context, as an executing sync command.</summary>
 static string? Run(Intent c, CallContext ctx, Action body) {
  string? error = null;
  void Inner() {
   Executing++; bool self = executingBySelf; executingBySelf = Session.IsLocalScope(c.Scope);
   var mouse = MouseOverride; var queue = QueueOverride;
   MouseOverride = ctx.Mouse; QueueOverride = ctx.Queue;
   try { body(); }
   catch (Exception e) { error = "A mod's synchronized call failed: " + e.Message; Log.Warning("[RimCoop] Multiplayer API call failed: " + e); }
   finally { Executing--; executingBySelf = self; MouseOverride = mouse; QueueOverride = queue; }
  }
  void WithWorld() {
   if (ctx.WorldSelection.Length == 0) { Inner(); return; }
   var list = worldSelected(Find.WorldSelector); var saved = list.ToList();
   list.Clear();
   foreach (var id in ctx.WorldSelection.Split(',')) if (int.TryParse(id, out int n) && Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == n) is WorldObject o) list.Add(o);
   try { Inner(); } finally { list.Clear(); list.AddRange(saved); }
  }
  if (ctx.Selection.Length > 0) GizmoInput.WithSelection(ctx.Selection, WithWorld); else WithWorld();
  return error;
 }

 static readonly AccessTools.FieldRef<WorldSelector, List<WorldObject>> worldSelected = AccessTools.FieldRefAccess<WorldSelector, List<WorldObject>>("selected");

 internal static IntVec3? MouseOverride;
 internal static bool? QueueOverride;

 static bool Refuse(string what, Exception e) {
  Log.Warning("[RimCoop] A mod's action could not be synchronized (" + what + "): " + e.Message);
  Session.Notify("This mod action cannot be synchronized in co-op; it was not applied");
  return false;
 }

 // ---- payload transport (several commands for big calls) ----

 const int Chunk = 5400, MaxParts = 64;

 static void Submit(string kind, string key, byte[] payload, CallContext? ctx) {
  string text = Convert.ToBase64String(payload);
  int count = Math.Max(1, (text.Length + Chunk - 1) / Chunk);
  if (count > MaxParts) { Session.Notify("This change is too large to synchronize at once"); return; }
  string id = count == 1 ? "" : Guid.NewGuid().ToString("N").Substring(0, 12);
  for (int i = 0; i < count; i++)
   ModSupport.Submit(kind, Find.CurrentMap, text.Substring(i * Chunk, Math.Min(Chunk, text.Length - i * Chunk)), stuff: key + "\u001f" + id + "\u001f" + i + "\u001f" + count, modifiers: ModSupport.Modifiers());
 }

 // Parts received so far are dropped by everyone at a reload (DropPending): a player who joins with it never saw them.
 static readonly Dictionary<string, System.Text.StringBuilder> parts = new Dictionary<string, System.Text.StringBuilder>(StringComparer.Ordinal);

 static bool TryPayload(Intent c, out string key, out byte[] bytes) {
  key = ""; bytes = Array.Empty<byte>();
  var p = c.Stuff.Split('\u001f');
  if (p.Length != 4 || !int.TryParse(p[2], out int i) || !int.TryParse(p[3], out int n) || n < 1 || n > MaxParts || i < 0 || i >= n || c.Option.Length > Chunk) throw new InvalidDataException("Invalid Multiplayer API command");
  key = p[0];
  string text;
  if (n == 1) text = c.Option;
  else {
   string id = c.Scope + "|" + p[1];
   // A player sends the parts of one call together: an unfinished one of theirs is never completed later.
   if (i == 0) {
    foreach (var old in parts.Keys.Where(k => k.StartsWith(c.Scope + "|", StringComparison.Ordinal)).ToList()) parts.Remove(old);
    parts[id] = new System.Text.StringBuilder();
   }
   // The beginning was dropped by a reload: the whole command is lost, for every player alike.
   if (!parts.TryGetValue(id, out var sb)) return false;
   if (sb.Length + c.Option.Length > Chunk * MaxParts) { parts.Remove(id); throw new InvalidDataException("Invalid Multiplayer API command"); }
   sb.Append(c.Option);
   if (i < n - 1) return false;
   parts.Remove(id); text = sb.ToString();
  }
  bytes = Convert.FromBase64String(text);
  return true;
 }

 // ---- sync delegates (lambdas with captured variables) ----

 sealed class DelegateRegistration : CallRegistration {
  public string[]? Fields;
  public readonly HashSet<string> CancelIfNull = new HashSet<string>(), CancelUnlessNull = new HashSet<string>(), RemoveNulls = new HashSet<string>();
  public readonly HashSet<string> ExposedFields = new HashSet<string>();
  public bool CancelIfAnyFieldNull; public readonly HashSet<string> NullAllowed = new HashSet<string>();
  public readonly Dictionary<string, Transform> FieldTransforms = new Dictionary<string, Transform>();
  internal override bool Send(object? target, object?[] args) => SendDelegate(this, target, args);
  public override object? Configure(ProxyCall c) {
   switch (c.Name) {
    case "CancelIfAnyFieldNull": CancelIfAnyFieldNull = true; foreach (var f in (string[])c.Args[0]!) NullAllowed.Add(f); return null;
    case "CancelIfFieldsNull": foreach (var f in (string[])c.Args[0]!) CancelIfNull.Add(f); return null;
    case "RemoveNullsFromLists": foreach (var f in (string[])c.Args[0]!) RemoveNulls.Add(f); return null;
    case "ExposeFields": foreach (var f in (string[])c.Args[0]!) ExposedFields.Add(f); return null;
    case "TransformField": FieldTransforms[(string)c.Args[0]!] = Transform.From(c.Args[1]!, c); return null;
   }
   return base.Configure(c);
  }
 }

 static readonly Dictionary<MethodBase, DelegateRegistration> delegates = new Dictionary<MethodBase, DelegateRegistration>();
 static readonly Dictionary<string, DelegateRegistration> delegatesByKey = new Dictionary<string, DelegateRegistration>(StringComparer.Ordinal);

 static DelegateRegistration RegisterDelegate(MethodInfo method, string[]? fields) {
  if (delegates.TryGetValue(method, out var existing)) return existing;
  var reg = new DelegateRegistration { Method = method, Key = KeyOf(method), Fields = fields };
  delegates[method] = reg; delegatesByKey[reg.Key] = reg;
  harmony.Patch(method, prefix: new HarmonyMethod(typeof(MpBridge), method.IsStatic ? nameof(StaticDelegatePrefix) : nameof(DelegatePrefix)) { priority = Priority.First });
  return reg;
 }

 static bool DelegatePrefix(MethodBase __originalMethod, object? __instance, object?[] __args) {
  if (!Capturing || !delegates.TryGetValue(__originalMethod, out var reg)) return true;
  SendDelegate(reg, __instance, __args);
  return false;
 }

 static bool StaticDelegatePrefix(MethodBase __originalMethod, object?[] __args) => DelegatePrefix(__originalMethod, null, __args);

 /// <summary>
 /// What a delegate's method runs on: nothing (static), a closure of captured variables (sent field by
 /// field), the compiler's shared instance for lambdas that capture nothing ("&lt;&gt;c"), or an ordinary
 /// object (a lambda that only uses "this": sent by its address).
 /// </summary>
 enum Target { Static, Closure, Shared, Object }
 static Target TargetKind(MethodInfo m) {
  if (m.IsStatic) return Target.Static;
  var t = m.DeclaringType!;
  if (MpCodec.IsClosure(t)) return Target.Closure;
  if (t.Name == "<>c") return Target.Shared;
  return Target.Object;
 }

 static IEnumerable<FieldInfo> DelegateFields(DelegateRegistration reg) {
  var type = reg.Method.DeclaringType!;
  if (TargetKind(reg.Method) != Target.Closure) return Enumerable.Empty<FieldInfo>();
  var all = MpCodec.Fields(type).ToList();
  return reg.Fields == null ? all : all.Where(f => reg.Fields.Contains(f.Name));
 }

 static bool SendDelegate(DelegateRegistration reg, object? closure, object?[] args) {
  var ctx = Capture(reg, args, out bool cancel);
  if (cancel || ctx == null) return false;
  var fields = DelegateFields(reg).ToList();
  foreach (var f in fields) {
   var v = f.GetValue(closure);
   if (v == null && (reg.CancelIfNull.Contains(f.Name) || reg.CancelIfAnyFieldNull && !reg.NullAllowed.Contains(f.Name))) return false;
   if (reg.RemoveNulls.Contains(f.Name) && v is IList list) for (int i = list.Count - 1; i >= 0; i--) if (list[i] == null) list.RemoveAt(i);
  }
  byte[] payload;
  try {
   payload = MpCodec.Pack(w => {
    WriteContext(w, ctx);
    if (TargetKind(reg.Method) == Target.Object) MpCodec.Write(w, closure, reg.Method.DeclaringType!);
    foreach (var f in fields) {
     if (reg.FieldTransforms.TryGetValue(f.Name, out var t)) MpCodec.Write(w, InvokeWriter(t, f.GetValue(closure), closure, args), t.Networked);
     else MpCodec.Write(w, f.GetValue(closure), f.FieldType, reg.ExposedFields.Contains(f.Name));
    }
    var ps = reg.Method.GetParameters();
    for (int i = 0; i < ps.Length; i++) if (!ps[i].IsOut) WriteArg(w, reg, i, args[i], ValueOf(ps[i]), closure, args);
   });
  } catch (Exception e) { return Refuse(reg.Key, e); }
  Submit(DelegateKind, reg.Key, payload, ctx);
  return true;
 }

 static string? ApplyDelegate(Intent c) {
  if (!TryPayload(c, out var key, out var bytes)) return null;
  if (!delegatesByKey.TryGetValue(key, out var reg)) return "A mod's synchronized action is unknown on this computer: " + key;
  CallContext ctx; object? target; object?[] args;
  try {
   (ctx, target, args) = MpCodec.Unpack(bytes, r => {
    var x = ReadContext(r);
    var type = reg.Method.DeclaringType!;
    object? t = TargetKind(reg.Method) switch {
     Target.Closure => MpCodec.Construct(type),
     Target.Shared => type.GetField("<>9", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null),
     Target.Object => MpCodec.Read(r, type),
     _ => null,
    };
    foreach (var f in DelegateFields(reg)) {
     object? v = reg.FieldTransforms.TryGetValue(f.Name, out var tr) ? Invoke(tr.Reader, MpCodec.Read(r, tr.Networked)) : MpCodec.Read(r, f.FieldType, reg.ExposedFields.Contains(f.Name));
     f.SetValue(t, v);
    }
    var ps = reg.Method.GetParameters();
    var a = new object?[ps.Length];
    for (int i = 0; i < ps.Length; i++) if (!ps[i].IsOut) a[i] = ReadArg(r, reg, i, ValueOf(ps[i]));
    return (x, t, a);
   });
  } catch (Exception e) { return "A mod's synchronized action could not be read: " + e.Message; }
  return Run(c, ctx, () => {
   if (reg.PreInvoke != null) Invoke(reg.PreInvoke, target, args);
   try { reg.Method.Invoke(target, args); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
   if (reg.PostInvoke != null) Invoke(reg.PostInvoke, target, args);
  });
 }

 // ---- sync fields ----

 sealed class FieldRegistration : IRegistration {
  public Type Root = null!; public string Path = ""; public string Key = "";
  public MemberInfo[] Chain = Array.Empty<MemberInfo>();
  public bool Static, CancelIfValueNull, Buffer, HostOnly, DebugOnly;
  public Delegate? PreApply, PostApply;
  public Type ValueType => Chain[Chain.Length - 1] is FieldInfo f ? f.FieldType : ((PropertyInfo)Chain[Chain.Length - 1]).PropertyType;
  public object? Configure(ProxyCall c) {
   switch (c.Name) {
    case "CancelIfValueNull": CancelIfValueNull = true; break;
    case "InGameLoop": break;
    case "PostApply": PostApply = (Delegate?)c.Args[0]; break;
    case "PreApply": PreApply = (Delegate?)c.Args[0]; break;
    case "SetBufferChanges": Buffer = true; break;
    case "SetDebugOnly": DebugOnly = true; break;
    case "SetVersion": break;
    case "SetHostOnly": HostOnly = true; break;
    case "Watch": WatchField(this, c.Args[0], c.Args[1]); break;
    case "DoSync": SendField(this, c.Args[0], c.Args[1], c.Args.Length > 2 ? c.Args[2] : null); return true;
    case "ToString": return Key;
   }
   return null;
  }
 }

 static readonly Dictionary<string, FieldRegistration> fields = new Dictionary<string, FieldRegistration>(StringComparer.Ordinal);

 /// <summary>A member path: "field", "field/subfield" (fields or properties) from <paramref name="root"/>.</summary>
 static FieldRegistration RegisterField(Type root, string path, bool isStatic) {
  string key = root.FullName + "/" + path;
  if (fields.TryGetValue(key, out var existing)) return existing;
  var chain = new List<MemberInfo>(); var type = root; bool first = true; bool stat = isStatic;
  foreach (var name in path.Split('/')) {
   if (name == "[]") continue;
   var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
   MemberInfo m = (MemberInfo?)AccessTools.Field(type, name) ?? AccessTools.Property(type, name) ?? type.GetMember(name, flags).FirstOrDefault() ?? throw new MissingMemberException(type.FullName, name);
   if (first) stat |= m is FieldInfo f0 && f0.IsStatic || m is PropertyInfo p0 && (p0.GetGetMethod(true)?.IsStatic ?? false);
   first = false;
   chain.Add(m);
   type = m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
  }
  var reg = new FieldRegistration { Root = root, Path = path, Key = key, Chain = chain.ToArray(), Static = stat, Buffer = true };
  fields[key] = reg;
  return reg;
 }

 static object? Get(MemberInfo m, object? o) => m is FieldInfo f ? f.GetValue(o) : ((PropertyInfo)m).GetValue(o);
 static void Set(MemberInfo m, object? o, object? v) { if (m is FieldInfo f) f.SetValue(o, v); else ((PropertyInfo)m).SetValue(o, v); }

 /// <summary>The object that holds the last member of the path, and the value at the end (with the index applied).</summary>
 static object? Holder(FieldRegistration reg, object? target) {
  object? o = target;
  for (int i = 0; i < reg.Chain.Length - 1; i++) { o = Get(reg.Chain[i], o); if (o == null) return null; }
  return o;
 }

 static object? GetValue(FieldRegistration reg, object? target, object? index) {
  var holder = Holder(reg, target);
  if (holder == null && !reg.Static && reg.Chain.Length > 1) return null;
  var v = Get(reg.Chain[reg.Chain.Length - 1], holder);
  if (index == null) return v;
  return v is IList list ? list[(int)index] : v is IDictionary dict ? dict[index] : v;
 }

 static void SetValue(FieldRegistration reg, object? target, object? index, object? value) {
  var holder = Holder(reg, target);
  var last = reg.Chain[reg.Chain.Length - 1];
  if (index == null) { Set(last, holder, value); return; }
  var container = Get(last, holder);
  if (container is IList list) list[(int)index] = value; else if (container is IDictionary dict) dict[index] = value;
 }

 static Type ElementType(FieldRegistration reg, object? index) {
  var t = reg.ValueType;
  if (index == null) return t;
  if (t.IsArray) return t.GetElementType()!;
  if (t.IsGenericType) return t.GetGenericArguments().Last();
  return typeof(object);
 }

 sealed class Watched { public FieldRegistration Reg = null!; public object? Target, Index, Old; }
 static readonly Stack<Watched?> watchStack = new Stack<Watched?>();

 sealed class Buffered { public FieldRegistration Reg = null!; public object? Target, Index, SimValue, ToSend; public float ChangedAt; public bool Sent; }
 static readonly List<Buffered> buffered = new List<Buffered>();

 static void Watch(ProxyCall c) {
  FieldRegistration? reg;
  object? target, index;
  if (c.Args[0] is Type t) { fields.TryGetValue(t.FullName + "/" + (string)c.Args[1]!, out reg); target = c.Args[2]; index = c.Args[3]; }
  else if (c.Args[0] is string path) { reg = fields.Values.FirstOrDefault(f => f.Key == path || f.Key.EndsWith("." + path, StringComparison.Ordinal)); target = c.Args[1]; index = c.Args[2]; }
  else { target = c.Args[0]; reg = FieldFor(target?.GetType(), (string)c.Args[1]!); index = c.Args[2]; }
  if (reg == null) { WarnOnce("Watch of a field that was not registered: " + string.Join(" ", c.Args.Take(2))); return; }
  WatchField(reg, target, index);
 }

 static FieldRegistration? FieldFor(Type? type, string path) {
  for (var t = type; t != null; t = t.BaseType) if (fields.TryGetValue(t.FullName + "/" + path, out var reg)) return reg;
  return null;
 }

 static void WatchField(FieldRegistration reg, object? target, object? index) {
  if (!Capturing) return;
  var old = GetValue(reg, target, index);
  // A buffered change not sent yet is shown in the interface while it is drawn.
  var pending = buffered.FirstOrDefault(b => b.Reg == reg && ReferenceEquals(b.Target, target) && Equals(b.Index, index));
  if (pending != null) { old = pending.SimValue; SetValue(reg, target, index, pending.ToSend); }
  watchStack.Push(new Watched { Reg = reg, Target = target, Index = index, Old = Snapshot(old) });
 }

 static object? Snapshot(object? v) => v is IList list && !(v is Array) ? list.Cast<object>().ToList() : v;

 static bool Same(object? a, object? b) {
  if (a is IEnumerable ea && !(a is string) && b is IEnumerable eb && !(b is string)) return ea.Cast<object>().SequenceEqual(eb.Cast<object>());
  return Equals(a, b);
 }

 static void WatchEnd() {
  while (watchStack.Count > 0) {
   var w = watchStack.Pop();
   if (w == null) return;
   var now = GetValue(w.Reg, w.Target, w.Index);
   var pending = buffered.FirstOrDefault(b => b.Reg == w.Reg && ReferenceEquals(b.Target, w.Target) && Equals(b.Index, w.Index));
   bool changed = !Same(Snapshot(now), pending != null ? pending.ToSend : w.Old);
   if (changed || pending != null) SetValue(w.Reg, w.Target, w.Index, pending?.SimValue ?? w.Old);
   if (!changed) continue;
   if (!w.Reg.Buffer) { SendField(w.Reg, w.Target, now, w.Index); continue; }
   if (pending == null) buffered.Add(new Buffered { Reg = w.Reg, Target = w.Target, Index = w.Index, SimValue = w.Old, ToSend = Snapshot(now), ChangedAt = Time.realtimeSinceStartup });
   else { pending.ToSend = Snapshot(now); pending.ChangedAt = Time.realtimeSinceStartup; pending.Sent = false; }
  }
 }

 /// <summary>Every frame: buffered changes (sliders, text) are sent once they stop changing for a moment.</summary>
 internal static void Update() {
  UpdateFilters();
  if (buffered.Count == 0) return;
  float now = Time.realtimeSinceStartup;
  for (int i = buffered.Count - 1; i >= 0; i--) {
   var b = buffered[i];
   if (!Session.LockstepInputActive) { buffered.RemoveAt(i); continue; }
   if (!b.Sent && now - b.ChangedAt > 0.25f) { SendField(b.Reg, b.Target, b.ToSend, b.Index); b.Sent = true; b.ChangedAt = now; }
   else if (b.Sent && now - b.ChangedAt > 1.5f) buffered.RemoveAt(i);   // the replay has set the value by now
  }
 }

 static void SendField(FieldRegistration reg, object? target, object? value, object? index) {
  if (reg.HostOnly && !Session.Hosting) { Session.Notify("Only the host can change this"); return; }
  if (reg.CancelIfValueNull && value == null) return;
  byte[] payload;
  try {
   payload = MpCodec.Pack(w => {
    if (!reg.Static) MpCodec.Write(w, target, reg.Root);
    MpCodec.Write(w, index, typeof(object));
    MpCodec.Write(w, value, ElementType(reg, index));
   });
  } catch (Exception e) { Refuse(reg.Key, e); return; }
  Submit(FieldKind, reg.Key, payload, null);
 }

 static string? ApplyField(Intent c) {
  if (!TryPayload(c, out var key, out var bytes)) return null;
  if (!fields.TryGetValue(key, out var reg)) return "A mod's synchronized setting is unknown on this computer: " + key;
  object? target = null, index, value;
  try {
   (target, index, value) = MpCodec.Unpack(bytes, r => {
    object? t = reg.Static ? null : MpCodec.Read(r, reg.Root);
    var i = MpCodec.Read(r, typeof(object));
    return (t, i, MpCodec.Read(r, ElementType(reg, i)));
   });
  } catch (Exception e) { return "A mod's synchronized setting could not be read: " + e.Message; }
  if (!reg.Static && target == null) return "The object of a mod's setting no longer exists";
  return Run(c, new CallContext(), () => {
   if (reg.PreApply != null) Invoke(reg.PreApply, target, value);
   SetValue(reg, target, index, value);
   if (reg.PostApply != null) Invoke(reg.PostApply, target, value);
  });
 }

 // ---- RegisterAll: the attributes ----

 static void RegisterAll(Assembly assembly) {
  int m = 0, f = 0, w = 0;
  foreach (var type in AccessTools.GetTypesFromAssembly(assembly)) {
   foreach (var method in AccessTools.GetDeclaredMethods(type)) {
    foreach (var attr in method.GetCustomAttributes(false)) {
     var at = attr.GetType();
     if (at.FullName == "Multiplayer.API.SyncMethodAttribute") {
      try {
       var reg = RegisterMethod(method, null);
       reg.Context = Convert.ToInt32(at.GetField("context")!.GetValue(attr));
       reg.CancelIfAnyArgNull = (bool)at.GetField("cancelIfAnyArgNull")!.GetValue(attr)!;
       reg.CancelIfNoMapSelection = (bool)(at.GetField("cancelIfNoSelectedMapObjects")?.GetValue(attr) ?? false);
       reg.CancelIfNoWorldSelection = (bool)(at.GetField("cancelIfNoSelectedWorldObjects")?.GetValue(attr) ?? false);
       reg.DebugOnly = (bool)(at.GetField("debugOnly")?.GetValue(attr) ?? false);
       if (at.GetField("exposeParameters")?.GetValue(attr) is int[] exposed) foreach (var i in exposed) reg.Exposed.Add(i);
       m++;
      } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not register " + type.FullName + "." + method.Name + ": " + e.Message); }
     } else if (at.FullName == "Multiplayer.API.SyncDialogNodeTreeAttribute") {
      try { RegisterMethod(method, null); m++; }
      catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not register the dialog " + type.FullName + "." + method.Name + ": " + e.Message); }
     } else if (at.FullName == "Multiplayer.API.PauseLockAttribute") {
      try {
       var delegateType = at.Assembly.GetType("Multiplayer.API.PauseLockDelegate")!;
       RegisterPauseLock(Delegate.CreateDelegate(delegateType, method));
      } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not register the pause lock " + type.FullName + "." + method.Name + ": " + e.Message); }
     } else if (at.FullName == "Multiplayer.API.SyncWorkerAttribute") {
      try {
       var ps = method.GetParameters();
       var target = ps[1].ParameterType.GetElementType()!;
       var delegateType = ps[0].ParameterType.Assembly.GetType("Multiplayer.API.SyncWorkerDelegate`1")!.MakeGenericType(target);
       MpCodec.RegisterWorker(target, Delegate.CreateDelegate(delegateType, method), (bool)at.GetField("isImplicit")!.GetValue(attr)!, (bool)at.GetField("shouldConstruct")!.GetValue(attr)!);
       w++;
      } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not register the sync worker " + type.FullName + "." + method.Name + ": " + e.Message); }
     }
    }
   }
   foreach (var field in AccessTools.GetDeclaredFields(type)) {
    foreach (var attr in field.GetCustomAttributes(false)) {
     var at = attr.GetType();
     if (at.FullName != "Multiplayer.API.SyncFieldAttribute") continue;
     try {
      var reg = RegisterField(type, field.Name, field.IsStatic);
      reg.CancelIfValueNull = (bool)at.GetField("cancelIfValueNull")!.GetValue(attr)!;
      reg.Buffer = (bool)(at.GetField("bufferChanges")?.GetValue(attr) ?? true);
      reg.HostOnly = (bool)(at.GetField("hostOnly")?.GetValue(attr) ?? false);
      reg.DebugOnly = (bool)(at.GetField("debugOnly")?.GetValue(attr) ?? false);
      f++;
     } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not register the field " + type.FullName + "." + field.Name + ": " + e.Message); }
    }
   }
  }
  Log.Message("[RimCoop] Multiplayer API: " + assembly.GetName().Name + " registered " + m + " methods, " + f + " fields, " + w + " workers.");
 }
}

// ---- input overrides while a synchronized call replays ----

[HarmonyPatch(typeof(UI), nameof(UI.MouseCell))]
static class MpMouseCellPatch {
 static bool Prefix(ref IntVec3 __result) {
  if (MpBridge.Executing == 0 || MpBridge.MouseOverride is not IntVec3 cell) return true;
  __result = cell;
  return false;
 }
}

[HarmonyPatch]
static class MpQueueKeyPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.IsDownEvent));
  yield return AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.IsDown));
 }
 static bool Prefix(KeyBindingDef __instance, ref bool __result) {
  if (MpBridge.Executing == 0 || MpBridge.QueueOverride is not bool queue || __instance != KeyBindingDefOf.QueueOrder) return true;
  __result = queue;
  return false;
 }
}
}
