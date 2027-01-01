using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Choose Where To Land: arriving pods and shuttles opened a targeting cursor on every computer from inside the
/// simulation. In co-op it goes as the gravship landing does: the shared clock stands, the host alone picks the spot and
/// the others watch the ghost under the host's cursor. What has arrived waits in the save (<see cref="PendingLandings"/>),
/// so a player who joins or reloads meanwhile has it too. The host's choice is sent as cwtl.land.
/// </summary>
internal static class ChooseWhereToLandSupport {
 const string LandKind = "cwtl.land";

 static readonly Type? worker = AccessTools.TypeByName("ChooseWhereToLand.PawnsArrivalModeWorker_ChooseWhereToLand");
 internal static readonly MethodInfo? Arrived = worker == null ? null : AccessTools.DeclaredMethod(worker, "TravellingTransportersArrived");
 static readonly MethodInfo? dropCheck = worker == null ? null : AccessTools.DeclaredMethod(worker, "CheckDropCellReport");

 internal static bool Available => Arrived != null && dropCheck != null;

 internal static void Register() {
  if (!Available) return;
  ModSupport.Register(LandKind, Apply);
  var other = ModHooks.HoldsClock;
  ModHooks.HoldsClock = () => Waiting != null || other?.Invoke() == true;
  ModHooks.OwnAim = ShowAim;
 }

 static PendingLandings? Component => Current.Game?.GetComponent<PendingLandings>();
 static PendingLandings.Landing? Waiting => Session.LockstepControllingClock ? Component?.Landings.FirstOrDefault() : null;
 /// <summary>This player picks the spot: the host in co-op, the only player when a co-op save is played alone.</summary>
 static bool Chooses => Session.Hosting || !Session.LockstepControllingClock && !Session.Connected;

 /// <summary>The mod's arrival in co-op: kept for the host to place.</summary>
 internal static bool Keep(List<ActiveTransporterInfo> transporters, Map map) {
  if (!Session.LockstepControllingClock || transporters == null || map == null || Component is not { } component) return true;
  component.Add(transporters, map);
  return false;
 }

 // ---- what the arrival is ----

 static Thing? Shuttle(PendingLandings.Landing landing) => landing.Transporters.FirstOrDefault()?.GetShuttle();
 static bool IsShuttle(PendingLandings.Landing landing) => DropPodUtility.IsShuttle(landing.Transporters);
 static ThingDef ShuttleDef(PendingLandings.Landing landing) => Shuttle(landing)?.def ?? ThingDefOf.Shuttle;

 static AcceptanceReport CanLand(PendingLandings.Landing landing, LocalTargetInfo target, Map map, Rot4 rotation) =>
  IsShuttle(landing) ? RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere(target, map, ShuttleDef(landing), rotation)
   : (AcceptanceReport)dropCheck!.Invoke(null, new object[] { target, map });

 // ---- the host's cursor ----

 static int aiming = -1, sent = -1, jumped = -1;
 static float sentAt;
 static Rot4 rotation;
 static Game? game;

 static void Choose(PendingLandings.Landing landing, IntVec3 cell) {
  if (!Session.LockstepControllingClock) {
   var refused = Land(landing, cell, rotation);
   if (refused != null) Messages.Message(refused, MessageTypeDefOf.RejectInput, false);
   return;
  }
  sent = landing.Id; sentAt = Time.realtimeSinceStartup;
  ModSupport.Submit(LandKind, landing.Map, string.Join(";", new[] { landing.Id, cell.x, cell.z, rotation.AsInt }.Select(v => v.ToString(CultureInfo.InvariantCulture))));
 }

