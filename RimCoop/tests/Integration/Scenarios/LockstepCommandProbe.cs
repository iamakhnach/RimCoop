#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimCoop {
// Drives guest-issued orders through the lockstep queue so a two-process run can prove that
// commands reach every peer on the same batch tick. Modes:
//   -rimcoopautodraft     draft -> release
//   -rimcoopautocommands  draft -> move -> designate mine -> build wall -> release, then
//                         paused order, grouped designation, grouped wall, then vanilla UI paths
//                         (research tab, apparel policy setter, medical care field, stockpile zone
//                         designator, right-click order) and the leave-session clock check
// Every self-check writes "[RimCoop QA CHECK] <name> PASS|FAIL <detail>"; the last line of a
// finished scenario is "[RimCoop QA DONE]". qa/run.sh scores these lines.
static partial class LockstepCommandProbe {
	static int startTick = -1;
	static int pawnId;
	static string mapId = "";
	static bool drafted, moved, designated, built, released;
	// Second part of the scenario. Stages advance on real time while the game is paused.
	static int stage;
	static float stageAt;
	static int pausedTick, resumeTick;
	static readonly List<int> groupedMine = new List<int>();
	static readonly List<IntVec3> groupedWall = new List<IntVec3>();
	static bool done, godBuildSent;
	static ResearchProjectDef? researchTarget;
	static ApparelPolicy? policyTarget;
	static MedicalCareCategory medicalTarget;
	static readonly List<IntVec3> zoneCells = new List<IntVec3>();
	static IntVec3 orderCell = IntVec3.Invalid;
	static int checkTick;
	static RimWorld.Planet.PlanetTile rerollTile = RimWorld.Planet.PlanetTile.Invalid;

