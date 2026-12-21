using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using RimWorld;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Visual-only code (flecks, motes, effecters, footprints, ripples, lava/fish overlays) draws from
/// <see cref="Rand"/>. Those draws are not part of the simulation, and transient visual state
/// (active effecters, flecks) is not saved, so after a checkpoint load one peer may run visual
/// ticks the other does not. Wrapping such calls in a RandState push/pop removes their draws from
/// the shared stream, so the simulation stays aligned regardless of what is on screen.
/// </summary>
[HarmonyPatch]
static class VisualRandIsolation {
	static readonly string[] VisualTypes = {
		// RimWorld 1.6 namespaces: FleckMaker and MoteMaker are in RimWorld, SubEffecter_Sprayer in Verse.
		// Until 0.24.0 the wrong namespaces were listed here, nothing was found and these draws stayed in
		// the shared stream: a bullet hit in one player's view threw dust and text, the other player's game
		// did not, and the next Rand.Chance (blood from the wound, fire spread) came out differently.
		"RimWorld.FleckMaker", "Verse.FleckStatic", "RimWorld.MoteMaker", "Verse.FleckManager",
		"Verse.SubEffecter_Sprayer", "RimWorld.EffecterMaintainer",
		"RimWorld.PawnFootprintMaker", "Verse.PawnWaterRippleMaker",
		"Verse.LavaFXComponent", "Verse.FishShadowComponent",
		// Sound playback picks samples, pitch and volume with Rand, and whether a sound plays at all
		// depends on the camera, the map in view and the volume settings of each player.
		"Verse.Sound.SoundStarter", "Verse.Sound.SubSoundDef", "Verse.Sound.Sustainer",
		"Verse.Sound.SampleOneShot", "Verse.Sound.SampleSustainer",
		// Until 0.34.0 SubSustainer was missing: a sustained sound (the camp's ambient loop, started when the long event of
		// entering a new map finished) drew from the shared stream on the guest and not on the host (see docs/DESYNC-ANALYSIS.md).
		"Verse.Sound.SubSustainer"
	};

	// Single methods of gameplay types that are visual only and draw from Rand after (or depending on) a
	// camera check: their draws differed between a player watching and one looking elsewhere.
	static readonly (string type, string method)[] VisualMethods = {
		("RimWorld.Fire", "SpawnSmokeParticles"), // the smoke countdown is cosmetic and is not saved
		("RimWorld.CompFleckEmitterLongTerm", "EmissionTick"),   // checks ShouldSpawnMotesAt between its draws
		("Verse.SubEffecter_DrifterEmote", "MakeMote"),          // draws only when the cell is on screen
		("RimWorld.UndercaveMapComponent", "TriggerAmbientFX"),  // cave dust and rumble: camera zoom and view rect
		("RimWorld.UndercaveMapComponent", "ReadFxQueue"),       // spawns the effecters queued above
	};

