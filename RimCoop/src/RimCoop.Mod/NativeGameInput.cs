using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimCoop {
// Native-interface input bridge. Under lockstep, a supported player action is not executed
// locally: it becomes a command that every peer applies in the same step batch.
[HarmonyPatch(typeof(Pawn_DraftController), "set_Drafted")]
static class NativeDraftInputPatch {
 static readonly FieldInfo pawnField=AccessTools.GetDeclaredFields(typeof(Pawn_DraftController)).FirstOrDefault(f=>typeof(Pawn).IsAssignableFrom(f.FieldType));
 static bool Prefix(Pawn_DraftController __instance,bool value){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot)return true;
  // Only forward direct player input. Other game and mod code remains local.
  bool painting=false;
  if(!NativeInputEvent.IsPlayerMouse()&&!(painting=NativeInputEvent.IsPainting()))return true;
  var pawn=pawnField?.GetValue(__instance) as Pawn;
  if(pawn==null||painting&&NativeInputEvent.PaintedRecently("draft:"+pawn.thingIDNumber+":"+value))return false;
  Session.SendNativeDraft(pawn.thingIDNumber,value,NativeInputEvent.MapOf(pawn));
  return false;
 }
}

[HarmonyPatch(typeof(Pawn_WorkSettings), "SetPriority")]
static class NativeWorkPriorityInputPatch {
 static readonly FieldInfo pawnField=AccessTools.GetDeclaredFields(typeof(Pawn_WorkSettings)).FirstOrDefault(f=>typeof(Pawn).IsAssignableFrom(f.FieldType));
 static bool Prefix(Pawn_WorkSettings __instance,WorkTypeDef __0,int __1){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot)return true;
  if(!NativeInputEvent.IsPlayerMouse())return true;
  var pawn=pawnField?.GetValue(__instance) as Pawn;if(pawn==null)return false;
  Session.SendNativeWork(pawn.thingIDNumber,__0.defName,__1,NativeInputEvent.MapOf(pawn));return false;
 }
}

[HarmonyPatch(typeof(Pawn_TimetableTracker), "SetAssignment")]
static class NativeScheduleInputPatch {
 static readonly FieldInfo pawnField=AccessTools.GetDeclaredFields(typeof(Pawn_TimetableTracker)).FirstOrDefault(f=>typeof(Pawn).IsAssignableFrom(f.FieldType));
 static bool Prefix(Pawn_TimetableTracker __instance,int __0,TimeAssignmentDef __1){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot)return true;
  if(!NativeInputEvent.IsPlayerPaint())return true;
  var pawn=pawnField?.GetValue(__instance) as Pawn;if(pawn==null)return false;
  if(NativeInputEvent.PaintedRecently("schedule:"+pawn.thingIDNumber+":"+__0+":"+__1?.defName))return false;
  Session.SendNativeSchedule(pawn.thingIDNumber,__0,__1.defName,NativeInputEvent.MapOf(pawn));return false;
 }
}

[HarmonyPatch(typeof(TickManager), "set_CurTimeSpeed")]
static class NativeTimeInputPatch {
 static bool Prefix(TimeSpeed __0){
  // Host speed is its own; only a guest forwards speed changes to the host.
  if(!Session.NativeClientLoaded||Session.ApplyingNativeSnapshot)return true;
  if(!NativeInputEvent.IsPlayerInput())return true;
  int speed=(int)__0;if(speed<0||speed>4)return false; // 4: ultrafast (Smart Speed and similar mods)
  Session.SendNativeSpeed(speed);return false;
 }
}

