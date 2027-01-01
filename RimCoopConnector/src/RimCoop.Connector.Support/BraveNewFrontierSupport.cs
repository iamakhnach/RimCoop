using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using UnityEngine;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// A Brave New Frontier: the decal window previews on the pawn's armour and keeps the choice on "Accept". Both wrote
/// only on the computer of the player. The preview stays local; the accepted choice is taken back and sent as
/// bnf.decals, and every computer writes it.
/// </summary>
internal static class BraveNewFrontierSupport {
 internal const string PackageId = "kp.bravenewfrontier";
 const string Kind = "bnf.decals";

 static readonly Type? util = AccessTools.TypeByName("BNF.Core.DecalSystem.DecalUtil");
 static readonly Type? profileSet = AccessTools.TypeByName("BNF.Core.DecalSystem.DecalProfileSet");
 static readonly Type? profile = AccessTools.TypeByName("BNF.Core.DecalSystem.DecalProfile");
 static readonly Type? dialog = AccessTools.TypeByName("BNF.Core.DecalSystem.DialogEditDecals");
 static readonly MethodInfo? read = util == null ? null : AccessTools.DeclaredMethod(util, "ReadProfileSetFrom");
 static readonly MethodInfo? write = util == null ? null : AccessTools.DeclaredMethod(util, "WriteProfileSetTo");
 internal static readonly MethodInfo? End = util == null ? null : AccessTools.DeclaredMethod(util, "EndLiveEdit");
 static readonly FieldInfo? helmet = profileSet == null ? null : AccessTools.Field(profileSet, "Helmet");
 static readonly FieldInfo? armor = profileSet == null ? null : AccessTools.Field(profileSet, "Armor");
 static readonly FieldInfo? active = profile == null ? null : AccessTools.Field(profile, "Active");
 static readonly FieldInfo? path = profile == null ? null : AccessTools.Field(profile, "SymbolPath");
 static readonly FieldInfo? color = profile == null ? null : AccessTools.Field(profile, "SymbolColor");

 internal static bool Available => read != null && write != null && End != null && dialog != null
  && helmet != null && armor != null && active != null && path != null && color != null;

 internal static void Register() {
  if (!Available) { Log.Warning("[RimCoop] A Brave New Frontier has changed: its decal window is not synchronized."); return; }
  ModSupport.Register(Kind, Apply);
  ModWindowWatch.LeaveAlone(dialog!);
 }

 /// <summary>The window is closed with "Accept": the pawn gets the old look back here and the new one by command.</summary>
 internal static void Accept(Pawn pawn, object original) {
  var chosen = read!.Invoke(null, new object[] { pawn });
  write!.Invoke(null, new object[] { pawn, original });
  var fields = new List<string> { pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) };
  foreach (var slot in new[] { helmet!, armor! }) {
   var p = slot.GetValue(chosen);
   var c = (Color)color!.GetValue(p);
   fields.Add(active!.GetValue(p) is true ? "1" : "0");
   fields.Add((string?)path!.GetValue(p) ?? "");
   fields.AddRange(new[] { c.r, c.g, c.b, c.a }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
  }
  ModSupport.Submit(Kind, pawn.MapHeld, string.Join("\n", fields));
 }

 static string? Apply(Intent command) {
  var p = command.Option.Split('\n');
  if (p.Length != 13 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) return "Invalid command";
  var pawn = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(x => x.thingIDNumber == id);
  if (pawn == null) return "That pawn is no longer there";
  var set = Activator.CreateInstance(profileSet!);
  int next = 1;
  foreach (var slot in new[] { helmet!, armor! }) {
   var value = Activator.CreateInstance(profile!);
   active!.SetValue(value, p[next++] == "1");
   path!.SetValue(value, p[next++]);
   var c = new float[4];
   for (int i = 0; i < 4; i++) if (!float.TryParse(p[next++], NumberStyles.Float, CultureInfo.InvariantCulture, out c[i])) return "Invalid command";
   color!.SetValue(value, new Color(c[0], c[1], c[2], c[3]));
   slot.SetValue(set, value);
  }
  write!.Invoke(null, new object[] { pawn, set! });
  pawn.Drawer?.renderer?.SetAllGraphicsDirty();
  return null;
 }
}

[ForMod(BraveNewFrontierSupport.PackageId)]
[HarmonyPatch]
static class BraveNewFrontierDecalPatch {
 static bool Prepare() => BraveNewFrontierSupport.Available;
 static MethodBase TargetMethod() => BraveNewFrontierSupport.End!;
 static void Prefix(Pawn __0, bool __1, object __2) {
  if (__1 && __0 != null && MpApi.MpBridge.Capturing) BraveNewFrontierSupport.Accept(__0, __2);
 }
}
}
