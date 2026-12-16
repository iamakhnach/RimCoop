using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Puts what a player changed in a draft onto the real pawn, on the host, while the game is paused. The
/// parameters of the editor's pawn text that differ say what changed; lists (traits, hediffs, apparel…)
/// change entry by entry, so that a wound or an item the pawn got meanwhile stays. Gives back the names of
/// the parts it cannot carry over (faction, title, thoughts…).
/// </summary>
static class CharacterEditorApply {
 internal static IEnumerable<string> Run(Pawn real, Pawn copy, PawnPatch patch) {
  var before = PawnPatch.Parameters(patch.Before); var after = PawnPatch.Parameters(patch.After);
  var changed = new HashSet<int>(PawnPatch.Changed(patch.Before, patch.After));
  var skipped = new SortedSet<string>(StringComparer.Ordinal);
  var done = new HashSet<int>();
  bool Has(params int[] indices) { var any = indices.Any(changed.Contains); if (any) done.UnionWith(indices); return any; }
  string Old(int i) => PawnPatch.Parameter(before, i);
  string New(int i) => PawnPatch.Parameter(after, i);
  void Each(string part, string entry, Action change) {
   try { change(); }
   catch (Exception e) { Log.Warning("[RimCoop] Draft of " + patch.Label + ": " + part + " " + entry + ": " + e.GetBaseException().Message); skipped.Add(part); }
  }

  var story = real.story; var style = real.style;
  if (Has(3)) Each("Name", "", () => real.Name = copy.Name);
  if (Has(4)) Each("Age", "", () => real.ageTracker.AgeBiologicalTicks = long.Parse(New(4), CultureInfo.InvariantCulture));
  if (Has(5)) Each("Age", "", () => real.ageTracker.AgeChronologicalTicks = long.Parse(New(5), CultureInfo.InvariantCulture));
  if (Has(6)) Each("Body", "", () => real.gender = copy.gender);
  if (story != null) {
   if (Has(7)) Each("Body", "", () => story.bodyType = copy.story.bodyType);
   if (Has(47)) Each("Body", "", () => story.headType = copy.story.headType);
   if (Has(12)) Each("Look", "", () => story.hairDef = copy.story.hairDef);
   if (Has(14, 15)) Each("Look", "", () => story.HairColor = copy.story.HairColor);
   if (Has(16, 17, 18)) Each("Look", "", () => { story.skinColorOverride = copy.story.skinColorOverride; story.SkinColorBase = copy.story.SkinColorBase; });
   if (Has(41, 56)) Each("Look", "", () => story.favoriteColor = copy.story.favoriteColor);
   if (Has(23)) Each("Backstory", "", () => story.Childhood = copy.story.Childhood);
   if (Has(24)) Each("Backstory", "", () => story.Adulthood = copy.story.Adulthood);
  }
  if (style != null) {
   if (Has(35)) Each("Look", "", () => style.beardDef = copy.style.beardDef);
   if (Has(36)) Each("Look", "", () => style.FaceTattoo = copy.style.FaceTattoo);
   if (Has(37)) Each("Look", "", () => style.BodyTattoo = copy.style.BodyTattoo);
  }

  // skill|level|passion|xp|xp today
  if (Has(20) && real.skills != null) {
   var d = PawnPatch.Diff(Old(20), New(20), f => f[0]);
   foreach (var entry in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Skills", entry, () => {
    var def = DefDatabase<SkillDef>.GetNamed(PawnPatch.Fields(entry)[0]);
    var from = copy.skills.GetSkill(def); var to = real.skills.GetSkill(def);
    var old = PawnPatch.Entries(Old(20)).Select(PawnPatch.Fields).FirstOrDefault(f => f[0] == def.defName);
    var now = PawnPatch.Fields(entry);
    // Experience the pawn gained meanwhile stays unless level or experience was edited.
    if (old == null || old[1] != now[1]) to.levelInt = from.levelInt;
    if (old == null || old[2] != now[2]) to.passion = from.passion;
    if (old == null || old[1] != now[1] || old[3] != now[3]) { to.xpSinceLastLevel = from.xpSinceLastLevel; to.xpSinceMidnight = from.xpSinceMidnight; }
   });
  }

