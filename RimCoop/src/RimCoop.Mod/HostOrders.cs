using System.Linq;
using System;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.AI;
namespace RimCoop {
public static class HostOrders {
 // Pawn.CanTakeOrder is the game's own rule: colonists, the player's mechs (Biotech) and draftable ghouls (Anomaly).
 public static bool Controllable(Pawn p)=>p.Spawned&&!p.Dead&&!p.Downed&&p.CanTakeOrder&&!p.InMentalState&&p.drafter!=null;
 public static string? Apply(Intent c){
  // PlayerHasControl depends on local UI (screen fade, gravship camera); under lockstep every peer must
  // reach the same decision, so the check only guards the legacy host-authoritative path.
  if(!Session.InSimulation&&!Current.Game.PlayerHasControl)return "Player control is temporarily unavailable";
  if(c.Action==ActionKind.Speed){if(c.Value<0||c.Value>4)return "Invalid speed";Find.TickManager.CurTimeSpeed=(TimeSpeed)c.Value;return (int)Find.TickManager.CurTimeSpeed==c.Value?null:"Time change refused by the game";}
  if(c.Action==ActionKind.Research)return ResearchOrders.Apply(c);
  if(c.Action==ActionKind.Edit)return EditWatch.Apply(c);
  if(c.Action==ActionKind.PawnDraft)return Session.ApplyDraftCommand(c);
  if(c.Action==ActionKind.Dialog)return DialogSync.Apply(c);
  if(c.Action==ActionKind.Ability)return AbilityInput.Apply(c);
  var map=Find.Maps.FirstOrDefault(m=>m.uniqueID.ToString()==c.Map);if(map==null)return "Map no longer exists";
  if(c.Action==ActionKind.Info)return ColonyInfoOrders.Apply(c,map);
  if(c.Action==ActionKind.Building)return BuildingOrders.Apply(c,map);
  if(c.Action==ActionKind.PolicyEdit)return PolicyEditorOrders.Apply(c);
  if(c.Action==ActionKind.WorkMode)return WorkOrders.SetMode(c);
  if(c.Action==ActionKind.Work||c.Action==ActionKind.Schedule||c.Action==ActionKind.ScheduleBatch)return WorkOrders.Apply(c,map);
  if(c.Action==ActionKind.PawnCare)return PawnCareOrders.Apply(c,map);
  if(c.Action==ActionKind.PawnPolicy)return PawnPolicyOrders.Apply(c,map);
  if(c.Action==ActionKind.Area)return AreaOrders.Apply(c,map);
  if(c.Action==ActionKind.Bill)return ProductionOrders.Apply(c,map);
  if(c.Action==ActionKind.Zone)return ZoneOrders.Apply(c,map);
  if(c.Action==ActionKind.Designate)return DesignationOrders.Apply(c,map);
  if(c.Action==ActionKind.DesignateMany)return DesignationOrders.ApplyMany(c,map);
  if(c.Action==ActionKind.Designator)return NativeDesignatorInputPatch.Apply(c,map);
  if(c.Action==ActionKind.Gizmo)return GizmoInput.Apply(c,map);
  if(c.Action==ActionKind.FloatOption)return NativeFloatMenuInput.Apply(c,map);
  if(c.Action==ActionKind.BuildMany)return BuildOrders.ApplyMany(c,map);
  if(c.Action==ActionKind.Build||c.Action==ActionKind.Cancel)return BuildOrders.Apply(c,map);
  var pawn=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==c.Pawn);
  if(pawn==null)return "Pawn no longer exists on this map";
  if(!Controllable(pawn))return "Pawn cannot receive player orders";
  if(c.Action==ActionKind.Draft){if(c.Value!=0&&c.Value!=1)return "Invalid draft state";
   // The draft button of a mech is disabled without bandwidth, charge or a mechanitor; by the time the command runs that may have changed.
   if(c.Value==1&&!pawn.Drafted&&pawn.IsColonyMech){var can=MechanitorUtility.CanDraftMech(pawn);if(!can.Accepted)return string.IsNullOrEmpty(can.Reason)?"Pawn cannot receive player orders":can.Reason;}
   pawn.drafter.Drafted=c.Value==1;return null;
  }
  if(c.Action==ActionKind.Stop){
   if(!pawn.Drafted)return "Draft the pawn first";
   pawn.jobs.ClearQueuedJobs();pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);pawn.pather.StopDead();return null;
  }
  if(c.Action==ActionKind.Attack){
   if(!pawn.Drafted)return "Draft the pawn first";
   if(c.Value<0||c.Value>3)return "Invalid attack mode";
   var target=map.listerThings.AllThings.FirstOrDefault(t=>t.thingIDNumber==c.Target);
   if(target==null||target.Destroyed||!target.Spawned||map.fogGrid.IsFogged(target.Position))return "Target no longer exists or is hidden";
   if(target==pawn)return "Cannot attack self";
   if(!(bool)AccessTools.Method(typeof(FloatMenuOptionProvider_DraftedAttack),"CanTarget").Invoke(null,new object[]{target}))return "This target cannot be attacked";
   string reason;Action action=(c.Value==1||c.Value==3)?FloatMenuUtility.GetMeleeAttackAction(pawn,target,out reason):c.Value==2?FloatMenuUtility.GetRangedAttackAction(pawn,target,out reason):FloatMenuUtility.GetAttackAction(pawn,target,out reason);
   if(action==null)return string.IsNullOrEmpty(reason)?"Attack unavailable":reason;
#if RIMCOOP_QA
   Log.Message("[RimCoop QA ATTACK] id="+c.Id+" style="+c.Value+" targetDowned="+(target is Pawn tp&&tp.Downed));
#endif
   // A continuing melee job may already have advanced past its attack toil after downing.
   // Restart the native order so an explicit finish-off also resets the driver state.
   if(!c.Queued&&target is Pawn downed&&downed.Downed&&pawn.CurJobDef==JobDefOf.AttackMelee&&pawn.CurJob.targetA.Thing==target&&!pawn.CurJob.killIncappedTarget)
    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
   action();
   bool accepted=(pawn.CurJobDef==JobDefOf.AttackMelee||pawn.CurJobDef==JobDefOf.AttackStatic)&&pawn.CurJob.targetA.Thing==target;
   // TryTakeOrderedJob keeps an identical job and drops its new killIncappedTarget value.
   // Preserve an explicit finish-off order without changing an attack issued against an upright target.
   if(accepted&&pawn.CurJobDef==JobDefOf.AttackMelee&&target is Pawn victim&&(victim.Downed||c.Value==3))pawn.CurJob.killIncappedTarget=true;
#if RIMCOOP_QA
   Log.Message("[RimCoop QA ATTACK] accepted="+accepted+" killDowned="+pawn.CurJob?.killIncappedTarget+" job="+pawn.CurJobDef?.defName);
#endif
   // A queued attack waits its turn in the queue.
   if(!accepted&&c.Queued)accepted=pawn.jobs.jobQueue.Any(q=>q.job.targetA.Thing==target);
   return accepted?null:"Pawn refused attack order";
  }
  if(c.Action!=ActionKind.Move)return "Unknown order";
  if(!pawn.Drafted)return "Draft the pawn first";
  var cell=new IntVec3(c.X,0,c.Z);if(!cell.InBounds(map)||map.fogGrid.IsFogged(cell)||!cell.Standable(map))return "Destination is blocked or hidden";
  // As vanilla's PawnGotoAction: a move to the cell the pawn stands on finishes its walk, a move to where it
  // is already walking changes nothing.
  // A queued point (a route of several) is added even where the pawn stands or already walks.
  if(!c.Queued&&pawn.Position==cell){if(pawn.CurJobDef==JobDefOf.Goto)pawn.jobs.EndCurrentJob(JobCondition.Succeeded);return null;}
  if(!c.Queued&&pawn.CurJobDef==JobDefOf.Goto&&pawn.CurJob.targetA.Cell==cell)return null;
  var canGo=FloatMenuOptionProvider_DraftedMove.PawnCanGoto(pawn,cell);if(!canGo.Accepted)return "Destination cannot be reached";
  var job=JobMaker.MakeJob(JobDefOf.Goto,cell);job.playerForced=true;
  return pawn.jobs.TryTakeOrderedJob(job,JobTag.Misc)?null:"Pawn refused the move order";
 }
}
}