	public static void Update() {
		if (Session.Hosting) HostDialogChecks();
		bool full = GenCommandLine.CommandLineArgPassed("rimcoopautocommands");
		if (!full && !GenCommandLine.CommandLineArgPassed("rimcoopautodraft")) return;
		if (done) return;
		if (GenCommandLine.CommandLineArgPassed("rimcoopqafocused")) {
			if (QaScenarios.Step(Time.realtimeSinceStartup, Check)) Finish();
			return;
		}
		if (stage == 20) { Soak(); return; }
		if (stage >= 40 && stage < 60) { if (DialogStages(Time.realtimeSinceStartup)) { if (QaFeatures.Enabled) stage = 70; else if (QaScenarios.Enabled) stage = 80; else if (QaUiMonkey.Enabled) stage = 90; else AfterDialogs(Time.realtimeSinceStartup); } return; }
		// -rimcoopqafeatures: the feature tour (QaFeatures.cs) between the dialog tests and the leave checks.
		if (stage == 70) { if (QaFeatures.Step(Time.realtimeSinceStartup, Check)) { if (QaScenarios.Enabled) stage = 80; else if (QaUiMonkey.Enabled) stage = 90; else if (IdleTicks > 0) { stage = 72; idleTarget = Find.TickManager.TicksGame + IdleTicks; idleStartReal = Time.realtimeSinceStartup; idleResyncs = Session.QaResyncs; } else { stage = 71; AfterDialogs(Time.realtimeSinceStartup); } } return; }
		// -rimcoopqaidle=N: after the feature tour the colony runs N ticks at Superfast with nobody touching it (the
		// state the tour left behind plays out: pawns that were given orders go back to their own jobs).
		if (stage == 72) { Idle(); return; }
		// -rimcoopqascenarios: desync scenarios and the DLC sweep (QaScenarios.cs).
		if (stage == 80) { if (QaScenarios.Step(Time.realtimeSinceStartup, Check)) { if (QaUiMonkey.Enabled) stage = 90; else { stage = 81; AfterDialogs(Time.realtimeSinceStartup); } } return; }
		// -rimcoopqamonkey: every button, gizmo and menu entry pressed once (QaUiMonkey.cs).
		if (stage == 90) { if (QaUiMonkey.Step(Time.realtimeSinceStartup, Check)) { stage = 91; AfterDialogs(Time.realtimeSinceStartup); } return; }
		if (stage == 14) { ReconnectCheck(); return; }
		if (stage == 31) {
			float now = Time.realtimeSinceStartup;
			if (DebugSettings.godMode || now - stageAt > 12f) DropConnection(now);
			return;
		}
		if (stage == 30) { EditsCheck(Time.realtimeSinceStartup); return; }
		if (stage >= 15) { LeaveCheck(); return; }
		if (!Session.NativeClientLoaded || Current.Game == null || Find.CurrentMap == null) return;
		if (Session.Hosting) return;
		if (startTick < 0) {
			var pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).FirstOrDefault();
			if (pawn == null) return;
			pawnId = pawn.thingIDNumber;
			mapId = Find.CurrentMap.uniqueID.ToString();
			startTick = Find.TickManager.TicksGame;
			Log.Message("[RimCoop QA CMD] armed at tick " + startTick + " pawn=" + pawnId + " full=" + full);
			return;
		}
		int elapsed = Find.TickManager.TicksGame - startTick;
		if (!full) {
			if (!drafted && elapsed >= 120) {
				drafted = true;
				Session.SendNativeDraft(pawnId, true, mapId);
				Log.Message("[RimCoop QA CMD] sent Draft(true) for " + pawnId + " at tick " + Find.TickManager.TicksGame);
			} else if (drafted && !released && elapsed >= 300) {
				released = true;
				Session.SendNativeDraft(pawnId, false, mapId);
				Log.Message("[RimCoop QA CMD] sent Draft(false) for " + pawnId + " at tick " + Find.TickManager.TicksGame);
			}
			return;
		}
		var map = Find.CurrentMap;
		var actor = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == pawnId);
		if (actor == null) return;
		if (!drafted && elapsed >= 90) {
			drafted = true;
			Session.SendNativeDraft(pawnId, true, mapId);
			Log.Message("[RimCoop QA CMD] sent Draft(true) at tick " + Find.TickManager.TicksGame);
		}
		if (drafted && !moved && elapsed >= 150) {
			moved = true;
			TryMove(actor, map);
		}
		if (!designated && elapsed >= 210) {
			designated = true;
			TryDesignate(map);
		}
		if (!built && elapsed >= 270) {
			built = true;
			TryBuild(map);
		}
		if (drafted && !released && elapsed >= 360) {
			released = true;
			Session.SendNativeDraft(pawnId, false, mapId);
			Log.Message("[RimCoop QA CMD] sent Draft(false) at tick " + Find.TickManager.TicksGame);
		}
		if (released && elapsed >= 420) Extended(actor, map);
	}

	// Paused order, grouped designation and grouped placement.
	static void Extended(Pawn actor, Map map) {
		float now = Time.realtimeSinceStartup;
		switch (stage) {
			case 0:
				Session.SendNativeSpeed(0);
				Log.Message("[RimCoop QA CMD] sent Pause at tick " + Find.TickManager.TicksGame);
				Next(now);
				break;
			case 1:
				if (now - stageAt < 3f) return;
				pausedTick = Find.TickManager.TicksGame;
				Session.SendNativeDraft(pawnId, true, mapId);
				Log.Message("[RimCoop QA CMD] sent Draft(true) while paused at tick " + pausedTick);
				Next(now);
				break;
			case 2:
				if (now - stageAt < 3f) return;
				bool ok = actor.Drafted && Find.TickManager.TicksGame == pausedTick;
				Check("paused-order", ok, "drafted=" + actor.Drafted + " tick " + pausedTick + " -> " + Find.TickManager.TicksGame);
				Session.SendNativeDraft(pawnId, false, mapId);
				Session.SendNativeSpeed(1);
				Log.Message("[RimCoop QA CMD] sent Draft(false) and Speed(1)");
				Next(now);
				break;
			case 3:
				if (now - stageAt < 3f) return;
				resumeTick = Find.TickManager.TicksGame;
				Check("resume-after-pause", resumeTick > pausedTick, "tick " + pausedTick + " -> " + resumeTick);
				SendGroupedMine(map);
				Next(now);
				break;
			case 4:
				if (Find.TickManager.TicksGame - resumeTick < 120) return;
				int marked = groupedMine.Count(id => map.listerThings.AllThings.Any(t => t.thingIDNumber == id && map.designationManager.DesignationAt(t.Position, DesignationDefOf.Mine) != null));
				Check("grouped-designation", groupedMine.Count >= 2 && marked == groupedMine.Count, marked + " of " + groupedMine.Count + " marked");
				SendGroupedWall(map);
				resumeTick = Find.TickManager.TicksGame;
				Next(now);
				break;
			case 5:
				if (Find.TickManager.TicksGame - resumeTick < 120) return;
				int placed = groupedWall.Count(c => c.GetThingList(map).Any(t => t is Blueprint || t is RimWorld.Frame || t.def.defName == "Wall"));
				Check("grouped-build", groupedWall.Count >= 2 && placed == groupedWall.Count, placed + " of " + groupedWall.Count + " placed");
				resumeTick = Find.TickManager.TicksGame;
				Next(now);
				break;
			case 6:
				// Let the digests run for a while after the grouped commands.
				if (Find.TickManager.TicksGame - resumeTick < 600) return;
				Check("session-alive", Session.Connected && string.IsNullOrEmpty(Session.SyncWarning), "warning='" + Session.SyncWarning + "'");
				if (GenCommandLine.CommandLineArgPassed("rimcoopqasimulation")) {
					if (QaFeatures.Enabled) stage = 70;
					else if (QaScenarios.Enabled) stage = 80;
					else if (QaUiMonkey.Enabled) stage = 90;
					else AfterDialogs(now);
					break;
				}
				Next(now);
				break;
			case 7: Research(); rerollTile = PreviewCheck.SendReroll(map); Next(now); break;
			case 8:
				if (Find.TickManager.TicksGame - checkTick < 120) return;
				Check("map-preview-button", PreviewCheck.WindowOpened, "window opened by the button on the guest");
				Find.WindowStack.TryRemove(typeof(TilePreviewWindow), false);
				Check("map-reroll", rerollTile.Valid && RerolledMapSeeds.Get()?.Count(rerollTile) == PreviewCheck.RerollVariant, "tile=" + rerollTile + " variant=" + (rerollTile.Valid ? RerolledMapSeeds.Get()?.Count(rerollTile) : -1) + " wanted=" + PreviewCheck.RerollVariant);
				Check("research-tab", researchTarget != null && Find.ResearchManager.GetProject() == researchTarget, "project=" + (Find.ResearchManager.GetProject()?.defName ?? "none") + " wanted=" + (researchTarget?.defName ?? "none"));
				Policies(actor);
				DevCheck.GuestUse(actor, map);
				Next(now);
				break;
			case 9:
				if (Find.TickManager.TicksGame - checkTick < 120) return;
				if (GenCommandLine.CommandLineArgPassed("rimcoopqadevexpect") && !godBuildSent) {
					godBuildSent = true;
					DevCheck.GuestBuild(actor, map);
					checkTick = Find.TickManager.TicksGame;
					return;
				}
				var dev = DevCheck.GuestCheck(map);
				Check("dev-tools", dev.pass, dev.detail);
				Check("apparel-policy", policyTarget != null && actor.outfits?.CurrentApparelPolicy == policyTarget, "policy=" + actor.outfits?.CurrentApparelPolicy?.label + " wanted=" + policyTarget?.label);
				Check("medical-field", actor.playerSettings.medCare == medicalTarget, "medCare=" + actor.playerSettings.medCare + " wanted=" + medicalTarget);
				Zone(actor, map);
				Next(now);
				break;
			case 10:
				if (Find.TickManager.TicksGame - checkTick < 120) return;
				Check("zone-designator", zoneCells.Count > 0 && zoneCells.All(c => map.zoneManager.ZoneAt(c) is Zone_Stockpile), zoneCells.Count(c => map.zoneManager.ZoneAt(c) is Zone_Stockpile) + " of " + zoneCells.Count + " cells zoned");
				Session.SendNativeDraft(pawnId, true, mapId);
				checkTick = Find.TickManager.TicksGame;
				Next(now);
				break;
			case 11:
				if (Find.TickManager.TicksGame - checkTick < 60) return;
				FloatOrder(actor, map);
				Next(now);
				break;
			case 12:
				if (Find.TickManager.TicksGame - checkTick < 120) return;
				bool going = orderCell.IsValid && (actor.Position == orderCell || actor.pather.Destination.Cell == orderCell || actor.CurJob?.targetA.Cell == orderCell);
				Check("float-order", going, "pawn at " + actor.Position + " dest " + actor.pather.Destination.Cell + " wanted " + orderCell);
				Session.SendNativeDraft(pawnId, false, mapId);
				// An order the shared batch must refuse (menu size that cannot match): the refusal has to
				// come back from the host and reach this player as a game message.
				Session.SubmitLockstep(ActionKind.FloatOption, actor.thingIDNumber, NativeFloatMenuInput.Bits(actor.Position.x + 0.5f), NativeFloatMenuInput.Bits(actor.Position.z + 0.5f), value: 0, def: "QA impossible order", target: 9999, mapId: mapId, option: TargetList.Encode(new List<BatchTarget> { new BatchTarget { Thing = actor.thingIDNumber } }));
				Log.Message("[RimCoop QA CMD] sent an order the batch must refuse at tick " + Find.TickManager.TicksGame);
				resumeTick = Find.TickManager.TicksGame;
				Next(now);
				break;
			case 13:
				if (Find.TickManager.TicksGame - resumeTick < 600) return;
				Check("rejected-order-notice", Session.NoticesShown.Any(n => n.Contains("Order menu differs")), "notices='" + string.Join(" / ", Session.NoticesShown) + "'");
				Check("session-alive-after-ui", Session.Connected && string.IsNullOrEmpty(Session.SyncWarning), "warning='" + Session.SyncWarning + "'");
				NativeEdits(actor, map);
				stage = 30; stageAt = now;
				break;
		}
	}

	// ---- native windows that edit settings directly (NativeEdits.cs) ----
	static Zone_Stockpile? editZone;
	static int editFoodPolicies = -1;
	static bool editsChecked;
	static Thing? gizmoThing;
	static bool gizmoWasForbidden;

	/// <summary>Does what the storage tab, the policy dialog's "new" button and the rename dialog do, inside the same recording the patched windows use.</summary>
	static void NativeEdits(Pawn actor, Map map) {
		editZone = zoneCells.Count > 0 ? map.zoneManager.ZoneAt(zoneCells[0]) as Zone_Stockpile : null;
		if (editZone != null) {
			var scope = EditWatch.Begin(editZone.settings);
			editZone.settings.Priority = StoragePriority.Critical;
			editZone.settings.filter.SetAllow(ThingDefOf.Steel, false);
			editZone.settings.filter.AllowedHitPointsPercents = new FloatRange(0.5f, 1f);
			EditWatch.End(scope);
			bool reverted = editZone.settings.Priority != StoragePriority.Critical && editZone.settings.filter.Allows(ThingDefOf.Steel);
			Log.Message("[RimCoop QA CMD] storage edit sent for zone " + editZone.ID + ", local copy reverted=" + reverted);
			try {
				var rename = new Dialog_RenameZone(editZone);
				AccessTools.Method(typeof(Dialog_RenameZone), "OnRenamed").Invoke(rename, new object[] { "QA storage" });
			} catch (Exception e) { Log.Message("[RimCoop QA CMD] rename failed: " + e.Message); }
		}
		// A thing's button (gizmo): the forbid toggle of some item, pressed the way the gizmo grid presses it.
		gizmoThing = map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.def.category == ThingCategory.Item && t.TryGetComp<CompForbiddable>() != null);
		if (gizmoThing != null) {
			gizmoWasForbidden = gizmoThing.IsForbidden(Faction.OfPlayer);
			var toggle = GizmoInput.Track(gizmoThing).OfType<Command_Toggle>().FirstOrDefault(g => GizmoInput.KeyOf(g).Contains("CompForbiddable"));
			if (toggle != null) {
				toggle.ProcessInput(new Event());
				Log.Message("[RimCoop QA CMD] pressed forbid on " + gizmoThing.ThingID + " (was " + gizmoWasForbidden + ", locally now " + gizmoThing.IsForbidden(Faction.OfPlayer) + ")");
			} else { gizmoThing = null; Log.Message("[RimCoop QA CMD] no forbid button found"); }
		}
		editFoodPolicies = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.Count;
		// As if pressed in the food policy dialog: policy creation is intercepted only while one draws.
		Policy? standIn;
		PolicyCreation.DialogDepth++;
		try { standIn = Current.Game.foodRestrictionDatabase.MakeNewFoodRestriction(); } finally { PolicyCreation.DialogDepth--; }
		PolicyCreation.Flush();
		Log.Message("[RimCoop QA CMD] food policy requested (stand-in id " + standIn?.id + "), " + editFoodPolicies + " before");
		checkTick = Find.TickManager.TicksGame;
	}

	static void EditsCheck(float now) {
		if (editsChecked) return;
		if (Find.TickManager.TicksGame - checkTick < 120 && now - stageAt < 30f) return;
		editsChecked = true;
		var s = editZone?.settings;
		Check("native-storage-edit", s != null && s.Priority == StoragePriority.Critical && !s.filter.Allows(ThingDefOf.Steel) && s.filter.AllowedHitPointsPercents.min > 0.49f,
			"priority=" + s?.Priority + " steel=" + s?.filter.Allows(ThingDefOf.Steel) + " hp=" + s?.filter.AllowedHitPointsPercents);
		Check("native-rename", editZone != null && editZone.label == "QA storage", "label=" + editZone?.label);
		Check("native-gizmo", gizmoThing != null && gizmoThing.IsForbidden(Faction.OfPlayer) != gizmoWasForbidden, "thing=" + gizmoThing?.ThingID + " forbidden " + gizmoWasForbidden + " -> " + gizmoThing?.IsForbidden(Faction.OfPlayer));
		int food = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.Count;
		Check("native-policy-new", editFoodPolicies >= 0 && food == editFoodPolicies + 1, "food policies " + editFoodPolicies + " -> " + food);
		stage = 40; stageAt = now;
	}

	static void AfterDialogs(float now) {
		if (SoakTicks() > 0) { StartSoak(now); return; }
		AfterUiChecks(now);
	}

	static void AfterUiChecks(float now) {
		if (!GenCommandLine.CommandLineArgPassed("rimcoopqastopcheck")) { Finish(); return; }
		if (GenCommandLine.CommandLineArgPassed("rimcoopqadevexpect")) {
			DevTools.SetGodMode(true);
			stage = 31; stageAt = now;
		} else DropConnection(now);
	}

	static void DropConnection(float now) {
		// Network failure: the guest must return to the same session on its own.
		Session.QaDropConnection();
		dropAt = now;
		stage = 14; stageAt = now;
		Log.Message("[RimCoop QA CMD] dropped the connection at tick " + Find.TickManager.TicksGame);
	}

	// -rimcoopqasoak=N: N ticks at Fast (or Ultrafast with -rimcoopqasoakultrafast) without player orders.
	// Storyteller events, weather, illness and
	// raids play out in the shared game. Urgent letters pause the game; the soak resumes it. Every tick
	// must stay in sync: no resync may happen while it runs.
	static int soakTarget, soakStartTick, soakResyncs, soakNextLog;
	static float soakStartReal, soakLastSpeed;
	static TimeSpeed soakSpeed;
	static bool soakSpeedObserved;

	static int SoakTicks() {
		foreach (var arg in Environment.GetCommandLineArgs())
			if (arg.StartsWith("-rimcoopqasoak=", StringComparison.Ordinal) && int.TryParse(arg.Substring(15), out int n)) return n;
		return 0;
	}

	static void StartSoak(float now) {
		soakStartTick = Find.TickManager.TicksGame;
		soakTarget = soakStartTick + SoakTicks();
		soakStartReal = now;
		soakResyncs = Session.QaResyncs;
		soakNextLog = soakStartTick + 2000;
		soakSpeed = GenCommandLine.CommandLineArgPassed("rimcoopqasoakultrafast") ? TimeSpeed.Ultrafast
			: GenCommandLine.CommandLineArgPassed("rimcoopqasoaksuperfast") ? TimeSpeed.Superfast : TimeSpeed.Fast;
		soakSpeedObserved = false;
		Session.SendNativeSpeed((int)soakSpeed);
		soakLastSpeed = now;
		stage = 20; stageAt = now;
		Log.Message("[RimCoop QA CMD] soak: " + SoakTicks() + " ticks at " + soakSpeed + " from tick " + soakStartTick);
	}

	static int IdleTicks => GenCommandLine.TryGetCommandLineArg("rimcoopqaidle", out string v) && int.TryParse(v, out int n) ? n : 0;
	static int idleTarget, idleResyncs;
	static float idleStartReal, idleLastSpeed;

	static void Idle() {
		float now = Time.realtimeSinceStartup;
		if (!Session.QaGuestReady || Current.Game == null) return;
		var tm = Find.TickManager;
		if (tm.CurTimeSpeed != TimeSpeed.Superfast && now - idleLastSpeed > 5f) { Session.SendNativeSpeed((int)TimeSpeed.Superfast); idleLastSpeed = now; }
		if (tm.TicksGame < idleTarget) return;
		int resyncs = Session.QaResyncs - idleResyncs;
		Check("idle", resyncs == 0 && Session.Connected && string.IsNullOrEmpty(Session.SyncWarning), IdleTicks + " idle ticks in " + (int)(now - idleStartReal) + " s, resyncs " + resyncs + ", warning='" + Session.SyncWarning + "'");
		Session.SendNativeSpeed(1);
		stage = 71; AfterDialogs(now);
	}

	static void Soak() {
		float now = Time.realtimeSinceStartup;
		if (!Session.QaGuestReady || Current.Game == null) return;
		var tm = Find.TickManager;
		if (tm.TicksGame >= soakNextLog) { soakNextLog += 2000; Log.Message("[RimCoop QA CMD] soak at tick " + tm.TicksGame + ", resyncs " + (Session.QaResyncs - soakResyncs)); }
		soakSpeedObserved |= tm.CurTimeSpeed == soakSpeed;
		// An urgent letter pauses the game for everyone; resume it (also exercises speed commands).
		if (tm.CurTimeSpeed != soakSpeed && now - soakLastSpeed > 5f) {
			Log.Message("[RimCoop QA CMD] soak: speed was " + tm.CurTimeSpeed + " at tick " + tm.TicksGame + ", setting " + soakSpeed + " again");
			Session.SendNativeSpeed((int)soakSpeed);
			soakLastSpeed = now;
		}
		if (tm.TicksGame < soakTarget) return;
		int resyncs = Session.QaResyncs - soakResyncs;
		Check("soak", soakSpeedObserved && resyncs == 0 && Session.Connected && string.IsNullOrEmpty(Session.SyncWarning),
			(tm.TicksGame - soakStartTick) + " ticks in " + (int)(now - soakStartReal) + " s, speed observed " + soakSpeedObserved + ", resyncs " + resyncs + ", warning='" + Session.SyncWarning + "'");
		Session.SendNativeSpeed(1);
		AfterUiChecks(now);
	}

	static float dropAt;

	// After a dropped connection the guest goes back to the main menu, reconnects and reloads the shared
	// game. It must be running again within 60 seconds of real time.
	static void ReconnectCheck() {
		float now = Time.realtimeSinceStartup;
		float waited = now - dropAt;
		if (!Session.QaGuestReady || Current.Game == null || Find.CurrentMap == null) {
			if (waited > 120f) { Check("guest-reconnect", false, "not back after " + (int)waited + " s; status=" + Session.Status); Finish(); }
			return;
		}
		if (waited < 2f) return;
		bool expectGodMode = GenCommandLine.CommandLineArgPassed("rimcoopqadevexpect");
		Check("guest-reconnect", waited <= 60f && (!expectGodMode || DebugSettings.godMode),
			"back in the session after " + waited.ToString("F1") + " s at tick " + Find.TickManager.TicksGame + ", godMode=" + DebugSettings.godMode);
		Check("guest-pause-notice", Session.QaPauseNotices > 0, Session.QaPauseNotices + " pause notice(s) received from the host while joining");
		Session.Stop();
		Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
		pausedTick = Find.TickManager.TicksGame;
		Log.Message("[RimCoop QA CMD] left the session at tick " + pausedTick);
		Next(now);
	}

	// After leaving the session the local game must tick on its own again (the tick patch used to
	// stay engaged and freeze it).
	static void LeaveCheck() {
		if (Current.Game == null || Time.realtimeSinceStartup - stageAt < 4f) return;
		int tick = Find.TickManager.TicksGame;
		Check("stop-resumes-clock", tick > pausedTick, "tick " + pausedTick + " -> " + tick);
		Finish();
	}

	// Vanilla research tab path: ResearchManager.SetCurrentProject called as player input.
	static void Research() {
		researchTarget = DefDatabase<ResearchProjectDef>.AllDefs.Where(d => d.CanStartNow && !d.IsFinished && d.baseCost > 0 && d.knowledgeCategory == null && Find.ResearchManager.GetProject() != d).OrderBy(d => d.defName).FirstOrDefault();
		if (researchTarget == null) { Log.Message("[RimCoop QA CMD] no startable research"); return; }
		var before = Find.ResearchManager.GetProject();
		using (NativeInputEvent.Simulate()) Find.ResearchManager.SetCurrentProject(researchTarget);
		Check("research-intercepted", Find.ResearchManager.GetProject() == before, "local project unchanged until the batch");
		checkTick = Find.TickManager.TicksGame;
		Log.Message("[RimCoop QA CMD] research tab -> " + researchTarget.defName + " at tick " + checkTick);
	}

	// Assign tab path (property setter) and a plain field edit picked up by the local-edit watcher.
	static void Policies(Pawn actor) {
		policyTarget = Current.Game.outfitDatabase.AllOutfits.Where(o => o != actor.outfits?.CurrentApparelPolicy).OrderBy(o => o.id).FirstOrDefault();
		if (policyTarget != null && actor.outfits != null) using (NativeInputEvent.Simulate()) actor.outfits.CurrentApparelPolicy = policyTarget;
		medicalTarget = actor.playerSettings.medCare == MedicalCareCategory.NoMeds ? MedicalCareCategory.Best : MedicalCareCategory.NoMeds;
		actor.playerSettings.medCare = medicalTarget;
		checkTick = Find.TickManager.TicksGame;
		Log.Message("[RimCoop QA CMD] apparel policy -> " + policyTarget?.label + ", medical -> " + medicalTarget + " at tick " + checkTick);
	}

	// Architect stockpile designator through the generic designator bridge.
	static void Zone(Pawn actor, Map map) {
		Designator? designator = null;
		foreach (var cat in DefDatabase<DesignationCategoryDef>.AllDefsListForReading)
			foreach (var d in cat.AllResolvedDesignators.SelectMany(d => d is Designator_Dropdown dd ? dd.Elements.AsEnumerable() : new[] { d }))
				if (designator == null && d is Designator_ZoneAddStockpile_Resources) designator = d;
		if (designator == null) { Log.Message("[RimCoop QA CMD] no stockpile designator"); return; }
		foreach (var center in GenRadial.RadialCellsAround(actor.Position, 15f, true)) {
			var cells = GenAdj.OccupiedRect(center, Rot4.North, new IntVec2(3, 3)).Cells.ToList();
			if (cells.All(c => c.InBounds(map) && !c.Fogged(map) && map.zoneManager.ZoneAt(c) == null && designator.CanDesignateCell(c).Accepted)) { zoneCells.AddRange(cells); break; }
		}
		if (zoneCells.Count == 0) { Log.Message("[RimCoop QA CMD] no free 3x3 area for a stockpile"); return; }
		Find.Selector.ClearSelection();
		using (NativeInputEvent.Simulate()) designator.DesignateMultiCell(zoneCells);
		checkTick = Find.TickManager.TicksGame;
		Log.Message("[RimCoop QA CMD] stockpile designator on " + zoneCells.Count + " cells at tick " + checkTick);
	}

	// Map right-click order: the auto-taken option of a drafted pawn ("go here").
	static void FloatOrder(Pawn actor, Map map) {
		foreach (var cell in GenRadial.RadialCellsAround(actor.Position, 6f, true)) {
			if (cell.DistanceTo(actor.Position) < 3f || !cell.InBounds(map) || cell.Fogged(map) || !cell.Standable(map)) continue;
			var options = FloatMenuMakerMap.GetOptions(new List<Pawn> { actor }, cell.ToVector3Shifted(), out _);
			var option = options.FirstOrDefault(o => o.isGoto && !o.Disabled && o.action != null);
			if (option == null) continue;
			orderCell = cell;
			Find.Selector.ClearSelection();
			Find.Selector.Select(actor, false, false);
			NativeFloatMenuInput.InMapClick = true;
			try { using (NativeInputEvent.Simulate()) option.Chosen(true, null); }
			finally { NativeFloatMenuInput.InMapClick = false; }
			checkTick = Find.TickManager.TicksGame;
			Log.Message("[RimCoop QA CMD] float order '" + option.Label + "' to " + cell + " at tick " + checkTick);
			return;
		}
		Log.Message("[RimCoop QA CMD] no go-here option found");
	}

	static void Next(float now) { stage++; stageAt = now; }

	static void Finish() {
		done = true;
		Log.Message("[RimCoop QA DONE]");
	}

	static void Check(string name, bool ok, string detail) {
		Log.Message("[RimCoop QA CHECK] " + name + " " + (ok ? "PASS" : "FAIL") + " " + detail);
	}

	static void SendGroupedMine(Map map) {
		foreach (var thing in map.listerThings.AllThings) {
			if (groupedMine.Count >= 40) break;
			if (!thing.def.mineable || thing.Destroyed || !thing.Spawned || thing.Position.Fogged(map)) continue;
			if (map.designationManager.DesignationAt(thing.Position, DesignationDefOf.Mine) != null) continue;
			groupedMine.Add(thing.thingIDNumber);
			DesignationBatcher.Designate(mapId, ColonyTask.Mine, new BatchTarget { Thing = thing.thingIDNumber });
		}
		Log.Message("[RimCoop QA CMD] queued grouped Mine of " + groupedMine.Count + " targets at tick " + Find.TickManager.TicksGame);
	}

	static void SendGroupedWall(Map map) {
		var def = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
		var stuff = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksGranite") ?? DefDatabase<ThingDef>.GetNamedSilentFail("WoodLog");
		var center = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
		if (def == null || stuff == null || center == null) { Log.Message("[RimCoop QA CMD] no wall/stuff def or colonist"); return; }
		foreach (var cell in GenRadial.RadialCellsAround(center.Position, 12f, true)) {
			if (groupedWall.Count >= 6) break;
			if (!cell.InBounds(map) || map.fogGrid.IsFogged(cell)) continue;
			if (!GenConstruct.CanPlaceBlueprintAt(def, cell, Rot4.North, map, godMode: false, stuffDef: stuff).Accepted) continue;
			if (groupedWall.Any(c => c.AdjacentTo8WayOrInside(cell))) continue;
			groupedWall.Add(cell);
			DesignationBatcher.Build(mapId, def.defName, stuff.defName, 0, cell.x, cell.z);
		}
		Log.Message("[RimCoop QA CMD] queued grouped Wall of " + groupedWall.Count + " cells at tick " + Find.TickManager.TicksGame);
	}

	static void TryMove(Pawn pawn, Map map) {
		foreach (var cell in GenRadial.RadialCellsAround(pawn.Position, 4f, true)) {
			if (cell == pawn.Position || !cell.InBounds(map) || map.fogGrid.IsFogged(cell) || !cell.Standable(map)) continue;
			if (!FloatMenuOptionProvider_DraftedMove.PawnCanGoto(pawn, cell).Accepted) continue;
			Session.SendNativeMove(pawnId, cell.x, cell.z, mapId);
			Log.Message("[RimCoop QA CMD] sent Move(" + cell.x + "," + cell.z + ") at tick " + Find.TickManager.TicksGame);
			return;
		}
		Log.Message("[RimCoop QA CMD] no reachable move cell near " + pawn.Position);
	}

	static void TryDesignate(Map map) {
		foreach (var thing in map.listerThings.AllThings) {
			if (!thing.def.mineable || thing.Destroyed || !thing.Spawned) continue;
			if (thing.Position.Fogged(map)) continue;
			if (map.designationManager.DesignationAt(thing.Position, DesignationDefOf.Mine) != null) continue;
			Session.SendOrder(ActionKind.Designate, 0, thing.Position.x, thing.Position.z,
				value: (int)ColonyTask.Mine, target: thing.thingIDNumber, mapId: map.uniqueID.ToString());
			Log.Message("[RimCoop QA CMD] sent Mine(" + thing.thingIDNumber + "@" + thing.Position.x + "," + thing.Position.z + ") at tick " + Find.TickManager.TicksGame);
			return;
		}
		Log.Message("[RimCoop QA CMD] no mineable cell found");
	}

	static void TryBuild(Map map) {
		var def = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
		var stuff = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksGranite") ?? DefDatabase<ThingDef>.GetNamedSilentFail("WoodLog");
		if (def == null || stuff == null) { Log.Message("[RimCoop QA CMD] no wall/stuff def"); return; }
		var center = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
		if (center == null) return;
		foreach (var cell in GenRadial.RadialCellsAround(center.Position, 8f, true)) {
			if (!cell.InBounds(map) || map.fogGrid.IsFogged(cell)) continue;
			var acceptance = GenConstruct.CanPlaceBlueprintAt(def, cell, Rot4.North, map, godMode: false, stuffDef: stuff);
			if (!acceptance.Accepted) continue;
			Session.SendOrder(ActionKind.Build, 0, cell.x, cell.z,
				value: 0, def: def.defName, stuff: stuff.defName, mapId: map.uniqueID.ToString());
			Log.Message("[RimCoop QA CMD] sent Build(" + def.defName + "/" + stuff.defName + "@" + cell.x + "," + cell.z + ") at tick " + Find.TickManager.TicksGame);
			return;
		}
		Log.Message("[RimCoop QA CMD] no valid build cell near " + center.Position);
	}
}
}
#endif