[HarmonyPatch]
static class NativeMoveInputPatch {
 static readonly FieldInfo pawnField=AccessTools.GetDeclaredFields(typeof(Pawn_JobTracker)).FirstOrDefault(f=>typeof(Pawn).IsAssignableFrom(f.FieldType));
 // RimWorld 1.6: TryTakeOrderedJob(Job job, JobTag? tag, bool requestQueueing). Resolve by name and first parameter.
 static MethodBase TargetMethod()=>AccessTools.GetDeclaredMethods(typeof(Pawn_JobTracker)).FirstOrDefault(m=>m.Name=="TryTakeOrderedJob"&&m.GetParameters().Length>0&&m.GetParameters()[0].ParameterType==typeof(Job));
 static bool Prefix(Pawn_JobTracker __instance,Job __0,JobTag? __1,bool __2,ref bool __result){
  // TryTakeOrderedJob marks the job player-forced itself, so any job ordered from this player's input counts.
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||Session.InSimulation||JobSync.Replaying>0||__0==null||!NativeInputEvent.IsPlayerMouse())return true;
  var pawn=pawnField?.GetValue(__instance) as Pawn;if(pawn==null)return true;
  if(!HostOrders.Controllable(pawn)){Session.Notify("This pawn cannot receive synchronized player orders");return false;}
  // A guest must never execute a player order locally and then execute it a
  // second time on the host. Forward the supported order and suppress local AI.
  // A move to an exit cell carries "leave the map" on the job itself: the whole job is sent then.
  if(pawn.Drafted&&__0.def==JobDefOf.Goto&&__0.targetA.Cell.IsValid){
   // Accepted, as far as this screen knows: the game shows its "go here" mark only then.
   __result=true;
   if(__0.exitMapOnArrival)JobSync.Capture(pawn,__0,__1,__2);
   else Session.SendNativeMove(pawn.thingIDNumber,__0.targetA.Cell.x,__0.targetA.Cell.z,NativeInputEvent.MapOf(pawn));
   return false;
  }
  if(pawn.Drafted&&(__0.def==JobDefOf.AttackMelee||__0.def==JobDefOf.AttackStatic)){var target=__0.targetA.Thing;if(target!=null&&target.thingIDNumber>0){int mode=__0.def==JobDefOf.AttackStatic?2:target is Pawn victim&&victim.Downed&&__0.killIncappedTarget?3:1;Session.SendNativeAttack(pawn.thingIDNumber,target.thingIDNumber,mode,NativeInputEvent.MapOf(pawn));return false;}}
  JobSync.Capture(pawn,__0,__1,__2);
  return false;
 }
}

// RimWorld 1.6 group move (right-click or drag with several drafted pawns): the jobs are issued by
// MultiPawnGotoController.IssueGotoJobs, which Selector also calls when the right button is released outside
// a mouse event (Layout/Repaint). Without this the ordered moves were not recognised as player input and ran
// only on the clicking player's game: a desync with drafted pawns.
[HarmonyPatch(typeof(MultiPawnGotoController), "IssueGotoJobs")]
static class NativeGroupGotoInputPatch {
 static void Prefix(out System.IDisposable? __state){__state=Session.LockstepInputActive&&!Session.InSimulation&&!Session.ApplyingNativeSnapshot?NativeInputEvent.Simulate():null;}
 static System.Exception? Finalizer(System.Exception? __exception,System.IDisposable? __state){__state?.Dispose();return __exception;}
}

// "Go here" on the cell a drafted pawn already stands on: vanilla ends its Goto job right there
// (EndCurrentJob), outside TryTakeOrderedJob, so it changed only the clicking player's game. It is sent as an
// ordinary move order; HostOrders applies the same rule on every peer.
[HarmonyPatch(typeof(FloatMenuOptionProvider_DraftedMove), nameof(FloatMenuOptionProvider_DraftedMove.PawnGotoAction))]
static class NativeGotoHereInputPatch {
 static bool Prefix(IntVec3 clickCell,Pawn pawn,IntVec3 gotoLoc){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||Session.InSimulation||JobSync.Replaying>0||pawn==null||!NativeInputEvent.IsPlayerMouse())return true;
  if(pawn.Position!=gotoLoc)return true; // a real move: TryTakeOrderedJob is intercepted (NativeMoveInputPatch)
  if(pawn.CurJobDef==JobDefOf.Goto)Session.SendNativeMove(pawn.thingIDNumber,gotoLoc.x,gotoLoc.z,NativeInputEvent.MapOf(pawn));
  if(pawn.Spawned)FleckMaker.Static(gotoLoc,pawn.Map,FleckDefOf.FeedbackGoto);
  return false;
 }
}