  // trait|degree
  if (Has(21) && story?.traits != null) {
   var d = PawnPatch.Diff(Old(21), New(21), f => f[0]);
   void Remove(string entry) => Each("Traits", entry, () => {
    var trait = story.traits.allTraits.FirstOrDefault(t => t.def.defName == PawnPatch.Fields(entry)[0]);
    if (trait != null) story.traits.RemoveTrait(trait);
   });
   void Add(string entry) => Each("Traits", entry, () => {
    var f = PawnPatch.Fields(entry);
    var def = DefDatabase<TraitDef>.GetNamed(f[0]);
    if (!story.traits.HasTrait(def)) story.traits.GainTrait(new Trait(def, int.Parse(f[1], CultureInfo.InvariantCulture), true));
   });
   foreach (var e in d.Removed) Remove(e);
   foreach (var (from, to) in d.Altered) { Remove(from); Add(to); }
   foreach (var e in d.Added) Add(e);
  }

  // def|severity|body part|part index|permanent|level|pain|duration|other pawn
  if (Has(22) && real.health != null) {
   string Key(string[] f) => f[0] + "|" + (f.Length > 3 ? f[2] + "|" + f[3] : "");
   var d = PawnPatch.Diff(Old(22), New(22), Key);
   Hediff? Find_(List<Hediff> list, string[] f) => list.FirstOrDefault(h => h.def.defName == f[0]
    && (h.Part?.def.defName ?? "") == f[2] && (h.Part == null || h.Part.Index.ToString(CultureInfo.InvariantCulture) == f[3]));
   foreach (var entry in d.Removed) Each("Health", entry, () => {
    var hediff = Find_(real.health.hediffSet.hediffs, PawnPatch.Fields(entry));
    if (hediff != null) real.health.RemoveHediff(hediff);
   });
   foreach (var entry in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Health", entry, () => {
    var f = PawnPatch.Fields(entry);
    var source = Find_(copy.health.hediffSet.hediffs, f) ?? throw new InvalidOperationException("not in the draft");
    var part = source.Part == null ? null : real.RaceProps.body.AllParts[source.Part.Index];
    var hediff = d.Added.Contains(entry) ? null : Find_(real.health.hediffSet.hediffs, f);
    bool fresh = hediff == null;
    hediff ??= HediffMaker.MakeHediff(source.def, real, part);
    if (source is Hediff_Level level && hediff is Hediff_Level target) target.level = level.level;
    hediff.Severity = source.Severity;
    var comp = hediff.TryGetComp<HediffComp_GetsPermanent>();
    var sourceComp = source.TryGetComp<HediffComp_GetsPermanent>();
    if (comp != null && sourceComp != null) comp.IsPermanent = sourceComp.IsPermanent;
    var timed = hediff.TryGetComp<HediffComp_Disappears>();
    var sourceTimed = source.TryGetComp<HediffComp_Disappears>();
    if (timed != null && sourceTimed != null) timed.ticksToDisappear = sourceTimed.ticksToDisappear;
    if (fresh) real.health.AddHediff(hediff, part);
   });
  }

  // thing|stuff|color|quality|count|hit points|style
  void Things(int index, string part, Func<IEnumerable<Thing>> held, Func<IEnumerable<Thing>> drafted, Action<Thing> remove, Action<Thing> add) {
   if (!Has(index)) return;
   // Hit points alone are no change: a different count, color or quality is an entry out and an entry in.
   var d = PawnPatch.Diff(Old(index), New(index), f => string.Join("|", f.Where((_, i) => i != 5)));
   foreach (var entry in d.Removed) Each(part, entry, () => {
    var thing = Match(held(), PawnPatch.Fields(entry)).FirstOrDefault();
    if (thing != null) remove(thing);
   });
   var used = new HashSet<Thing>();
   foreach (var entry in d.Added) Each(part, entry, () => {
    var source = Match(drafted(), PawnPatch.Fields(entry)).FirstOrDefault(t => !used.Contains(t)) ?? throw new InvalidOperationException("not in the draft");
    used.Add(source);
    add(CopyThing(source));
   });
  }
  if (real.equipment != null) Things(26, "Weapons", () => real.equipment.AllEquipmentListForReading, () => copy.equipment.AllEquipmentListForReading,
   t => real.equipment.DestroyEquipment((ThingWithComps)t), t => {
    if (real.equipment.Primary is ThingWithComps held_ && t.def.equipmentType == EquipmentType.Primary) real.equipment.DestroyEquipment(held_);
    real.equipment.AddEquipment((ThingWithComps)t);
   });
  if (real.apparel != null) Things(27, "Apparel", () => real.apparel.WornApparel, () => copy.apparel.WornApparel,
   t => { real.apparel.Remove((Apparel)t); t.Destroy(); }, t => real.apparel.Wear((Apparel)t, false));
  if (real.inventory != null) Things(28, "Items", () => real.inventory.innerContainer, () => copy.inventory.innerContainer,
   t => { real.inventory.innerContainer.Remove(t); t.Destroy(); }, t => real.inventory.innerContainer.TryAdd(t));

  // work type|priority, taken from the copy
  if (Has(25) && real.workSettings != null) {
   var d = PawnPatch.Diff(Old(25), New(25), f => f[0]);
   foreach (var entry in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Work", entry, () => {
    var def = DefDatabase<WorkTypeDef>.GetNamed(PawnPatch.Fields(entry)[0]);
    if (!real.WorkTypeIsDisabled(def)) real.workSettings.SetPriority(def, copy.workSettings.GetPriority(def));
   });
  }
  // need|level
  if (Has(30) && real.needs != null) {
   var d = PawnPatch.Diff(Old(30), New(30), f => f[0]);
   foreach (var entry in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Needs", entry, () => {
    var def = DefDatabase<NeedDef>.GetNamed(PawnPatch.Fields(entry)[0]);
    var from = copy.needs.TryGetNeed(def); var to = real.needs.TryGetNeed(def);
    if (from != null && to != null) to.CurLevel = from.CurLevel;
   });
  }
  if (Has(40) && real.abilities != null) {
   var d = PawnPatch.Diff(Old(40), New(40), f => f[0]);
   foreach (var name in d.Removed) Each("Abilities", name, () => real.abilities.RemoveAbility(DefDatabase<AbilityDef>.GetNamed(name)));
   foreach (var name in d.Added) Each("Abilities", name, () => real.abilities.GainAbility(DefDatabase<AbilityDef>.GetNamed(name)));
  }
  if (real.genes != null) {
   foreach (var (index, xeno) in new[] { (50, false), (51, true) }) {
    if (!Has(index)) continue;
    var d = PawnPatch.Diff(Old(index), New(index), f => f[0]);
    foreach (var name in d.Removed) Each("Genes", name, () => {
     var gene = (xeno ? real.genes.Xenogenes : real.genes.Endogenes).FirstOrDefault(g => g.def.defName == name);
     if (gene != null) real.genes.RemoveGene(gene);
    });
    foreach (var name in d.Added) Each("Genes", name, () => real.genes.AddGene(DefDatabase<GeneDef>.GetNamed(name), xeno));
   }
   if (Has(48, 49)) Each("Genes", "", () => {
    real.genes.SetXenotypeDirect(copy.genes.Xenotype);
    real.genes.xenotypeName = copy.genes.xenotypeName;
    real.genes.iconDef = copy.genes.iconDef;
   });
  }

  foreach (int i in changed.Where(i => !done.Contains(i))) skipped.Add(
   i == 2 || i == 1 ? "Faction" : i == 34 ? "Title"
   : i == 31 || i == 32 ? "Thoughts" : i == 29 ? "Records" : "Other");

  real.Drawer?.renderer?.SetAllGraphicsDirty();
  real.Notify_DisabledWorkTypesChanged();
  real.skills?.Notify_SkillDisablesChanged();
  PortraitsCache.SetDirty(real);
  return skipped;
 }

 static IEnumerable<Thing> Match(IEnumerable<Thing> things, string[] f) => things.Where(t => t.def.defName == f[0]
   && (f.Length < 2 || (t.Stuff?.defName ?? "") == f[1]))
  .OrderByDescending(t => f.Length > 3 && t.TryGetQuality(out var q) && ((int)q).ToString(CultureInfo.InvariantCulture) == f[3])
  .ThenByDescending(t => f.Length > 4 && t.stackCount.ToString(CultureInfo.InvariantCulture) == f[4]).ToList();

 static Thing CopyThing(Thing source) {
  var thing = ThingMaker.MakeThing(source.def, source.Stuff);
  thing.stackCount = source.stackCount;
  if (source.TryGetQuality(out var quality)) thing.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Colony);
  var color = source.TryGetComp<CompColorable>();
  if (color != null && color.Active) thing.TryGetComp<CompColorable>()?.SetColor(color.Color);
  thing.StyleDef = source.StyleDef;
  if (thing.def.useHitPoints) thing.HitPoints = source.HitPoints;
  return thing;
 }
}
}
