#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
// QA-only call-site tracer for Verse.Rand. Every draw goes through MurmurHash.GetInt, so a
// postfix there sees each draw. MurmurHash.GetInt is also used as a generic hash, so a call only
// counts as a draw when Rand.iterations was just incremented (field == iterations + 1). While the
// lockstep session traces a tick window, the postfix records the first two frames outside
// Verse.Rand/MurmurHash/Harmony: that names the subsystem consuming the stream. Comparing the
// host's and the client's sequence for the first simulated tick after a checkpoint shows where
// their code paths diverge.
public static class RandCallTrace {
	const int MaxSites = 2000;
	static readonly List<string> sites = new List<string>();
	static readonly FieldInfo iterationsField = AccessTools.Field(typeof(Rand), "iterations");
	static readonly FieldInfo stateStackField = AccessTools.Field(typeof(Rand), "stateStack");
	static readonly PropertyInfo? stateStackCount = stateStackField?.FieldType.GetProperty("Count");
	static bool recording;
	static int overflow;
	// Continuous mode without -rimcooprandsitesfull only counts draws: no stack walk, cheap enough to run
	// in every QA scenario. Begin() from the explicit -rimcooprandcalls window always records call sites.
	static bool stacks = true;
	static int draws;

	public static bool Armed { get; private set; }

	// -rimcooprandsites: every shared tick (with the commands that ran before it) is recorded; one line
	// per tick "[RimCoop QA RANDSITES ROLE] tick=… n=… h=…" (count and hash of the call-site sequence),
	// and the full sequences of the last ticks stay in memory until Dump() writes them as RANDDUMP lines
	// when a desync is detected (host) or a resync checkpoint arrives (guest).
	public static readonly bool Continuous = GenCommandLine.CommandLineArgPassed("rimcooprandsites");
	// -rimcooprandsitesfull: the full call-site list of every tick is logged as a RANDDUMP line right away.
	static readonly bool Full = GenCommandLine.CommandLineArgPassed("rimcooprandsitesfull");
	const int Keep = 400;
	static readonly Queue<KeyValuePair<int, string>> recent = new Queue<KeyValuePair<int, string>>();
	static bool dumped;

	public static void BeginIfIdle() { if (Continuous && !Armed) Begin(Full); }

	public static void EndQuiet(string role, int tick) {
		if (!Armed) return;
		Armed = false;
		string joined = string.Join(" | ", sites);
		uint h = 2166136261;
		unchecked { foreach (char c in joined) h = (h ^ c) * 16777619; }
		int n = stacks ? sites.Count + overflow : draws;
		Log.Message("[RimCoop QA RANDSITES " + role + "] tick=" + tick + " n=" + n + " h=" + (stacks ? h.ToString("X8") : "-"));
		if (Full) Log.Message("[RimCoop QA RANDDUMP " + role + "] tick=" + tick + " " + joined);
		recent.Enqueue(new KeyValuePair<int, string>(tick, joined));
		while (recent.Count > Keep) recent.Dequeue();
	}

	public static void Dump(string role) {
		if (!Continuous || dumped || Full) return;
		dumped = true;
		foreach (var entry in recent) Log.Message("[RimCoop QA RANDDUMP " + role + "] tick=" + entry.Key + " " + entry.Value);
	}

	public static void Begin() { Begin(true); }

	static void Begin(bool withStacks) {
		sites.Clear();
		overflow = 0;
		draws = 0;
		stacks = withStacks;
		Armed = true;
	}

	public static void End(string role, int tick) {
		Armed = false;
		Log.Message("[RimCoop QA RANDCALLS " + role + "] tick=" + tick + " n=" + sites.Count
			+ (overflow > 0 ? "+" + overflow : "")
			+ " " + string.Join(" | ", sites));
	}

	// A draw advances the global stream only outside a pushed RandState; MapCellsInRandomOrder and
	// friends already isolate their shuffles with PushState/PopState.
	static bool IsRandDraw(uint iterations) {
		try {
			if (stateStackField?.GetValue(null) != null && stateStackCount?.GetValue(stateStackField.GetValue(null)) is int depth && depth > 0) return false;
			if (iterationsField?.GetValue(null) is uint now) return now == unchecked(iterations + 1u);
		} catch { }
		return true;
	}

	public static void Record(uint iterations) {
		if (!Armed || recording || !IsRandDraw(iterations)) return;
		if (!stacks) { draws++; return; }
		recording = true;
		try {
			if (sites.Count >= MaxSites) { overflow++; return; }
			var trace = new StackTrace(false);
			string site = "";
			int found = 0;
			for (int i = 0; i < trace.FrameCount && found < 3; i++) {
				var method = trace.GetFrame(i)?.GetMethod();
				if (method == null) continue;
				var type = method.DeclaringType;
				string typeName = type != null ? type.FullName : "";
				if (typeName.Length == 0) continue;
				if (typeName == "Verse.Rand" || typeName == "Verse.MurmurHash") continue;
				if (typeName == typeof(RandCallTrace).FullName || typeName == typeof(RandCallTracePatch).FullName) continue;
				if (typeName.StartsWith("DynamicMethodDefinition", StringComparison.Ordinal) || type!.Name == "DynamicMethodDefinition" || method.Name.Contains("_Patch")) continue;
				if (typeName.StartsWith("System.Diagnostics", StringComparison.Ordinal)) continue;
				if (typeName.StartsWith("HarmonyLib", StringComparison.Ordinal)) continue;
				string piece = type.Name + "." + method.Name;
				site = found == 0 ? piece : site + "<-" + piece;
				found++;
			}
			if (site.Length == 0) site = "?";
			sites.Add(iterations + "@" + site);
		} catch (Exception e) {
			sites.Add(iterations + "@ERR:" + e.GetType().Name);
		} finally {
			recording = false;
		}
	}
}

[HarmonyPatch(typeof(MurmurHash), nameof(MurmurHash.GetInt))]
static class RandCallTracePatch {
	static void Postfix(uint __1) => RandCallTrace.Record(__1);
}
}
#endif