[HarmonyPatch]
static class NativeStopInputPatch {
 static readonly FieldInfo pawnField=AccessTools.GetDeclaredFields(typeof(Pawn_JobTracker)).FirstOrDefault(f=>typeof(Pawn).IsAssignableFrom(f.FieldType));
 // RimWorld 1.6: StopAll(bool ifLayingKeepLaying, bool canReturnToPool).
 static MethodBase TargetMethod()=>AccessTools.GetDeclaredMethods(typeof(Pawn_JobTracker)).FirstOrDefault(m=>m.Name=="StopAll");
 static bool Prefix(Pawn_JobTracker __instance){if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||!NativeInputEvent.IsPlayerInput())return true;var pawn=pawnField?.GetValue(__instance) as Pawn;if(pawn?.Drafted!=true)return true;Session.SendNativeStop(pawn.thingIDNumber,NativeInputEvent.MapOf(pawn));return false;}
}

// Route native designation clicks through the host. AddDesignation is where
// RimWorld commits most mining, harvesting, hunting and construction marks.
[HarmonyPatch]
static class NativeDesignationInputPatch {
 static readonly FieldInfo targetField=AccessTools.GetDeclaredFields(typeof(Designation)).FirstOrDefault(f=>f.FieldType==typeof(LocalTargetInfo));
 static MethodBase TargetMethod()=>AccessTools.Method(typeof(DesignationManager),"AddDesignation",new[]{typeof(Designation)});
 static bool Prefix(DesignationManager __instance,Designation __0){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||__0==null||!NativeInputEvent.IsPlayerPaint())return true;
  string map=NativeInputEvent.MapOf(__instance.map);
  if(targetField?.GetValue(__0) is not LocalTargetInfo target)return Block("Native designation target could not be read; order was not applied");
  if(__0.def==null)return Block("This native designation is not synchronized yet; it was not applied");
  BatchTarget sent;
  if(target.HasThing){var thing=target.Thing;if(thing==null)return Block("Designation target disappeared");sent=new BatchTarget{Thing=thing.thingIDNumber};}
  else{var cell=target.Cell;if(!cell.IsValid)return Block("Designation cell is invalid");sent=new BatchTarget{X=cell.x,Z=cell.z};}
  if(NativeInputEvent.RepeatedPaint("mark+",__0.def,sent))return false;
  // A drag designates cell by cell; the batcher sends one command per frame for all of them. Marks without a
  // task of their own (slaughter, release, tame, mods' marks) go by the def.
  var task=TaskFor(__0.def.defName);
  if(task==ColonyTask.None)DesignationBatcher.Mark(map,ColonyTask.MarkAdd,__0.def.defName,sent);
  else DesignationBatcher.Designate(map,task,sent);
  return false;
 }
 static ColonyTask TaskFor(string def){switch(def){
  case "Mine":return ColonyTask.Mine;case "CutPlant":return ColonyTask.Cut;case "HarvestPlant":return ColonyTask.Harvest;
  case "Deconstruct":return ColonyTask.Deconstruct;case "Haul":return ColonyTask.Haul;case "Hunt":return ColonyTask.Hunt;
  case "Strip":return ColonyTask.Strip;case "Claim":return ColonyTask.Claim;case "Uninstall":return ColonyTask.Uninstall;
  default:return ColonyTask.None;
 }}
 static bool Block(string message){Session.Notify(message);return false;}
}

[HarmonyPatch(typeof(CompForbiddable),"set_Forbidden")]
static class NativeForbidInputPatch {
 static readonly FieldInfo parentField=AccessTools.GetDeclaredFields(typeof(ThingComp)).FirstOrDefault(f=>typeof(ThingWithComps).IsAssignableFrom(f.FieldType));
 static bool Prefix(CompForbiddable __instance,bool value){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||!NativeInputEvent.IsPlayerMouse())return true;
  var thing=parentField?.GetValue(__instance) as Thing;
  if(thing==null){Session.Notify("Could not resolve item for forbid order");return false;}
  DesignationBatcher.Designate(NativeInputEvent.MapOf(thing.MapHeld),value?ColonyTask.Forbid:ColonyTask.Unforbid,new BatchTarget{Thing=thing.thingIDNumber});
  return false;
 }
}

