using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Large results of a window (a whole reformed ideoligion) travel as the game's own save XML. The XML
/// is compressed and split into Dialog "Blob" commands (op 21); every peer collects the parts in
/// order, and when the last one arrives loads the object exactly as a save would, with its references
/// pointing to the things, pawns, factions and world objects that already exist.
/// </summary>
internal static class BlobSync {
 const int Chunk = 6000, MaxChunks = 64, MaxUnpacked = 16 * 1024 * 1024;
 static readonly Dictionary<string, StringBuilder> parts = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
 static readonly Dictionary<string, Func<string, string, string?>> handlers = new Dictionary<string, Func<string, string, string?>>(StringComparer.Ordinal);

 static BlobSync() { handlers["ideo-reform"] = IdeoReformSync.ApplyBlob; }

 internal static void Send(string kind, string target, string xml) {
  string packed = Pack(xml);
  string id = Guid.NewGuid().ToString("N").Substring(0, 12);
  int count = (packed.Length + Chunk - 1) / Chunk;
  if (count > MaxChunks) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return; }
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  for (int i = 0; i < count; i++)
   Session.SubmitLockstep(ActionKind.Dialog, i, count, value: (int)DialogSync.Op.Blob, def: kind, stuff: id + "|" + target, mapId: map, option: packed.Substring(i * Chunk, Math.Min(Chunk, packed.Length - i * Chunk)));
 }

 internal static string? Apply(Intent c) {
  string key = c.Scope + "|" + c.Stuff;
  // The numbers come from another player: one unfinished change per sender, of the size Send can make.
  if (c.X < 1 || c.X > MaxChunks || c.Pawn < 0 || c.Pawn >= c.X || c.Option.Length > Chunk) return "Invalid value";
  if (c.Pawn == 0) {
   foreach (var old in parts.Keys.Where(k => k.StartsWith(c.Scope + "|", StringComparison.Ordinal)).ToList()) parts.Remove(old);
   parts[key] = new StringBuilder();
  }
  if (!parts.TryGetValue(key, out var sb)) return "Invalid value";
  if (sb.Length + c.Option.Length > Chunk * MaxChunks) { parts.Remove(key); return "Invalid value"; }
  sb.Append(c.Option);
  if (c.Pawn < c.X - 1) return null;
  parts.Remove(key);
  if (!handlers.TryGetValue(c.Def, out var apply)) return "Unknown command";
  string xml;
  try { xml = Unpack(sb.ToString()); } catch { return "Invalid value"; }
  string target = c.Stuff.Substring(c.Stuff.IndexOf('|') + 1);
  return apply(target, xml);
 }

 internal static void Reset() => parts.Clear();

 static string Pack(string text) {
  using var output = new MemoryStream();
  using (var deflate = new DeflateStream(output, CompressionMode.Compress)) { var bytes = Encoding.UTF8.GetBytes(text); deflate.Write(bytes, 0, bytes.Length); }
  return Convert.ToBase64String(output.ToArray());
 }

 static string Unpack(string packed) {
  using var input = new DeflateStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress);
  using var output = new MemoryStream();
  var buffer = new byte[81920];
  int n;
  while ((n = input.Read(buffer, 0, buffer.Length)) > 0) {
   if (output.Length + n > MaxUnpacked) throw new InvalidDataException("Change is too large");
   output.Write(buffer, 0, n);
  }
  return Encoding.UTF8.GetString(output.ToArray());
 }
}

// Shared state kept outside the save is dropped with every load: a joining player starts without it.
[HarmonyPatch(typeof(Game), nameof(Game.LoadGame))]
static class UnsavedSharedStateReset {
 static void Prefix() {
  BlobSync.Reset(); RitualSync.calledOff.Clear();
  // Loading a save by hand goes through the menu, which cancels a running ending countdown; a co-op reload does not.
  if (ShipCountdown.CountingDown) ShipCountdown.CancelCountdown();
  if (ArchonexusCountdown.CountdownActivated) ArchonexusCountdown.CancelCountdown();
 }
}

/// <summary>Saving one object to XML and loading it back with references into the running game.</summary>
internal static class ScribeSync {
 internal static string? Save(IExposable o) {
  if (Scribe.mode != LoadSaveMode.Inactive) return null;
  string xml = Scribe.saver.DebugOutputFor(o);
  return string.IsNullOrEmpty(xml) ? null : xml;
 }