 static void Aim(PendingLandings.Landing landing) {
  var map = landing.Map!;
  bool shuttle = IsShuttle(landing);
  var def = ShuttleDef(landing);
  rotation = shuttle ? def.defaultPlacingRot : Rot4.North;
  aiming = landing.Id;
  Find.Targeter.BeginTargeting(shuttle ? TargetingParameters.ForCell() : TargetingParameters.ForDropPodsDestination(),
   target => Choose(landing, target.Cell),
   shuttle ? target => RoyalTitlePermitWorker_CallShuttle.DrawShuttleGhost(target, map, def, rotation) : (Action<LocalTargetInfo>?)null,
   target => {
    var report = CanLand(landing, target, map, rotation);
    if (!report.Accepted) Messages.Message(report.Reason, new LookTargets(target.Cell, map), MessageTypeDefOf.RejectInput, false);
    return report.Accepted;
   },
   null, () => aiming = -1, CompLaunchable.TargeterMouseAttachment, true,
   _ => {
    if (shuttle && def.rotatable) {
     if (KeyBindingDefOf.Designator_RotateRight.KeyDownEvent) rotation = rotation.Rotated(RotationDirection.Clockwise);
     if (KeyBindingDefOf.Designator_RotateLeft.KeyDownEvent) rotation = rotation.Rotated(RotationDirection.Counterclockwise);
    }
    // As in the mod: a right click or Escape lands near the colony.
    if (Event.current.type == EventType.MouseDown && Event.current.button == 1 || KeyBindingDefOf.Cancel.KeyDownEvent) {
     Event.current.Use();
     Choose(landing, IntVec3.Invalid);
     Find.Targeter.StopTargeting();
    }
   });
 }

 /// <summary>What the others draw under the host's cursor.</summary>
 static void ShowAim(CursorInfo cursor) {
  if (cursor.World || !Session.Hosting || Waiting is not { } landing || aiming != landing.Id || !Find.Targeter.IsTargeting) return;
  var def = IsShuttle(landing) ? ShuttleDef(landing) : DefDatabase<ThingDef>.GetNamedSilentFail("TransportPod");
  if (def == null) return;
  cursor.PlacingDef = def.defName;
  cursor.PlacingRot = rotation.AsByte;
 }

 // ---- every frame ----

 internal static void Update(PendingLandings component) {
  if (!ReferenceEquals(game, Current.Game)) { game = Current.Game; aiming = sent = jumped = -1; }
  if (component.Landings.Count == 0 || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
  var landing = component.Landings[0];
  var map = landing.Map;
  // The cursor belongs to the arrivals' map: it is put away when this player looks elsewhere.
  bool there = map != null && Find.CurrentMap == map && !WorldRendererUtility.WorldSelected;
  if (aiming == landing.Id && !there && Find.Targeter.IsTargeting) { Find.Targeter.StopTargeting(); return; }
  if (map != null && jumped != landing.Id) {
   jumped = landing.Id;
   CameraJumper.TryJump(map.Center, map, CameraJumper.MovementMode.Cut);
  }
  if (!Chooses) return;
  // A choice that never came back does not leave the game standing for good.
  if (sent == landing.Id && Time.realtimeSinceStartup - sentAt < 5f) return;
  if (map == null) { Choose(landing, IntVec3.Invalid); return; }
  if (aiming == landing.Id && Find.Targeter.IsTargeting) return;
  if (there && !Find.Targeter.IsTargeting) {
   if (!Session.LockstepControllingClock) Find.TickManager.Pause();
   Aim(landing);
  }
 }

 internal static void Banner(PendingLandings component) {
  if (component.Landings.Count == 0 || Event.current.type != EventType.Repaint || Find.ScreenshotModeHandler.Active) return;
  var map = component.Landings[0].Map;
  bool there = Find.CurrentMap == map && !WorldRendererUtility.WorldSelected;
  if (Chooses && there) return;
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? CoopUi.T("RoleHost");
  string text = Chooses ? CoopUi.T("LandingReturn") : CoopUi.T("LandingHostChooses", host);
  Text.Font = GameFont.Small;
  float width = Math.Min(UI.screenWidth - 40f, Text.CalcSize(text).x + 40f);
  var box = new Rect((UI.screenWidth - width) / 2f, 70f, width, 34f);
  Widgets.DrawBoxSolid(box, new Color(0.08f, 0.08f, 0.08f, 0.9f));
  GUI.color = CoopUi.Warn; Widgets.DrawBox(box);
  Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(box, text); Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
 }

 // ---- the choice ----

 static string? Apply(Intent c) {
  sent = -1;
  if (!Session.IsHostScope(c.Scope)) return "Only the host chooses the landing spot";
  var p = c.Option.Split(';');
  var n = new int[4];
  if (p.Length != 4 || Enumerable.Range(0, 4).Any(i => !int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]))) return "Invalid command";
  var landing = Component?.Landings.FirstOrDefault(l => l.Id == n[0]);
  return landing == null ? "The landing is no longer waiting" : Land(landing, new IntVec3(n[1], 0, n[2]), new Rot4(n[3] & 3));
 }

 /// <summary>Sets the arrivals down; an invalid cell means near the colony.</summary>
 static string? Land(PendingLandings.Landing landing, IntVec3 cell, Rot4 turned) {
  if (Component is not { } component) return "The landing is no longer waiting";
  // A map that went away meanwhile: home, near the colony.
  var map = landing.Map != null && Find.Maps.Contains(landing.Map) ? landing.Map : Find.AnyPlayerHomeMap;
  if (map == null) return "The landing is no longer waiting";
  bool chosen = map == landing.Map && cell.InBounds(map);
  if (chosen && !CanLand(landing, cell, map, turned).Accepted) return "They cannot land there";
  bool shuttle = IsShuttle(landing);
  component.Landings.Remove(landing);
  return MapContext.Run<string?>(map, () => {
   if (!chosen && !DropCellFinder.TryFindRaidDropCenterClose(out cell, map)) cell = shuttle ? DropCellFinder.FindRaidDropCenterDistant(map, true, false) : DropCellFinder.FindRaidDropCenterDistant(map);
   if (!shuttle) TransportersArrivalActionUtility.DropTravellingDropPods(landing.Transporters, cell, map);
   else if (landing.Transporters.FirstOrDefault() is { } transporter) {
    if (chosen) TransportersArrivalActionUtility.DropShuttle(transporter, map, cell, turned);
    else TransportersArrivalActionUtility.DropShuttle(transporter, map, cell);
   }
   return null;
  });
 }
}