// Every removal of a mark ends in RemoveDesignation: the checkboxes of the animal tables, the cancel paths, "remove all"
// in a tool's menu. The command names the one mark, so the other marks of the same thing stay.
[HarmonyPatch(typeof(DesignationManager),nameof(DesignationManager.RemoveDesignation))]
static class NativeDesignationRemoveInputPatch {
 static bool Prefix(DesignationManager __instance,Designation __0){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||__0?.def==null||!NativeInputEvent.IsPlayerPaint())return true;
  var target=__0.target;
  if(target.HasThing&&target.Thing.thingIDNumber<=0)return true;
  var sent=target.HasThing?new BatchTarget{Thing=target.Thing.thingIDNumber}:new BatchTarget{X=target.Cell.x,Z=target.Cell.z};
  if(NativeInputEvent.RepeatedPaint("mark-",__0.def,sent))return false;
  DesignationBatcher.Mark(NativeInputEvent.MapOf(__instance.map),ColonyTask.MarkRemove,__0.def.defName,sent);
  return false;
 }
}

[HarmonyPatch]
static class NativeBuildInputPatch {
 static readonly FieldInfo stuffField=AccessTools.Field(typeof(Designator_Build),"stuffDef");
 static readonly FieldInfo rotationField=AccessTools.Field(typeof(Designator_Place),"placingRot");
 static MethodBase TargetMethod()=>AccessTools.Method(typeof(Designator_Build),"DesignateSingleCell",new[]{typeof(IntVec3)});
 static bool Prefix(Designator_Build __instance,IntVec3 __0){
  if(!Session.LockstepInputActive||Session.ApplyingNativeSnapshot||!NativeInputEvent.IsPlayerMouse())return true;
  var def=__instance.PlacingDef;
  if(def==null||!__0.IsValid){Session.Notify("Could not resolve native building placement");return false;}
  // The StuffDef property, not the field: the field stays empty while the building uses its default material (wood).
  // When no material was picked, the game builds with the default one for this building: send that, not nothing.
  var stuff=def is ThingDef td&&td.MadeFromStuff?(__instance.StuffDef??GenStuff.DefaultStuffFor(td)):null;
  var rotation=rotationField?.GetValue(__instance) is Rot4 r?r.AsInt:0;
  DesignationBatcher.Build(NativeInputEvent.MapOf(Find.CurrentMap),def.defName,(stuff?.defName??"")+BuildStyle.Encode(__instance),rotation,__0.x,__0.z);
  return false;
 }
}

// Cancelling blueprints is covered by the generic designator bridge (NativeDesignatorInput.cs).

/// <summary>Check boxes (and other draggable buttons) notice the released mouse button by polling it, so a click is
/// usually seen while IMGUI lays out, before the mouse-up event: the change the box then makes is still the player's,
/// and without this it ran on their computer only.</summary>
[HarmonyPatch(typeof(Widgets),nameof(Widgets.ButtonInvisibleDraggable))]
static class CheckboxPressPatch {
 static void Postfix(Widgets.DraggableResult __result){
  if(__result==Widgets.DraggableResult.Pressed||__result==Widgets.DraggableResult.DraggedThenPressed)NativeInputEvent.NotePress();
 }
}