 static readonly AccessTools.FieldRef<CrossRefHandler, LoadedObjectDirectory> directory = AccessTools.FieldRefAccess<CrossRefHandler, LoadedObjectDirectory>("loadedObjectDirectory");

 /// <summary>Loads "saveable" from XML written by <see cref="Save"/>. Must run where Scribe is inactive.</summary>
 internal static T? Load<T>(string xml) where T : class, IExposable {
  if (Scribe.mode != LoadSaveMode.Inactive) { Log.Warning("[RimCoop] cannot load while Scribe is " + Scribe.mode); return null; }
  // The saved object is the document's root element ("saveable"); loading looks for it under a parent.
  var doc = new XmlDocument();
  doc.LoadXml("<root>" + xml + "</root>");
  Check(doc);
  T? result = null;
  try {
   Scribe.loader.curXmlParent = doc.DocumentElement;
   Scribe.loader.curParent = null;
   Scribe.loader.curPathRelToParent = null;
   Scribe.mode = LoadSaveMode.LoadingVars;
   Scribe_Deep.Look(ref result, "saveable");
   Supply(directory(Scribe.loader.crossRefs));
   Scribe.loader.crossRefs.ResolveAllCrossReferences();
   Scribe.loader.initer.DoAllPostLoadInits();
  } finally {
   Scribe.loader.crossRefs.Clear(false);
   Scribe.loader.initer.Clear();
   Scribe.loader.curXmlParent = null;
   Scribe.loader.curParent = null;
   Scribe.loader.curPathRelToParent = null;
   Scribe.mode = LoadSaveMode.Inactive;
  }
  return result;
 }

 /// <summary>Refuses XML that names an object a save never holds.</summary>
 internal static void Check(XmlDocument doc) {
  if (!CommandTypes.ClassesAllowed(doc.DocumentElement!, name => GenTypes.GetTypeInAnyAssembly(name), typeof(IExposable)))
   throw new InvalidDataException("The synchronized object names a type that a save does not hold");
 }

 /// <summary>What a loaded object may refer to: things (also held ones), world pawns, factions, maps, world objects,
 /// ideoligions, precepts and quests, except those that are part of the loaded object itself.</summary>
 static void Supply(LoadedObjectDirectory dir) {
  var seen = new HashSet<string>(Scribe.loader.crossRefs.crossReferencingExposables.OfType<ILoadReferenceable>().Select(r => { try { return r.GetUniqueLoadID() ?? ""; } catch { return ""; } }), StringComparer.Ordinal);
  void Add(ILoadReferenceable? r) { if (r == null) return; string id; try { id = r.GetUniqueLoadID(); } catch { return; } if (seen.Add(id)) dir.RegisterLoaded(r); }
  var held = new List<Thing>();
  foreach (var map in Find.Maps) {
   Add(map);
   foreach (var t in map.listerThings.AllThings) Add(t);
   held.Clear();
   ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForGroup(ThingRequestGroup.Everything), held, true, null, false);
   foreach (var t in held) Add(t);
  }
  foreach (var p in Find.WorldPawns.AllPawnsAliveOrDead) Add(p);
  foreach (var f in Find.FactionManager.AllFactionsListForReading) Add(f);
  foreach (var w in Find.WorldObjects.AllWorldObjects) Add(w);
  foreach (var ideo in Find.IdeoManager.IdeosListForReading) { Add(ideo); foreach (var precept in ideo.PreceptsListForReading) Add(precept); }
  foreach (var quest in Find.QuestManager.QuestsListForReading) Add(quest);
 }
}

/// <summary>
/// Reforming an ideoligion (Ideology): the reform window edits a copy and, when confirmed, runs
/// IdeoDevelopmentUtility.ApplyChangesToIdeo(ideo, copy). That call from this player's input sends the
/// copy as save XML; every peer loads the same copy and applies the same reform at the same tick.
/// </summary>
internal static class IdeoReformSync {
 internal static int Replaying;
 const string Kind = "ideo-reform";


