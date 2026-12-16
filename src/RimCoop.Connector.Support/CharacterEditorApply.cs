using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Turns what a player changed in a draft into operations on the real pawn (DraftOps), on the host. The
/// parameters of the editor's pawn text that differ say what changed; lists (traits, hediffs, apparel…)
/// change entry by entry, so that a wound or an item the pawn got meanwhile stays. The values are read from
/// a copy built from the player's draft. Parts it cannot carry over (faction, title, thoughts…) are named.
/// </summary>
static class CharacterEditorApply {
 internal static (List<string[]> Ops, SortedSet<string> Skipped) Plan(Pawn real, Pawn copy, PawnPatch patch) {
  var before = PawnPatch.Parameters(patch.Before); var after = PawnPatch.Parameters(patch.After);
  var changed = new HashSet<int>(PawnPatch.Changed(patch.Before, patch.After));
  var ops = new List<string[]>();
  var skipped = new SortedSet<string>(StringComparer.Ordinal);
  var done = new HashSet<int>();
  bool Has(params int[] indices) { var any = indices.Any(changed.Contains); if (any) done.UnionWith(indices); return any; }
  string Old(int i) => PawnPatch.Parameter(before, i);
  string New(int i) => PawnPatch.Parameter(after, i);
  void Op(params string[] op) => ops.Add(op);
  static string I(int i) => i.ToString(CultureInfo.InvariantCulture);
  static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
  void Each(string part, string entry, Action change) {
   try { change(); }
   catch (Exception e) { Log.Warning("[RimCoop] Draft of " + patch.Label + ": " + part + " " + entry + ": " + e.GetBaseException().Message); skipped.Add(part); }
  }

  var story = real.story != null ? copy.story : null; var style = real.style != null ? copy.style : null;
  if (Has(3)) Each("Name", "", () => {
   if (copy.Name is NameTriple t) Op("name3", t.First, t.Nick, t.Last);
   else if (copy.Name is NameSingle s) Op("name1", s.Name);
  });
  if (Has(4)) Op("bio", New(4));
  if (Has(5)) Op("chrono", New(5));
  if (Has(6)) Op("gender", I((int)copy.gender));
  if (story != null) {
   if (Has(7)) Each("Body", "", () => Op("body", story.bodyType.defName));
   if (Has(47)) Each("Body", "", () => Op("head", story.headType.defName));
   if (Has(12)) Each("Look", "", () => Op("hair", story.hairDef.defName));
   if (Has(14, 15)) Op("haircolor", DraftOpsRunner.Pack(story.HairColor));
   if (Has(16, 17, 18)) { Op("skin", DraftOpsRunner.Pack(story.SkinColorBase)); Op("skinover", story.skinColorOverride is UnityEngine.Color c ? DraftOpsRunner.Pack(c) : ""); }
   if (Has(41, 56)) Op("fav", story.favoriteColor?.defName ?? "");
   if (Has(23)) Op("child", story.Childhood?.defName ?? "");
   if (Has(24)) Op("adult", story.Adulthood?.defName ?? "");
  }
  if (style != null) {
   if (Has(35)) Each("Look", "", () => Op("beard", style.beardDef.defName));
   if (Has(36)) Each("Look", "", () => Op("facetattoo", style.FaceTattoo.defName));
   if (Has(37)) Each("Look", "", () => Op("bodytattoo", style.BodyTattoo.defName));
  }

  // skill|level|passion|xp|xp today. Experience the pawn gained meanwhile stays unless level or experience was edited.
  if (Has(20) && real.skills != null) {
   var d = PawnPatch.Diff(Old(20), New(20), f => f[0]);
   foreach (var entry in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Skills", entry, () => {
    var now = PawnPatch.Fields(entry);
    var from = copy.skills.GetSkill(DefDatabase<SkillDef>.GetNamed(now[0]));
    var old = PawnPatch.Entries(Old(20)).Select(PawnPatch.Fields).FirstOrDefault(f => f[0] == now[0]);
    bool level = old == null || old[1] != now[1], passion = old == null || old[2] != now[2], xp = old == null || level || old[3] != now[3];
    Op("skill", now[0], level ? I(from.levelInt) : "", passion ? I((int)from.passion) : "", xp ? F(from.xpSinceLastLevel) : "", xp ? F(from.xpSinceMidnight) : "");
   });
  }

