using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class PawnPolicyOrders {
 static readonly ObjectKeys<Policy> tokens=new ObjectKeys<Policy>(StableKeys.Of);
 public static void Reset()=>tokens.Clear();
 internal static string Key(Policy? policy)=>policy==null?"":tokens.Get(policy);
 static bool Eligible(Pawn p)=>p.Spawned&&!p.Dead&&(p.Faction==Faction.OfPlayer||p.HostFaction==Faction.OfPlayer);
 static bool Medical(Pawn p)=>p.playerSettings!=null&&p.RaceProps.IsFlesh&&(!p.IsMutant||p.mutant.Def.entitledToMedicalCare);
 static bool SelfTend(Pawn p)=>p.IsColonist&&!p.DevelopmentalStage.Baby()&&p.playerSettings!=null&&p.workSettings!=null;
 internal static IEnumerable<Policy> All()=>Current.Game.foodRestrictionDatabase.AllFoodRestrictions.Cast<Policy>().Concat(Current.Game.outfitDatabase.AllOutfits).Concat(Current.Game.drugPolicyDatabase.AllPolicies);
 internal static Policy? Resolve(string key)=>tokens.Resolve(key,All());
 public static PawnPolicyState Capture(Map map){var s=new PawnPolicyState{Map=map.uniqueID.ToString(),Tick=Find.TickManager.TicksGame};
  foreach(var p in map.mapPawns.AllPawnsSpawned.Where(Eligible).OrderBy(p=>p.thingIDNumber)){
   bool own=p.IsColonistPlayerControlled;var food=p.foodRestriction?.Configurable==true?p.foodRestriction.CurrentFoodPolicy:null;var apparel=own?p.outfits?.CurrentApparelPolicy:null;var drugs=own?p.drugs?.CurrentPolicy:null;
   s.Pawns.Add(new PawnPolicyView{Id=p.thingIDNumber,Name=p.LabelShort,Food=Key(food),Apparel=Key(apparel),Drug=Key(drugs),ForcedApparel=apparel==null?0:(p.outfits?.forcedHandler?.ForcedApparel.Count??0),CanMedical=Medical(p),Medical=(byte)(p.playerSettings?.medCare??MedicalCareCategory.NoCare),CanSelfTend=SelfTend(p),SelfTend=p.playerSettings?.selfTend==true,CanHostility=own&&p.playerSettings?.UsesConfigurableHostilityResponse==true,Hostility=(byte)(p.playerSettings?.hostilityResponse??HostilityResponseMode.Flee)});
  }var all=All().ToList();tokens.Retain(all);foreach(var p in all)s.Choices.Add(new PolicyChoiceView{Key=Key(p),Label=p.label??"Unnamed policy",Kind=(byte)(p is FoodPolicy?0:p is ApparelPolicy?1:2)});return s;
 }
 // Caskets, holding platforms, carried pawns and caravans: only the settings the game stores as plain values.
 static string? ApplyUnspawned(Pawn p,PawnPolicyAction op,int value){
  if(op==PawnPolicyAction.Medical){if(value<0||value>4)return "Medical care setting unavailable";p.playerSettings.medCare=(MedicalCareCategory)value;return null;}
  bool own=p.Faction==Faction.OfPlayer&&p.RaceProps.Humanlike;
  if(op==PawnPolicyAction.SelfTend){if(value<0||value>1||!own)return "Self-tend requires a capable colonist";if(value==1&&p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))return "Pawn is incapable of Doctor work";p.playerSettings.selfTend=value==1;return null;}
  if(op==PawnPolicyAction.Hostility){if(!own||value<0||value>2)return "Hostility response unavailable";p.playerSettings.hostilityResponse=(HostilityResponseMode)value;return null;}
  return "Pawn no longer controlled or hosted by colony";
 }
 public static string? Apply(Intent c,Map map){
  var away=LocalEditWatcher.Unspawned(map,c.Pawn);
  if(away!=null)return ApplyUnspawned(away,(PawnPolicyAction)c.Value,c.X);
  var p=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==c.Pawn);if(p==null||!Eligible(p))return "Pawn no longer controlled or hosted by colony";
  // Not IsColonistPlayerControlled: the game's tabs also set these for a colonist in a mental break.
  var op=(PawnPolicyAction)c.Value;bool own=p.IsColonist;
  if(op==PawnPolicyAction.Medical){if(!Medical(p)||c.X<0||c.X>4)return "Medical care setting unavailable";p.playerSettings.medCare=(MedicalCareCategory)c.X;return null;}
  if(op==PawnPolicyAction.SelfTend){if(c.X<0||c.X>1||!SelfTend(p))return "Self-tend requires a capable colonist";if(c.X==1&&p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))return "Pawn is incapable of Doctor work";p.playerSettings.selfTend=c.X==1;return null;}
  if(op==PawnPolicyAction.Hostility){if(!own||p.playerSettings?.UsesConfigurableHostilityResponse!=true||c.X<0||c.X>2)return "Hostility response unavailable";p.playerSettings.hostilityResponse=(HostilityResponseMode)c.X;return null;}
  if(op==PawnPolicyAction.ReleaseApparel){if(!own||p.outfits?.CurrentApparelPolicy==null)return "Apparel control unavailable";p.outfits.forcedHandler.Reset();return null;}
  if(op!=PawnPolicyAction.Food&&op!=PawnPolicyAction.Apparel&&op!=PawnPolicyAction.Drug)return "Unknown pawn policy action";
  var selected=Resolve(c.Def);if(selected==null)return "Policy expired; refresh its catalogue";
  if(op==PawnPolicyAction.Food&&selected is FoodPolicy food&&p.foodRestriction?.Configurable==true&&p.foodRestriction.CurrentFoodPolicy!=null){p.foodRestriction.CurrentFoodPolicy=food;return null;}
  if(op==PawnPolicyAction.Apparel&&selected is ApparelPolicy apparel&&own&&p.outfits?.CurrentApparelPolicy!=null){p.outfits.CurrentApparelPolicy=apparel;return null;}
  if(op==PawnPolicyAction.Drug&&selected is DrugPolicy drugs&&own&&p.drugs?.CurrentPolicy!=null){p.drugs.CurrentPolicy=drugs;return null;}
  return "This policy type cannot be assigned to this pawn";
 }
}
}