 internal static bool Capture(Ideo ideo, Ideo newIdeo) {
  if (Replaying > 0 || Session.InSimulation || !EditWatch.Active) return false;
  TemporaryNumbers(ideo, newIdeo);
  var xml = ScribeSync.Save(newIdeo);
  if (xml == null) { Session.Notify("Reforming the ideoligion is not synchronized in co-op yet"); return true; }
  BlobSync.Send(Kind, ideo.id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Stamp(ideo), WithoutHolders(xml));
  return true;
 }

 /// <summary>
 /// What was added in the window has numbers the interface took and gave back, so two additions can carry the same one and the
 /// copy then does not load cleanly. Until CatchUp gives the real numbers, each gets its own (-1 means "none" to the game).
 /// </summary>
 static void TemporaryNumbers(Ideo ideo, Ideo copy) {
  var precepts = new HashSet<int>(ideo.PreceptsListForReading.Select(p => p.Id));
  var demands = new HashSet<int>(ideo.PreceptsListForReading.OfType<Precept_Building>().Where(b => b.presenceDemand != null).Select(b => (int)demandId.GetValue(b.presenceDemand)));
  int next = -2;
  foreach (var p in copy.PreceptsListForReading) {
   if (!precepts.Contains(p.Id)) preceptId(p) = next--;
   if (p is Precept_Building b && b.presenceDemand != null && !demands.Contains((int)demandId.GetValue(b.presenceDemand))) demandId.SetValue(b.presenceDemand, next--);
  }
 }

 /// <summary>Which reform this is: a second one, confirmed while the first was on its way, is refused.</summary>
 static string Stamp(Ideo ideo) => ideo.development == null ? "-" : ideo.development.reformCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + (ideo.development.CanReformNow ? "+" : "");

 /// <summary>Who holds a role is not decided in the reform window, and the loaded copy could not keep them anyway: a role checks
 /// that its holder follows its own ideoligion, and a copy is followed by nobody.</summary>
 static string WithoutHolders(string xml) {
  var doc = new XmlDocument();
  doc.LoadXml(xml);
  foreach (var node in doc.SelectNodes("//precepts/li/chosenPawn/*|//precepts/li/chosenPawns/li|//precepts/li/chosenPawnsCache/li")!.Cast<XmlNode>().ToList()) node.ParentNode!.RemoveChild(node);
  return doc.OuterXml;
 }

 static readonly AccessTools.FieldRef<Precept_RoleSingle, IdeoRoleInstance> single = AccessTools.FieldRefAccess<Precept_RoleSingle, IdeoRoleInstance>("chosenPawn");
 static readonly AccessTools.FieldRef<Precept_RoleMulti, List<IdeoRoleInstance>> former = AccessTools.FieldRefAccess<Precept_RoleMulti, List<IdeoRoleInstance>>("chosenPawnsCache");
 static readonly AccessTools.FieldRef<Precept_Relic, bool> relicGenerated = AccessTools.FieldRefAccess<Precept_Relic, bool>("relicGenerated");
 static readonly AccessTools.FieldRef<Precept_Relic, Thing> relic = AccessTools.FieldRefAccess<Precept_Relic, Thing>("generatedRelic");
 static readonly AccessTools.FieldRef<Precept_Ritual, int> lastFinished = AccessTools.FieldRefAccess<Precept_Ritual, int>("lastFinishedTick");