	static IEnumerable<MethodBase> TargetMethods() {
		foreach (var (typeName, methodName) in VisualMethods) {
			var method = AccessTools.Method(AccessTools.TypeByName(typeName), methodName);
			if (method == null) { Log.Warning("[RimCoop] Visual Rand isolation: " + typeName + "." + methodName + " not found."); continue; }
			yield return method;
		}
		foreach (var name in VisualTypes) {
			var type = AccessTools.TypeByName(name);
			if (type == null) { Log.Warning("[RimCoop] Visual Rand isolation: type " + name + " not found; its random draws stay in the shared simulation."); continue; }
			foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
				if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null || PatchSafety.ReturnsStruct(method)) continue;
				yield return method;
			}
		}
	}

	static void Prefix(out bool __state) {
		__state = Session.LockstepControllingClock;
		if (__state) Rand.PushState();
	}

	static void Postfix(ref bool __state) {
		if (!__state) return;
		Rand.PopState();
		__state = false;
	}

	// Keeps the Rand state stack balanced if a visual method throws between prefix and postfix.
	static Exception Finalizer(ref bool __state, Exception __exception, MethodBase __originalMethod) {
		if (__state) Rand.PopState();
		if (__exception != null) PatchSafety.Report(__exception, __originalMethod);
		return __exception;
	}
}
// In RimWorld 1.6 the direct Rand.Value before ThrowMicroSparks is outside FleckMaker.
// It is the only direct Rand.Value in Fire.TickInterval. Spread and damage use separate methods.
[HarmonyPatch(typeof(Fire), "TickInterval")]
static class FireSparkRandPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var randomValue = AccessTools.PropertyGetter(typeof(Rand), nameof(Rand.Value));
  var sparkValue = AccessTools.Method(typeof(FireSparkRandPatch), nameof(SparkValue));
  var code = new List<CodeInstruction>(instructions);
  int index = code.FindIndex(i => i.Calls(randomValue));
  if (index < 0 || code.FindLastIndex(i => i.Calls(randomValue)) != index) {
   Log.Warning("[RimCoop] Could not identify the fire particle random draw.");
   return code;
  }
  var original = code[index];
  code.Insert(index, new CodeInstruction(OpCodes.Ldarg_0).WithLabels(original.labels).WithBlocks(original.blocks));
  original.labels.Clear();
  original.blocks.Clear();
  original.operand = sparkValue;
  return code;
 }

 static float SparkValue(Fire fire) {
  if (!Session.LockstepControllingClock) return Rand.Value;
  int seed = Gen.HashCombineInt(fire.thingIDNumber, Find.TickManager.TicksGame);
  return Rand.ValueSeeded(seed);
 }
}

[HarmonyPatch(typeof(DamageWorker), nameof(DamageWorker.ExplosionAffectCell))]
static class ExplosionEffectRandPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var chance = AccessTools.Method(typeof(Rand), nameof(Rand.Chance));
  var visualChance = AccessTools.Field(typeof(DamageDef), "explosionCellEffecterChance");
  var replacement = AccessTools.Method(typeof(ExplosionEffectRandPatch), nameof(VisualChance));
  var code = new List<CodeInstruction>(instructions);
  OrderDamageTargets(code);
  int index = code.FindIndex(i => i.LoadsField(visualChance)) + 1;
  if (index <= 0 || index >= code.Count || !code[index].Calls(chance)) {
   Log.Warning("[RimCoop] Could not identify the explosion effect random draw.");
   return code;
  }
  var original = code[index];
  code.Insert(index, new CodeInstruction(OpCodes.Ldarg_1).WithLabels(original.labels).WithBlocks(original.blocks));
  code.Insert(index + 1, new CodeInstruction(OpCodes.Ldarg_2));
  original.labels.Clear();
  original.blocks.Clear();
  original.operand = replacement;
  return code;
 }

 static void OrderDamageTargets(List<CodeInstruction> code) {
  var targets = AccessTools.Field(typeof(DamageWorker), "thingsToAffect");
  var add = AccessTools.Method(typeof(List<Thing>), nameof(List<Thing>.Add));
  var orderedAdd = AccessTools.Method(typeof(ExplosionEffectRandPatch), nameof(AddDamageTarget));
  for (int i = 2; i < code.Count; i++) {
   if (!code[i - 2].LoadsField(targets) || !code[i - 1].IsLdloc() || !code[i].Calls(add)) continue;
   code[i].opcode = OpCodes.Call;
   code[i].operand = orderedAdd;
   return;
  }
  Log.Warning("[RimCoop] Could not identify the explosion damage target list.");
 }

 // DamageWorker copies the cell's live ThingGrid list before applying damage.
 // Different insertion histories otherwise assign the same RNG draws to
 // different targets. Order only the scratch list, keeping cover and damage rules.
 static void AddDamageTarget(List<Thing> targets, Thing target) {
  int index = targets.Count;
  if (Session.InSimulation) {
   while (index > 0 && targets[index - 1].thingIDNumber > target.thingIDNumber) index--;
  }
  targets.Insert(index, target);
 }

 static bool VisualChance(float chance, Explosion explosion, IntVec3 cell) {
  if (!Session.LockstepControllingClock) return Rand.Chance(chance);
  int cellSeed = Gen.HashCombineInt(cell.x, cell.z);
  return Rand.ChanceSeeded(chance, Gen.HashCombineInt(explosion.thingIDNumber, cellSeed));
 }
}

}