/// <summary>Pods and shuttles that have arrived in co-op and wait for the host to choose where they land. In the save:
/// their passengers and cargo are nowhere else.</summary>
internal sealed class PendingLandings : GameComponent {
 internal sealed class Landing : IExposable {
  public int Id;
  public Map? Map;
  public List<ActiveTransporterInfo> Transporters = new List<ActiveTransporterInfo>();
  public void ExposeData() {
   Scribe_Values.Look(ref Id, "id");
   Scribe_References.Look(ref Map, "map");
   Scribe_Collections.Look(ref Transporters, "pods", LookMode.Deep);
   Transporters ??= new List<ActiveTransporterInfo>();
  }
 }

 List<Landing> landings = new List<Landing>();
 int nextId = 1;
 internal List<Landing> Landings => landings;

 public PendingLandings(Game game) { }

 internal void Add(List<ActiveTransporterInfo> transporters, Map map) => landings.Add(new Landing { Id = nextId++, Map = map, Transporters = new List<ActiveTransporterInfo>(transporters) });

 public override void ExposeData() {
  Scribe_Collections.Look(ref landings, "rimcoopLandings", LookMode.Deep);
  Scribe_Values.Look(ref nextId, "rimcoopNextLanding", 1);
  landings ??= new List<Landing>();
 }

 public override void GameComponentUpdate() { if (ChooseWhereToLandSupport.Available) ChooseWhereToLandSupport.Update(this); }
 public override void GameComponentOnGUI() { if (ChooseWhereToLandSupport.Available) ChooseWhereToLandSupport.Banner(this); }
}

[ForMod(ModFixes.ChooseWhereToLand)]
[HarmonyPatch]
static class ChooseWhereToLandArrival {
 static bool Prepare() => ChooseWhereToLandSupport.Available;
 static MethodBase TargetMethod() => ChooseWhereToLandSupport.Arrived!;
 static bool Prefix(List<ActiveTransporterInfo> transporters, Map map) => ChooseWhereToLandSupport.Keep(transporters, map);
}
}