 /// <summary>
 /// Brings the window's copy up to now. The copy was made when the window opened: precepts it shares with the ideoligion
 /// take over what the game itself changes (role holders, performed rituals, found relics), and precepts added in the window
 /// get their numbers here, where every peer counts the same (the interface gives back the ones it takes).
 /// </summary>
 static void CatchUp(Ideo ideo, Ideo copy) {
  var live = ideo.PreceptsListForReading;
  foreach (var to in copy.PreceptsListForReading) {
   var from = live.FirstOrDefault(p => p.Id == to.Id && p.def == to.def && p.GetType() == to.GetType());
   if (from == null) {
    preceptId(to) = Find.UniqueIDsManager.GetNextPreceptID();
    // An ideology building carries a second number of its own, also taken (and given back) by the window.
    if (to is Precept_Building building && building.presenceDemand != null) demandId.SetValue(building.presenceDemand, Find.UniqueIDsManager.GetNextPresenceDemandID());
    continue;
   }
   // "Regenerate" on a building gives it a new demand, with a number the window took and gave back.
   if (to is Precept_Building rebuilt && rebuilt.presenceDemand != null) {
    var had = ((Precept_Building)from).presenceDemand;
    if (had == null || (int)demandId.GetValue(had) != (int)demandId.GetValue(rebuilt.presenceDemand)) demandId.SetValue(rebuilt.presenceDemand, Find.UniqueIDsManager.GetNextPresenceDemandID());
   }
   switch (to) {
    case Precept_RoleSingle role: single(role) = single((Precept_RoleSingle)from); break;
    case Precept_RoleMulti role:
     role.chosenPawns = ((Precept_RoleMulti)from).chosenPawns.ToList();
     former(role) = former((Precept_RoleMulti)from).ToList();
     break;
    case Precept_Relic r: relicGenerated(r) = relicGenerated((Precept_Relic)from); relic(r) = relic((Precept_Relic)from); break;
    case Precept_Ritual ritual:
     var now = (Precept_Ritual)from;
     ritual.activeObligations = now.activeObligations;
     lastFinished(ritual) = lastFinished(now);
     ritual.abilityOnCooldownUntilTick = now.abilityOnCooldownUntilTick;
     break;
   }
   if (to is Precept_Role a && from is Precept_Role b) active(a) = active(b);
  }
  copy.relicsCollected = ideo.relicsCollected;
  if (ideo.development != null && copy.development != null) ideo.development.CopyTo(copy.development);
 }
 static readonly FieldInfo demandId = AccessTools.Field(typeof(IdeoBuildingPresenceDemand), "ID");
 internal static readonly AccessTools.FieldRef<Precept, int> preceptId = AccessTools.FieldRefAccess<Precept, int>("ID");
 static readonly AccessTools.FieldRef<Precept_Role, bool> active = AccessTools.FieldRefAccess<Precept_Role, bool>("active");

