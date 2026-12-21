using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop.MpApi {
/// <summary>
/// How game objects travel in Multiplayer API calls: by the same addresses every RimCoop command uses
/// (game IDs, never object identity), so the receiving peer finds its own copy of the object.
/// Value types without a codec of their own (IntVec3, Rot4, CellRect, LocalTargetInfo, Color...) go
/// field by field (MpCodec), with the things inside them by ID.
/// </summary>
internal static class MpGameCodecs {
 internal static void Register() {
  if (MpCodec.Codecs.Count > 0) return;
  MpCodec.Codecs.Add(new DefCodec());
  MpCodec.Codecs.Add(new ThingCodec());
  MpCodec.Codecs.Add(new HediffCodec());
  MpCodec.Codecs.Add(new DesignatorCodec());
  MpCodec.Codecs.Add(new JobDriverCodec());
  MpCodec.Codecs.Add(new DefWorkerCodec());
  MpCodec.Codecs.Add(new InspectTabCodec());
  MpCodec.Codecs.Add(new PawnPieceCodec());
  MpCodec.Codecs.Add(new AddressCodec());
  if (SidearmPairCodec.TryCreate() is SidearmPairCodec sidearm) MpCodec.Codecs.Add(sidearm);
  MpCodec.Codecs.Add(new ExposableCodec());
 }

 sealed class DefCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Def).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) { var d = (Def)value; w.Write(MpCodec.TypeName(d.GetType())); w.Write(d.defName); }
  public object? Read(BinaryReader r, Type type) {
   var defType = MpCodec.TypeByName(r.ReadString()) ?? throw new InvalidDataException("Unknown def type");
   string name = r.ReadString();
   return GenDefDatabase.GetDefSilentFail(defType, name, false) ?? throw new InvalidDataException("Unknown def " + defType.Name + " " + name);
  }
 }

 sealed class ThingCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Thing).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) {
   var thing = (Thing)value;
   if (thing.thingIDNumber <= 0) throw new NotSupportedException("A thing without an ID (" + thing.def?.defName + ") cannot be synchronized");
   w.Write(thing.thingIDNumber);
  }
  public object? Read(BinaryReader r, Type type) {
   int id = r.ReadInt32();
   var thing = EditAddress.FindThing(id) ?? Find.WorldPawns?.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == id);
   if (thing == null) throw new InvalidDataException("Thing " + id + " no longer exists");
   if (!type.IsInstanceOfType(thing)) throw new InvalidDataException("Thing " + id + " is not a " + type.Name);
   return thing;
  }
 }

 sealed class HediffCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Hediff).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) {
   var h = (Hediff)value;
   w.Write(h.pawn?.thingIDNumber ?? -1); w.Write(h.loadID);
  }
  public object? Read(BinaryReader r, Type type) {
   int pawnId = r.ReadInt32(), loadId = r.ReadInt32();
   var pawn = EditAddress.FindThing(pawnId) as Pawn ?? Find.WorldPawns?.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == pawnId);
   return pawn?.health?.hediffSet?.hediffs.FirstOrDefault(h => h.loadID == loadId) ?? throw new InvalidDataException("Hediff no longer exists");
  }
 }

 sealed class DesignatorCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Designator).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) => w.Write(DesignatorRegistry.KeyOf((Designator)value) ?? throw new NotSupportedException("This designator cannot be synchronized"));
  public object? Read(BinaryReader r, Type type) => DesignatorRegistry.Resolve(r.ReadString()) ?? throw new InvalidDataException("Designator unavailable on this peer");
 }

 static Pawn PawnById(int id) => EditAddress.FindThing(id) as Pawn ?? Find.WorldPawns?.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == id) ?? throw new InvalidDataException("Pawn " + id + " no longer exists");

 /// <summary>A job driver: the current driver of its pawn.</summary>
 sealed class JobDriverCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Verse.AI.JobDriver).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) => w.Write(((Verse.AI.JobDriver)value).pawn?.thingIDNumber ?? throw new NotSupportedException("Job driver without a pawn"));
  public object? Read(BinaryReader r, Type type) {
   var driver = PawnById(r.ReadInt32()).jobs?.curDriver;
   return driver != null && type.IsInstanceOfType(driver) ? driver : throw new InvalidDataException("The pawn's job has changed");
  }
 }

 /// <summary>Workers that belong to a def (permits, work givers, pawn table columns): by that def.</summary>
 sealed class DefWorkerCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(RoyalTitlePermitWorker).IsAssignableFrom(t) || typeof(WorkGiver).IsAssignableFrom(t) || typeof(PawnColumnWorker).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) {
   Def def = value switch { RoyalTitlePermitWorker p => p.def, WorkGiver g => g.def, PawnColumnWorker c => c.def, _ => null! };
   if (def == null) throw new NotSupportedException("Worker without a def");
   w.Write(MpCodec.TypeName(def.GetType())); w.Write(def.defName);
  }
  public object? Read(BinaryReader r, Type type) {
   var def = GenDefDatabase.GetDefSilentFail(MpCodec.TypeByName(r.ReadString()) ?? typeof(Def), r.ReadString(), false);
   object? worker = def switch { RoyalTitlePermitDef p => p.Worker, WorkGiverDef g => g.Worker, PawnColumnDef c => c.Worker, _ => null };
   return worker ?? throw new InvalidDataException("Unknown worker");
  }
 }

 /// <summary>Inspect tabs are shared instances per type.</summary>
 sealed class InspectTabCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(InspectTabBase).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) => w.Write(MpCodec.TypeName(value.GetType()));
  public object? Read(BinaryReader r, Type type) => InspectTabManager.GetSharedInstance(MpCodec.TypeByName(r.ReadString()) ?? throw new InvalidDataException("Unknown tab"));
 }

 /// <summary>A pawn's needs and abilities: the pawn and the def.</summary>
 sealed class PawnPieceCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(Need).IsAssignableFrom(t) || typeof(Ability).IsAssignableFrom(t);
  public void Write(BinaryWriter w, object value, Type type) {
   switch (value) {
    case Need n: w.Write(PawnOf(n)?.thingIDNumber ?? -1); w.Write(n.def.defName); break;
    case Ability a: w.Write(a.pawn?.thingIDNumber ?? -1); w.Write(a.def.defName); break;
   }
  }
  public object? Read(BinaryReader r, Type type) {
   var pawn = PawnById(r.ReadInt32()); string def = r.ReadString();
   object? o = typeof(Need).IsAssignableFrom(type) ? pawn.needs?.AllNeeds.FirstOrDefault(n => n.def.defName == def) : pawn.abilities?.GetAbility(DefDatabase<AbilityDef>.GetNamed(def));
   return o ?? throw new InvalidDataException("No longer exists: " + def);
  }
  static readonly FieldInfo needPawn = AccessTools.Field(typeof(Need), "pawn");
  static Pawn? PawnOf(Need n) => needPawn.GetValue(n) as Pawn;
 }

 /// <summary>Everything RimCoop's edit commands can address (EditAddress): comps, zones, areas, bills, policies, maps, factions...</summary>
 sealed class AddressCodec : IMpTypeCodec {
  static readonly Type[] Bases = {
   typeof(ThingComp), typeof(Zone), typeof(Area), typeof(Bill), typeof(Policy), typeof(StorageSettings), typeof(SlotGroup), typeof(StorageGroup),
   typeof(Map), typeof(Faction), typeof(Ideo), typeof(Precept), typeof(WorldObject), typeof(WorldObjectComp), typeof(Letter), typeof(Storyteller),
   typeof(IdeoManager), typeof(MechanitorControlGroup), typeof(GameComponent), typeof(WorldComponent), typeof(MapComponent), typeof(AutoSlaughterManager), typeof(Pawn_PlayerSettings), typeof(Pawn_GuestTracker), typeof(Pawn_TrainingTracker),
  };
  public bool Handles(Type t) => Bases.Any(b => b.IsAssignableFrom(t)) || IsPawnPart(t);

  /// <summary>A pawn tracker (Pawn_*Tracker): a type with a "pawn" field that a Pawn field holds.</summary>
  static bool IsPawnPart(Type t) => AccessTools.Field(t, "pawn")?.FieldType == typeof(Pawn) && typeof(Pawn).GetFields(BindingFlags.Public | BindingFlags.Instance).Any(f => f.FieldType.IsAssignableFrom(t) && f.FieldType != typeof(object));

  public void Write(BinaryWriter w, object value, Type type) => w.Write(EditAddress.Of(value) ?? throw new NotSupportedException("RimCoop cannot address this " + value.GetType().Name));
  public object? Read(BinaryReader r, Type type) {
   string address = r.ReadString();
   var o = EditAddress.Resolve(address) ?? throw new InvalidDataException("No longer exists: " + address);
   if (!type.IsInstanceOfType(o)) throw new InvalidDataException(address + " is not a " + type.Name);
   return o;
  }
 }

 /// <summary>Other saveable objects (IExposable): their saved XML, loaded back with references into the game.</summary>
 sealed class ExposableCodec : IMpTypeCodec {
  public bool Handles(Type t) => typeof(IExposable).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface;
  public void Write(BinaryWriter w, object value, Type type) => w.Write(ScribeSync.Save((IExposable)value) ?? throw new NotSupportedException("Could not save " + type.Name));
  public object? Read(BinaryReader r, Type type) {
   string xml = r.ReadString();
   var load = typeof(ScribeSync).GetMethod(nameof(ScribeSync.Load), BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.MakeGenericMethod(type);
   return load.Invoke(null, new object[] { xml }) ?? throw new InvalidDataException("Could not load " + type.Name);
  }
 }
}
}