static class NativeInputEvent {
 // Player input = a change made while IMGUI processes a mouse or keyboard event and the shared
 // simulation is not running. Keyboard events matter: gizmo hotkeys (draft, forbid) arrive as
 // KeyDown, and treating them as game code let them change only the local copy of the world.
 // QA probes drive the vanilla UI code paths without a real IMGUI event.
 static int simulated;
 internal sealed class SimulatedInput:System.IDisposable{public SimulatedInput(){simulated++;LocalEditWatcher.NoteInput();}public void Dispose(){simulated--;}}
 internal static System.IDisposable Simulate()=>new SimulatedInput();
 internal static bool IsPlayerInput(){
  if(Session.InSimulation)return false;
  if(simulated>0)return true;
  var current=Event.current;if(current==null)return false;
  var type=current.type;
  if(type==EventType.MouseUp||type==EventType.MouseDown||type==EventType.KeyDown||type==EventType.KeyUp||type==EventType.Used)return true;
  return Time.frameCount==pressedFrame&&type==pressedPass;
 }
 // The pass of IMGUI in which a polled click was noticed (CheckboxPressPatch).
 static int pressedFrame=-1;
 static EventType pressedPass;
 internal static void NotePress(){var current=Event.current;if(current==null||Session.InSimulation)return;pressedFrame=Time.frameCount;pressedPass=current.type;}
 internal static bool IsPlayerMouse()=>IsPlayerInput();
 /// <summary>Drag painting (timetable hours, allowed areas): vanilla changes the value in whatever IMGUI event
 /// is being drawn while the button is held (Repaint, Layout, MouseDrag), not only on a mouse event. Those changes
 /// are the player's too; without this they ran only on the painting player's game.</summary>
 internal static bool IsPlayerPaint(){
  if(IsPlayerInput())return true;
  if(Session.InSimulation)return false;
  var current=Event.current;if(current==null)return false;
  return current.type==EventType.MouseDrag||((current.type==EventType.Repaint||current.type==EventType.Layout)&&(Input.GetMouseButton(0)||Input.GetMouseButton(1)));
 }
 static readonly AccessTools.FieldRef<bool> checkboxPainting=AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(Widgets),"checkboxPainting"));
 static readonly AccessTools.FieldRef<bool> dropdownPainting=AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(Widgets),"dropdownPainting"));
 /// <summary>A checkbox or a menu value is being dragged over a list. The change comes in a drawing event, not a mouse one.</summary>
 internal static bool IsPainting()=>(checkboxPainting()||dropdownPainting())&&IsPlayerPaint();
 // While painting, the local value changes only when the shared order comes back, so vanilla asks for the same
 // change every frame until then: send it once per second at most.
 static readonly Dictionary<string,float> painted=new Dictionary<string,float>();
 internal static bool PaintedRecently(string key){
  float now=Time.realtimeSinceStartup;
  if(painted.Count>256)foreach(var old in painted.Where(kv=>now-kv.Value>1f).Select(kv=>kv.Key).ToList())painted.Remove(old);
  if(painted.TryGetValue(key,out float at)&&now-at<1f)return true;
  painted[key]=now;return false;
 }
 /// <summary>A drag over checkboxes asks for the same mark every frame until the shared order comes back: true for
 /// the repeats. A click is never a repeat.</summary>
 internal static bool RepeatedPaint(string kind,Def def,BatchTarget target)=>!IsPlayerInput()&&PaintedRecently(kind+def.defName+":"+target.Thing+":"+target.X+":"+target.Z);
 /// <summary>This player's input holds the "queue order" key right now.</summary>
 internal static bool QueueHeld()=>IsPlayerInput()&&(KeyBindingDefOf.QueueOrder.IsDownEvent||KeyBindingDefOf.QueueOrder.IsDown);
 internal static string MapOf(Pawn? pawn)=>MapOf(pawn?.MapHeld);
 internal static string MapOf(Map? map)=>map?.uniqueID.ToString()??Session.LockstepMapId();
 internal static bool IsContextClick(){var current=Event.current;return current!=null&&(current.type==EventType.MouseUp||current.type==EventType.MouseDown)&&current.button==1;}
}

// The game reads the "queue order" key inside Pawn_JobTracker.TryTakeOrderedJob (and in a few other places). In the
// shared simulation that is the key of the player who gave the order, sent with the command, never this keyboard.
internal static class QueueReplay { internal static bool Held; }

[HarmonyPatch(typeof(KeyBindingDef),nameof(KeyBindingDef.IsDownEvent),MethodType.Getter)]
static class QueueOrderKeyPatch {
 static bool Prefix(KeyBindingDef __instance,ref bool __result){
  if(!Session.InSimulation||__instance!=KeyBindingDefOf.QueueOrder)return true;
  __result=QueueReplay.Held;return false;
 }
}
}
