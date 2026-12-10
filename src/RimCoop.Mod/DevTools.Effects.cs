using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>A row of the effects and minds pages that is not a game def: an explosion kind, a gas, a lightning strike, an ideoligion.</summary>
internal sealed class DevEntry : Def {
 internal string Kind = "";
 /// <summary>Second line of the row instead of the def name; null: show the def name.</summary>
 internal string? Note;
 /// <summary>One of the game's own actions, with the spot of the window it is listed in.</summary>
 internal bool Game;
 internal string Spot = "";
 /// <summary>A limitation of the game's action the player should know before using it.</summary>
 internal string? Warning;
}

internal static partial class DevTools {
 internal const int MaxEffectRadius = 30;
 static readonly string[] ExplosionNames = { "Bomb", "Flame", "EMP", "Smoke", "Stun", "Extinguish", "Frostbite", "Burn" };
 static List<DevEntry>? effects, mentalStates, inspirations;
 static List<DevEntry>? ideos;
 static int ideoCount = -1;

 static DevEntry Entry(string kind, string name, string? label) => new DevEntry { Kind = kind, defName = name, label = string.IsNullOrWhiteSpace(label) ? name : label };

 internal static List<DevEntry> Effects => effects ??= ExplosionNames
  .Select(DefDatabase<DamageDef>.GetNamedSilentFail).OfType<DamageDef>().Select(d => Entry("explosion", d.defName, CoopUi.T("Dev.Explosion", d.label ?? d.defName)))
  .Concat(Enum.GetValues(typeof(GasType)).Cast<GasType>().Select(g => Entry("gas", g.ToString(), CoopUi.T("Dev.Gas." + g))))
  .Append(Entry("lightning", "Lightning", CoopUi.T("Dev.Lightning"))).ToList();

 internal static List<DevEntry> MentalStates => mentalStates ??= DefDatabase<MentalStateDef>.AllDefs.Where(d => !d.defName.StartsWith("Abstract", StringComparison.Ordinal))
  .OrderBy(d => d.label ?? d.defName).Select(d => Entry("mental", d.defName, d.LabelCap)).ToList();

 internal static List<DevEntry> Inspirations => inspirations ??= DefDatabase<InspirationDef>.AllDefs
  .OrderBy(d => d.label ?? d.defName).Select(d => Entry("inspire", d.defName, d.LabelCap)).ToList();

 /// <summary>The ideoligions of the game, rebuilt when one is added or removed (the list object stays the same otherwise).</summary>
 internal static List<DevEntry> Ideos {
  get {
   var all = ModsConfig.IdeologyActive && Current.Game != null ? Find.IdeoManager.IdeosListForReading : null;
   int count = all?.Count ?? 0;
   if (ideos == null || count != ideoCount) {
    ideoCount = count;
    ideos = all == null ? new List<DevEntry>() : all.Select(i => Entry("ideo", i.id.ToString(), i.name)).ToList();
   }
   return ideos;
  }
 }

 internal static void Effect(string kind, string name, IntVec3 cell, Map map, int radius) =>
  Send("effect", map, kind + "|" + name + "|" + cell.x + "|" + cell.z + "|" + radius);

 internal static void Mind(string kind, string name, Pawn pawn) => Send("mind", pawn.MapHeld, kind + "|" + name, target: pawn.thingIDNumber);

 static string? ApplyEffect(Intent c) {
  var p = c.Option.Split('|');
  var map = MapOf(c);
  if (p.Length != 5 || map == null || !TryCell(p[2], p[3], map, out var cell) || !int.TryParse(p[4], out int radius)) return CoopUi.T("Dev.Error.Command");
  radius = Math.Max(1, Math.Min(radius, MaxEffectRadius));
  switch (p[0]) {
   case "explosion":
    var damage = ExplosionNames.Contains(p[1]) ? DefDatabase<DamageDef>.GetNamedSilentFail(p[1]) : null;
    if (damage == null) return CoopUi.T("Dev.Error.Explosion");
    // Effects such as Frostbite have no default blast damage or sound. Use the same one-point
    // fallback as GenExplosion, and let silent effects run without trying to play a null sound.
    int amount = damage.defaultDamage < 0 ? 1 : damage.defaultDamage;
    GenExplosion.DoExplosion(cell, map, radius, damage, null, damAmount: amount,
     armorPenetration: damage.defaultArmorPenetration, doSoundEffects: damage.soundExplosion != null);
    Tell(c, "Dev.EffectDone", damage.LabelCap);
    return null;
   case "lightning":
    map.weatherManager.eventHandler.AddEvent(new WeatherEvent_LightningStrike(map, cell));
    Tell(c, "Dev.EffectDone", CoopUi.T("Dev.Lightning"));
    return null;
   case "gas":
    if (!Enum.TryParse(p[1], out GasType gas) || !Enum.IsDefined(typeof(GasType), gas)) return CoopUi.T("Dev.Error.Gas");
    foreach (var position in GenRadial.RadialCellsAround(cell, radius, useCenter: true))
     if (position.InBounds(map)) GasUtility.AddGas(position, map, gas, 255);
    Tell(c, "Dev.EffectDone", CoopUi.T("Dev.Gas." + gas));
    return null;
  }
  return CoopUi.T("Dev.Error.Effect");
 }

 static string? ApplyMind(Intent c) {
  if (!(EditAddress.FindThing(c.Target) is Pawn pawn) || pawn.Dead) return CoopUi.T("Dev.NeedLivingPawn");
  var p = c.Option.Split('|');
  if (p.Length != 2) return CoopUi.T("Dev.Error.Command");
  switch (p[0]) {
   case "mental":
    var state = MentalStates.Any(e => e.defName == p[1]) ? DefDatabase<MentalStateDef>.GetNamedSilentFail(p[1]) : null;
    if (state == null || pawn.mindState?.mentalStateHandler == null) return CoopUi.T("Dev.Error.MentalState");
    if (!pawn.mindState.mentalStateHandler.TryStartMentalState(state, null, true, true)) return CoopUi.T("Dev.MindRefused");
    Tell(c, "Dev.MindDone", state.LabelCap, pawn.LabelCap);
    return null;
   case "inspire":
    var inspiration = Inspirations.Any(e => e.defName == p[1]) ? DefDatabase<InspirationDef>.GetNamedSilentFail(p[1]) : null;
    if (inspiration == null || pawn.mindState?.inspirationHandler == null) return CoopUi.T("Dev.Error.Inspiration");
    if (!pawn.mindState.inspirationHandler.TryStartInspiration(inspiration, "Dev")) return CoopUi.T("Dev.MindRefused");
    Tell(c, "Dev.MindDone", inspiration.LabelCap, pawn.LabelCap);
    return null;
   case "ideo":
    if (!ModsConfig.IdeologyActive || pawn.ideo == null || !int.TryParse(p[1], out int id)) return CoopUi.T("Dev.MindRefused");
    var ideo = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id == id);
    if (ideo == null) return CoopUi.T("Dev.Error.Ideo");
    pawn.ideo.SetIdeo(ideo);
    Tell(c, "Dev.MindDone", ideo.name, pawn.LabelCap);
    return null;
  }
  return CoopUi.T("Dev.Error.Action");
 }
}
}
