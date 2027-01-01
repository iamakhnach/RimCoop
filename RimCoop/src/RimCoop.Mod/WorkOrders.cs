using System;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class WorkOrders {
 public static bool Eligible(Pawn pawn)=>!pawn.Dead&&pawn.Faction==Faction.OfPlayer&&pawn.RaceProps.Humanlike&&!pawn.IsSubhuman&&pawn.workSettings?.EverWork==true&&pawn.timetable!=null;
 static TimeAssignmentDef[] Times()=>DefDatabase<TimeAssignmentDef>.AllDefs.Where(d=>d!=TimeAssignmentDefOf.Meditate||ModsConfig.RoyaltyActive).OrderBy(d=>d.defName).ToArray();
 public static WorkState Capture(Map map){
  var state=new WorkState{Map=map.uniqueID.ToString(),Tick=Find.TickManager.TicksGame,Manual=Find.PlaySettings.useWorkPriorities};var defs=WorkTypeDefsUtility.WorkTypeDefsInPriorityOrder.Where(d=>d.VisibleCurrently).ToArray();
  state.Work=defs.Select(d=>new AssignmentDefView{Def=d.defName,Label=d.labelShort?.CapitalizeFirst()??d.defName}).ToList();state.Times=Times().Select(d=>new AssignmentDefView{Def=d.defName,Label=d.label?.CapitalizeFirst()??d.defName}).ToList();
  foreach(var pawn in map.mapPawns.AllPawnsSpawned.Where(Eligible).OrderBy(p=>p.thingIDNumber))state.Pawns.Add(new WorkerView{Id=pawn.thingIDNumber,Name=pawn.LabelShort,Priorities=defs.Select(d=>(byte)(pawn.WorkTypeIsDisabled(d)?0:pawn.workSettings.GetPriority(d))).ToArray(),Disabled=defs.Select(pawn.WorkTypeIsDisabled).ToArray(),Hours=Enumerable.Range(0,24).Select(h=>pawn.timetable.GetAssignment(h).defName).ToArray()});return state;
 }
 // Colony-wide play settings the simulation reads (auto home area, auto rebuild, default medical care
 // per pawn kind). Each player edits Find.PlaySettings directly from the bottom-right toggles and the
 // medical defaults dialog; LocalEditWatcher turns those edits into WorkMode commands carrying the
 // field name, so every peer changes the setting at the same tick.
 internal static readonly string[] SharedPlaySettings=typeof(PlaySettings).GetFields(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Instance)
  .Where(f=>f.Name=="autoHomeArea"||f.Name=="autoRebuild"||f.FieldType==typeof(MedicalCareCategory)).Select(f=>f.Name).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
 internal static int ReadPlaySetting(string name){var f=typeof(PlaySettings).GetField(name);var v=f.GetValue(Find.PlaySettings);return v is bool b?(b?1:0):Convert.ToInt32(v);}
 public static string? SetMode(Intent c){
  if(!string.IsNullOrEmpty(c.Def)){
   if(!SharedPlaySettings.Contains(c.Def))return "Unknown play setting";
   var f=typeof(PlaySettings).GetField(c.Def);
   if(f.FieldType==typeof(bool)){if(c.Value!=0&&c.Value!=1)return "Invalid value";f.SetValue(Find.PlaySettings,c.Value==1);return null;}
   if(!Enum.IsDefined(typeof(MedicalCareCategory),c.Value))return "Invalid medical care";f.SetValue(Find.PlaySettings,(MedicalCareCategory)c.Value);return null;
  }
  if(c.Value!=0&&c.Value!=1)return "Invalid priority mode";Find.PlaySettings.useWorkPriorities=c.Value==1;
  foreach(var pawn in PawnsFinder.AllMapsWorldAndTemporary_Alive)if(pawn.Faction==Faction.OfPlayer&&pawn.workSettings!=null)pawn.workSettings.Notify_UseWorkPrioritiesChanged();return null;
 }
 public static string? Apply(Intent c,Map map){
  var pawn=map.mapPawns.AllPawns.FirstOrDefault(p=>p.thingIDNumber==c.Pawn);if(pawn==null||!Eligible(pawn))return "Pawn has no editable assignments on this map";
  if(c.Action==ActionKind.Work){var def=DefDatabase<WorkTypeDef>.GetNamedSilentFail(c.Def);if(def==null||!def.VisibleCurrently)return "Unknown or unavailable work type";if(c.Value<0||c.Value>4)return "Priority must be 0–4";if(pawn.WorkTypeIsDisabled(def))return "Pawn is incapable of this work";if(!Find.PlaySettings.useWorkPriorities&&c.Value!=0&&c.Value!=3)return "Enable manual priorities first";pawn.workSettings.SetPriority(def,c.Value);return pawn.workSettings.GetPriority(def)==c.Value?null:"Priority refused by the game";}
  if(c.Action==ActionKind.ScheduleBatch){var hours=c.Option.Split('\n');if(hours.Length!=24)return "Schedule must contain exactly 24 hours";var available=Times();var defs=hours.Select(h=>available.FirstOrDefault(t=>t.defName==h)).ToArray();if(defs.Any(d=>d==null))return "Unknown or unavailable time assignment";for(int h=0;h<24;h++)pawn.timetable.SetAssignment(h,defs[h]!);return null;}
  if(c.Action==ActionKind.Schedule){var def=Times().FirstOrDefault(d=>d.defName==c.Def);if(def==null)return "Unknown or unavailable time assignment";if(c.Value< -1||c.Value>23)return "Hour must be 0–23 or all day";if(c.Value==-1)for(int h=0;h<24;h++)pawn.timetable.SetAssignment(h,def);else pawn.timetable.SetAssignment(c.Value,def);return null;}
  return "Unknown assignment order";
 }
}
}