 internal static string? ApplyBlob(string target, string xml) {
  int colon = target.IndexOf(':');
  string stamp = target.Substring(colon + 1);
  target = target.Substring(0, colon);
  var ideo = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id.ToString(System.Globalization.CultureInfo.InvariantCulture) == target);
  if (ideo == null) return "The target no longer exists";
  if (stamp != Stamp(ideo)) return "This ideoligion has already been reformed; open the window again";
  Ideo? copy;
  try { copy = ScribeSync.Load<Ideo>(xml); } catch (Exception e) { Log.Warning("[RimCoop] reform load failed: " + e); return "Command execution failed"; }
  if (copy == null) { Log.Warning("[RimCoop] reform: the ideoligion copy did not load"); return "Command execution failed"; }
  Replaying++;
  string stage = "copy";
  try {
   // Built like the reform window builds its copy (a new ideoligion of the same foundation, then CopyTo),
   // so everything a save does not hold (back references, trackers) is set up as the game expects.
   int loadedNull = copy.PreceptsListForReading.RemoveAll(x => x == null || x.def == null);
   if (loadedNull > 0) Log.Warning("[RimCoop] reform: " + loadedNull + " precept(s) of the copy did not load");
   stage = "catching up"; CatchUp(ideo, copy);
   stage = "copy";
   var fresh = IdeoGenerator.MakeIdeo(ideo.foundation.def);
   copy.CopyTo(fresh);
   // IdeoDevelopmentUtility.ApplyChangesToIdeo, step by step so a failure names its step.
   stage = "precepts to remove";
   var remove = new List<Precept>();
   getPreceptsToRemove.Invoke(null, new object[] { ideo, fresh, remove });
   stage = "pre-reform";
   var devField = AccessTools.Field(typeof(IdeoDevelopmentTracker), "ideo");
   if (ideo.development != null && devField.GetValue(ideo.development) == null) devField.SetValue(ideo.development, ideo);
   // A fixed (not fluid) ideoligion has no development tracker; only the tracker's bookkeeping is skipped.
   ideo.development?.Notify_PreReform(fresh);
   stage = "apply"; fresh.CopyTo(ideo);
   stage = "styles"; updateStyles.Invoke(null, new object[] { ideo });
   stage = "reformed"; ideo.development?.Notify_Reformed();
   stage = "removed precepts"; foreach (var p in remove) p.Notify_RemovedByReforming();
   // The game remembers what each ideoligion thinks of each food and never forgets it: a peer that asked before the
   // reform kept the old answer.
   (AccessTools.Field(typeof(FoodUtility), "ideoIngestThoughtsCache").GetValue(null) as System.Collections.IDictionary)?.Clear();
   return null;
  } catch (Exception e) {
   var devIdeo = ideo.development == null ? null : AccessTools.Field(typeof(IdeoDevelopmentTracker), "ideo").GetValue(ideo.development);
   Log.Warning("[RimCoop] reform failed at '" + stage + "' (development=" + (ideo.development != null) + " development.ideo=" + (devIdeo != null) + " copy precepts=" + copy.PreceptsListForReading.Count + "): " + (e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
   return "Command execution failed";
  } finally { Replaying--; }
 }
 static readonly System.Reflection.MethodInfo getPreceptsToRemove = AccessTools.Method(typeof(IdeoDevelopmentUtility), "GetPreceptsToRemove");
 static readonly System.Reflection.MethodInfo updateStyles = AccessTools.Method(typeof(IdeoDevelopmentUtility), "UpdateAllStyleReferences");
}

/// <summary>
/// Interface code never takes IDs from the shared counters for good: windows build temporary objects
/// (the reform window's copy of an ideoligion and its precepts, a bill or a job that becomes a
/// command instead). Whatever the interface took during one frame is given back when the simulation
/// did not run in between, so every peer keeps issuing the same IDs.
/// </summary>
internal static class UiIdCounters {
 static readonly System.Reflection.FieldInfo[] counters = typeof(UniqueIDsManager).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();
 internal sealed class State { public int[] Values = null!; public int Epoch; public UniqueIDsManager Manager = null!; }
 internal static State? Take() {
  if (!Session.LockstepInputActive || Session.InSimulation || Current.Game == null || Find.UniqueIDsManager == null) return null;
  return new State { Values = counters.Select(f => (int)f.GetValue(Find.UniqueIDsManager)).ToArray(), Epoch = Session.SimEpoch, Manager = Find.UniqueIDsManager };
 }
 internal static void Restore(State? s) {
  if (s == null || s.Epoch != Session.SimEpoch || Current.Game == null || !ReferenceEquals(Find.UniqueIDsManager, s.Manager)) return;
  for (int i = 0; i < counters.Length; i++) {
   if ((int)counters[i].GetValue(s.Manager) == s.Values[i]) continue;
#if RIMCOOP_QA
   Log.Message("[RimCoop QA IDS] interface took " + counters[i].Name + " " + s.Values[i] + " -> " + counters[i].GetValue(s.Manager) + "; given back");
#endif
   counters[i].SetValue(s.Manager, s.Values[i]);
  }
 }
}

[HarmonyPatch(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI))]
static class UiIdCountersPatch {
 static void Prefix(out UiIdCounters.State? __state) => __state = UiIdCounters.Take();
 static Exception? Finalizer(UiIdCounters.State? __state, Exception? __exception) { UiIdCounters.Restore(__state); return __exception; }
}

[HarmonyPatch(typeof(IdeoDevelopmentUtility), nameof(IdeoDevelopmentUtility.ApplyChangesToIdeo))]
static class IdeoReformPatch {
 static bool Prefix(Ideo ideo, Ideo newIdeo) => !IdeoReformSync.Capture(ideo, newIdeo);
}

/// <summary>
/// "Regenerate" on a precept in the reform window gives it a new number (the game calls Init again). CatchUp knows a precept by
/// its number, so a role would lose its holder and a ritual its cooldown; in co-op the precept keeps the number it had.
/// </summary>
[HarmonyPatch(typeof(Precept), nameof(Precept.Regenerate))]
static class RegeneratedPreceptNumber {
 static void Prefix(Precept __instance, out int? __state) => __state = OutsideSimulation.Now ? IdeoReformSync.preceptId(__instance) : (int?)null;
 static Exception? Finalizer(Precept __instance, int? __state, Exception? __exception) {
  if (__state is int number) IdeoReformSync.preceptId(__instance) = number;
  return __exception;
 }
}
}