  // trait|degree
  if (Has(21) && real.story?.traits != null) {
   var d = PawnPatch.Diff(Old(21), New(21), f => f[0]);
   foreach (var e in d.Removed.Concat(d.Altered.Select(a => a.From))) Op("trait-", PawnPatch.Fields(e)[0]);
   foreach (var e in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Traits", e, () => { var f = PawnPatch.Fields(e); Op("trait+", f[0], f[1]); });
  }

  // def|severity|body part|part index|permanent|level|pain|duration|other pawn
  if (Has(22) && real.health != null) {
   string Key(string[] f) => f[0] + "|" + (f.Length > 3 ? f[2] + "|" + f[3] : "");
   var d = PawnPatch.Diff(Old(22), New(22), Key);
   Hediff Source(string[] f) => copy.health.hediffSet.hediffs.FirstOrDefault(h => h.def.defName == f[0]
     && (h.Part?.def.defName ?? "") == f[2] && (h.Part == null || I(h.Part.Index) == f[3]))
    ?? throw new InvalidOperationException("not in the draft");
   foreach (var e in d.Removed) Each("Health", e, () => {
    var f = PawnPatch.Fields(e);
    Op("hediff-", f[0], f[2].Length == 0 ? "-1" : f[3]);
   });
   foreach (var e in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Health", e, () => {
    var source = Source(PawnPatch.Fields(e));
    var permanent = source.TryGetComp<HediffComp_GetsPermanent>();
    var timed = source.TryGetComp<HediffComp_Disappears>();
    Op("hediff+", d.Added.Contains(e) ? "0" : "1", source.def.defName, I(source.Part?.Index ?? -1), source is Hediff_Level level ? I(level.level) : "",
     F(source.Severity), permanent == null ? "" : permanent.IsPermanent ? "1" : "0", timed == null ? "" : I(timed.ticksToDisappear));
   });
  }

  // thing|stuff|color|quality|count|hit points|style
  void Things(int index, string part, string op, Func<IEnumerable<Thing>> drafted) {
   if (!Has(index)) return;
   // Hit points alone are no change: a different count, color or quality is an entry out and an entry in.
   var d = PawnPatch.Diff(Old(index), New(index), f => string.Join("|", f.Where((_, i) => i != 5)));
   string Quality(Thing? t, string[] f) => t != null ? t.TryGetQuality(out var q) ? I((int)q) : "" : f.Length > 3 ? f[3] : "";
   foreach (var e in d.Removed) Each(part, e, () => {
    var f = PawnPatch.Fields(e);
    Op(op + "-", f[0], f.Length > 1 ? f[1] : "", Quality(null, f), f.Length > 4 ? f[4] : "1");
   });
   var used = new HashSet<Thing>();
   foreach (var e in d.Added) Each(part, e, () => {
    var f = PawnPatch.Fields(e);
    var t = drafted().Where(x => x.def.defName == f[0] && (x.Stuff?.defName ?? "") == (f.Length > 1 ? f[1] : "") && !used.Contains(x))
      .OrderByDescending(x => f.Length > 4 && I(x.stackCount) == f[4]).FirstOrDefault() ?? throw new InvalidOperationException("not in the draft");
    used.Add(t);
    var color = t.TryGetComp<CompColorable>();
    Op(op + "+", t.def.defName, t.Stuff?.defName ?? "", Quality(t, f), I(t.stackCount), I(t.HitPoints),
     color != null && color.Active ? DraftOpsRunner.Pack(color.Color) : "", t.StyleDef?.defName ?? "");
   });
  }
  if (real.equipment != null) Things(26, "Weapons", "weapon", () => copy.equipment.AllEquipmentListForReading);
  if (real.apparel != null) Things(27, "Apparel", "apparel", () => copy.apparel.WornApparel);
  if (real.inventory != null) Things(28, "Items", "item", () => copy.inventory.innerContainer);

  // work type|priority, need|level: the values are taken from the copy
  if (Has(25) && real.workSettings != null) {
   var d = PawnPatch.Diff(Old(25), New(25), f => f[0]);
   foreach (var e in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Work", e, () => {
    var def = DefDatabase<WorkTypeDef>.GetNamed(PawnPatch.Fields(e)[0]);
    Op("work", def.defName, I(copy.workSettings.GetPriority(def)));
   });
  }
  if (Has(30) && real.needs != null) {
   var d = PawnPatch.Diff(Old(30), New(30), f => f[0]);
   foreach (var e in d.Added.Concat(d.Altered.Select(a => a.To))) Each("Needs", e, () => {
    var need = copy.needs.TryGetNeed(DefDatabase<NeedDef>.GetNamed(PawnPatch.Fields(e)[0]));
    if (need != null) Op("need", need.def.defName, F(need.CurLevel));
   });
  }
  if (Has(40) && real.abilities != null) {
   var d = PawnPatch.Diff(Old(40), New(40), f => f[0]);
   foreach (var name in d.Removed) Op("ability-", name);
   foreach (var name in d.Added) Op("ability+", name);
  }
  if (real.genes != null) {
   foreach (var (index, xeno) in new[] { (50, "0"), (51, "1") }) {
    if (!Has(index)) continue;
    var d = PawnPatch.Diff(Old(index), New(index), f => f[0]);
    foreach (var name in d.Removed) Op("gene-", xeno, name);
    foreach (var name in d.Added) Op("gene+", xeno, name);
   }
   if (Has(48, 49) && copy.genes != null) Each("Genes", "", () => Op("xeno", copy.genes.Xenotype.defName, copy.genes.xenotypeName ?? "", copy.genes.iconDef?.defName ?? ""));
  }

  foreach (int i in changed.Where(i => !done.Contains(i))) skipped.Add(
   i == 2 || i == 1 ? "Faction" : i == 34 ? "Title"
   : i == 31 || i == 32 ? "Thoughts" : i == 29 ? "Records" : "Other");
  return (ops, skipped);
 }
}
}
