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
		"Verse.FleckMaker", "Verse.FleckStatic", "Verse.MoteMaker", "Verse.FleckManager",
		"RimWorld.SubEffecter_Sprayer", "RimWorld.EffecterMaintainer",
		"RimWorld.PawnFootprintMaker", "Verse.PawnWaterRippleMaker",
		"Verse.LavaFXComponent", "Verse.FishShadowComponent",
		// Sound playback picks samples, pitch and volume with Rand, and whether a sound plays at all
		// depends on the camera, the map in view and the volume settings of each player.
		"Verse.Sound.SoundStarter", "Verse.Sound.SubSoundDef", "Verse.Sound.Sustainer",
		"Verse.Sound.SampleOneShot", "Verse.Sound.SampleSustainer"
	};

	static IEnumerable<MethodBase> TargetMethods() {
		foreach (var name in VisualTypes) {
			var type = AccessTools.TypeByName(name);
			if (type == null) continue;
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
