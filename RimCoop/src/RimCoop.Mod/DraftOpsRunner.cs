using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Runs the operations of a finished draft (DraftOps) on the real pawn: inside the shared simulation, the
/// same way on every computer. Only the game's own code: the editor mod takes no part here.
/// </summary>
static class DraftOpsRunner {
 internal static Pawn? Find_(int id) => PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.thingIDNumber == id)
  ?? Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse)).OfType<Corpse>().Select(c => c.InnerPawn).FirstOrDefault(p => p?.thingIDNumber == id);

 static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
 static float Float(string s) => float.Parse(s, CultureInfo.InvariantCulture);
 static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
 internal static string Pack(Color c) => F(c.r) + "," + F(c.g) + "," + F(c.b) + "," + F(c.a);
 static Color Colour(string s) { var p = s.Split(',').Select(Float).ToArray(); return new Color(p[0], p[1], p[2], p[3]); }
 static T Def_<T>(string name) where T : Def => DefDatabase<T>.GetNamed(name);
 static T? Optional<T>(string name) where T : Def => name.Length == 0 ? null : DefDatabase<T>.GetNamed(name);

 /// <summary>The part of a pawn an operation belongs to, for the "not carried over" message.</summary>
 static string Part(string op) {
  switch (op.TrimEnd('+', '-')) {
   case "name3": case "name1": return "Name";
   case "bio": case "chrono": return "Age";
   case "gender": case "body": case "head": return "Body";
   case "child": case "adult": return "Backstory";
   case "skill": return "Skills";
   case "trait": return "Traits";
   case "hediff": return "Health";
   case "weapon": return "Weapons";
   case "apparel": return "Apparel";
   case "item": return "Items";
   case "work": return "Work";
   case "need": return "Needs";
   case "ability": return "Abilities";
   case "gene": case "xeno": return "Genes";
   default: return "Look";
  }
 }

 /// <summary>Gives the names of the parts some operation of which failed.</summary>
 internal static IEnumerable<string> Run(Pawn pawn, IEnumerable<string[]> ops) {
  var failed = new SortedSet<string>(StringComparer.Ordinal);
  foreach (var op in ops) {
   try { Run(pawn, op); }
   catch (Exception e) { Log.Warning("[RimCoop] Draft of " + pawn.LabelShort + ": " + string.Join(" ", op) + ": " + e.GetBaseException().Message); failed.Add(Part(op[0])); }
  }
  pawn.Drawer?.renderer?.SetAllGraphicsDirty();
  pawn.Notify_DisabledWorkTypesChanged();
  pawn.skills?.Notify_SkillDisablesChanged();
  PortraitsCache.SetDirty(pawn);
  return failed;
 }

 static void Run(Pawn pawn, string[] a) {
  switch (a[0]) {
   case "name3": pawn.Name = new NameTriple(a[1], a[2], a[3]); break;
   case "name1": pawn.Name = new NameSingle(a[1]); break;
   case "bio": pawn.ageTracker.AgeBiologicalTicks = long.Parse(a[1], CultureInfo.InvariantCulture); break;
   case "chrono": pawn.ageTracker.AgeChronologicalTicks = long.Parse(a[1], CultureInfo.InvariantCulture); break;
   case "gender": pawn.gender = (Gender)Int(a[1]); break;
   case "body": pawn.story.bodyType = Def_<BodyTypeDef>(a[1]); break;
   case "head": pawn.story.headType = Def_<HeadTypeDef>(a[1]); break;
   case "hair": pawn.story.hairDef = Def_<HairDef>(a[1]); break;
   case "haircolor": pawn.story.HairColor = Colour(a[1]); break;
   case "skin": pawn.story.SkinColorBase = Colour(a[1]); break;
   case "skinover": pawn.story.skinColorOverride = a[1].Length == 0 ? (Color?)null : Colour(a[1]); break;
   case "fav": pawn.story.favoriteColor = Optional<ColorDef>(a[1]); break;
   case "child": pawn.story.Childhood = Optional<BackstoryDef>(a[1]); break;
   case "adult": pawn.story.Adulthood = Optional<BackstoryDef>(a[1]); break;
   case "beard": pawn.style.beardDef = Def_<BeardDef>(a[1]); break;
   case "facetattoo": pawn.style.FaceTattoo = Def_<TattooDef>(a[1]); break;
   case "bodytattoo": pawn.style.BodyTattoo = Def_<TattooDef>(a[1]); break;
   // skill, level, passion, experience, experience today; an empty value was not edited
   case "skill": {
    var skill = pawn.skills.GetSkill(Def_<SkillDef>(a[1]));
    if (a[2].Length > 0) skill.levelInt = Int(a[2]);
    if (a[3].Length > 0) skill.passion = (Passion)Int(a[3]);
    if (a[4].Length > 0) { skill.xpSinceLastLevel = Float(a[4]); skill.xpSinceMidnight = Float(a[5]); }
    break;
   }
   case "trait-": {
    var trait = pawn.story.traits.allTraits.FirstOrDefault(t => t.def.defName == a[1]);
    if (trait != null) pawn.story.traits.RemoveTrait(trait);
    break;
   }
   case "trait+": {
    var def = Def_<TraitDef>(a[1]);
    if (!pawn.story.traits.HasTrait(def)) pawn.story.traits.GainTrait(new Trait(def, Int(a[2]), true));
    break;
   }
   case "hediff-": { var found = Hediff_(pawn, a[1], Int(a[2])); if (found != null) pawn.health.RemoveHediff(found); break; }
   // existing one to change (1) or a new one (0), def, body part, level, severity, permanent, ticks to disappear
   case "hediff+": {
    int index = Int(a[3]);
    var part = index < 0 ? null : pawn.RaceProps.body.AllParts[index];
    var hediff = a[1] == "1" ? Hediff_(pawn, a[2], index) : null;
    bool fresh = hediff == null;
    hediff ??= HediffMaker.MakeHediff(Def_<HediffDef>(a[2]), pawn, part);
    if (a[4].Length > 0 && hediff is Hediff_Level level) level.level = Int(a[4]);
    hediff.Severity = Float(a[5]);
    var permanent = hediff.TryGetComp<HediffComp_GetsPermanent>();
    if (permanent != null && a[6].Length > 0) permanent.IsPermanent = a[6] == "1";
    var timed = hediff.TryGetComp<HediffComp_Disappears>();
    if (timed != null && a[7].Length > 0) timed.ticksToDisappear = Int(a[7]);
    if (fresh) pawn.health.AddHediff(hediff, part);
    break;
   }
   // def, stuff, quality, count; a new one also hit points, color, style
   case "weapon-": { if (Match(pawn.equipment.AllEquipmentListForReading, a) is ThingWithComps w) pawn.equipment.DestroyEquipment(w); break; }
   case "apparel-": { if (Match(pawn.apparel.WornApparel, a) is Apparel worn) { pawn.apparel.Remove(worn); worn.Destroy(); } break; }
   case "item-": { if (Match(pawn.inventory.innerContainer, a) is Thing item) { pawn.inventory.innerContainer.Remove(item); item.Destroy(); } break; }
   case "weapon+": {
    var made = (ThingWithComps)Make(a);
    if (made.def.equipmentType == EquipmentType.Primary && pawn.equipment.Primary is ThingWithComps primary) pawn.equipment.DestroyEquipment(primary);
    pawn.equipment.AddEquipment(made); break;
   }
   case "apparel+": pawn.apparel.Wear((Apparel)Make(a), false); break;
   case "item+": pawn.inventory.innerContainer.TryAdd(Make(a)); break;
   case "work": { var work = Def_<WorkTypeDef>(a[1]); if (!pawn.WorkTypeIsDisabled(work)) pawn.workSettings.SetPriority(work, Int(a[2])); break; }
   case "need": { var need = pawn.needs.TryGetNeed(Def_<NeedDef>(a[1])); if (need != null) need.CurLevel = Float(a[2]); break; }
   case "ability-": pawn.abilities.RemoveAbility(Def_<AbilityDef>(a[1])); break;
   case "ability+": pawn.abilities.GainAbility(Def_<AbilityDef>(a[1])); break;
   case "gene-": {
    var gene = (a[1] == "1" ? pawn.genes.Xenogenes : pawn.genes.Endogenes).FirstOrDefault(g => g.def.defName == a[2]);
    if (gene != null) pawn.genes.RemoveGene(gene);
    break;
   }
   case "gene+": pawn.genes.AddGene(Def_<GeneDef>(a[2]), a[1] == "1"); break;
   case "xeno":
    pawn.genes.SetXenotypeDirect(Def_<XenotypeDef>(a[1]));
    pawn.genes.xenotypeName = a[2].Length == 0 ? null : a[2];
    pawn.genes.iconDef = Optional<XenotypeIconDef>(a[3]);
    break;
   default: throw new InvalidOperationException("unknown operation");
  }
 }

 static Hediff? Hediff_(Pawn pawn, string def, int index) => pawn.health.hediffSet.hediffs.FirstOrDefault(h => h.def.defName == def && (h.Part?.Index ?? -1) == index);

 static Thing? Match(IEnumerable<Thing> things, string[] a) => things.Where(t => t.def.defName == a[1] && (t.Stuff?.defName ?? "") == a[2])
  .OrderByDescending(t => t.TryGetQuality(out var q) && ((int)q).ToString(CultureInfo.InvariantCulture) == a[3])
  .ThenByDescending(t => t.stackCount.ToString(CultureInfo.InvariantCulture) == a[4]).ThenBy(t => t.thingIDNumber).FirstOrDefault();

 static Thing Make(string[] a) {
  var thing = ThingMaker.MakeThing(Def_<ThingDef>(a[1]), Optional<ThingDef>(a[2]));
  if (a[3].Length > 0) thing.TryGetComp<CompQuality>()?.SetQuality((QualityCategory)Int(a[3]), ArtGenerationContext.Colony);
  thing.stackCount = Int(a[4]);
  if (thing.def.useHitPoints) thing.HitPoints = Int(a[5]);
  if (a[6].Length > 0) thing.TryGetComp<CompColorable>()?.SetColor(Colour(a[6]));
  thing.StyleDef = Optional<ThingStyleDef>(a[7]);
  return thing;
 }

 /// <summary>Everything the operations can touch, printed: equal on two computers when they ran them alike.</summary>
 internal static string Print(Pawn p) {
  var s = new StringBuilder();
  void Add(params object?[] values) { foreach (var v in values) s.Append(Convert.ToString(v, CultureInfo.InvariantCulture)).Append('|'); s.Append('\n'); }
  Add(p.Name?.ToStringFull, p.gender, p.ageTracker.AgeBiologicalTicks, p.ageTracker.AgeChronologicalTicks);
  if (p.story != null) Add(p.story.bodyType?.defName, p.story.headType?.defName, p.story.hairDef?.defName, Pack(p.story.HairColor), Pack(p.story.SkinColorBase), p.story.favoriteColor?.defName, p.story.Childhood?.defName, p.story.Adulthood?.defName);
  if (p.style != null) Add(p.style.beardDef?.defName, p.style.FaceTattoo?.defName, p.style.BodyTattoo?.defName);
  if (p.story?.traits != null) foreach (var t in p.story.traits.allTraits) Add(t.def.defName, t.Degree);
  if (p.skills != null) foreach (var k in p.skills.skills) Add(k.def.defName, k.levelInt, k.passion, F(k.xpSinceLastLevel));
  if (p.health != null) foreach (var h in p.health.hediffSet.hediffs) Add(h.def.defName, h.Part?.Index, F(h.Severity), h.loadID);
  foreach (var t in (p.equipment?.AllEquipmentListForReading.Cast<Thing>() ?? Enumerable.Empty<Thing>())
    .Concat(p.apparel?.WornApparel.Cast<Thing>() ?? Enumerable.Empty<Thing>()).Concat(p.inventory?.innerContainer ?? Enumerable.Empty<Thing>()))
   Add(t.def.defName, t.Stuff?.defName, t.thingIDNumber, t.stackCount, t.HitPoints);
  if (p.workSettings != null && p.workSettings.EverWork) foreach (var w in DefDatabase<WorkTypeDef>.AllDefsListForReading) Add(w.defName, p.workSettings.GetPriority(w));
  if (p.needs != null) foreach (var n in p.needs.AllNeeds) Add(n.def.defName, F(n.CurLevel));
  if (p.abilities != null) foreach (var x in p.abilities.abilities) Add(x.def.defName);
  if (p.genes != null) foreach (var g in p.genes.GenesListForReading) Add(g.def.defName);
  return s.ToString();
 }
}
}
