using System;
using System.Collections.Generic;
using System.Reflection;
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
		"Verse.Sound.SampleOneShot", "Verse.Sound.SampleSustainer"
	};

	// Single methods of gameplay types that are visual only and draw from Rand after (or depending on) a
	// camera check: their draws differed between a player watching and one looking elsewhere.
	static readonly (string type, string method)[] VisualMethods = {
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
}
