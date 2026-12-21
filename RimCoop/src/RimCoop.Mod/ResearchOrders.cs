using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimCoop.Core;
using Verse;
namespace RimCoop {
public static class ResearchOrders {
 sealed class Completion {public string Key="",Project="",Label="";public Game Game=null!;public Dialog_NodeTree Dialog=null!;}
 static readonly List<Completion> completions=new List<Completion>();
 public static void Reset()=>completions.Clear();
 public static void RotateCompletionKeys(){foreach(var c in completions)c.Key=Guid.NewGuid().ToString("N");}
 static void Prune()=>completions.RemoveAll(c=>!ReferenceEquals(c.Game,Current.Game)||!Find.WindowStack.Windows.Contains(c.Dialog));
 internal static void RegisterCompletion(ResearchProjectDef project,Window[] before){Prune();var added=Find.WindowStack.Windows.OfType<Dialog_NodeTree>().Where(w=>!before.Contains(w)).ToArray();if(added.Length!=1)return;var dialog=added[0];if(completions.Count>=32)completions.RemoveAt(0);completions.Add(new Completion{Key=Guid.NewGuid().ToString("N"),Project=project.defName,Label=project.label?.CapitalizeFirst()??project.defName,Game=Current.Game,Dialog=dialog});}

 static bool Supported(ResearchProjectDef d)=>(d.baseCost>0||ModsConfig.AnomalyActive&&d.knowledgeCost>0)&&!d.IsHidden&&(d.tab==null||Find.ResearchManager.TabInfoVisible(d.tab));
 static string Blocked(ResearchProjectDef d){if(d.IsFinished)return "Completed";if(!d.PrerequisitesCompleted)return "Prerequisites incomplete";if(!d.TechprintRequirementMet)return "Techprints required";if(d.requiredResearchBuilding!=null&&!d.PlayerHasAnyAppropriateResearchBench)return "Research bench or facilities required";if(!d.PlayerMechanitorRequirementMet)return "Mechanitor required";if(!d.AnalyzedThingsRequirementsMet)return "Analysis required";if(!d.InspectionRequirementsMet)return "Inspection required";return d.CanStartNow?"":"Unavailable";}
 public static ResearchState Capture(){var s=new ResearchState{Tick=Find.TickManager.TicksGame,Current=Find.ResearchManager.GetProject()?.defName??""};foreach(var d in DefDatabase<ResearchProjectDef>.AllDefs.Where(Supported).OrderBy(d=>d.defName))s.Projects.Add(new ResearchProjectView{Category=d.knowledgeCategory?.defName??"",CategoryLabel=d.knowledgeCategory?.label?.CapitalizeFirst()??"Research",Active=Find.ResearchManager.IsCurrentProject(d),Def=d.defName,Label=d.label?.CapitalizeFirst()??d.defName,Progress=d.ProgressApparent,Cost=d.CostApparent,Available=d.CanStartNow,Finished=d.IsFinished,Reason=Blocked(d)});Prune();foreach(var c in completions)if(s.Projects.Any(p=>p.Def==c.Project&&p.Finished))s.Completions.Add(new ResearchCompletionView{Key=c.Key,Project=c.Project,Label=c.Label});return s;}
 public static string? Apply(Intent c){
  if(c.Value==2){Prune();var completion=completions.FirstOrDefault(d=>d.Key==c.Option&&d.Project==c.Def);if(completion==null)return "Research confirmation expired";completion.Dialog.Close();completions.Remove(completion);return null;}
  if(c.Value==0){var expected=DefDatabase<ResearchProjectDef>.GetNamedSilentFail(c.Def);if(expected==null||!Supported(expected))return "Unknown or unavailable research";var current=Find.ResearchManager.GetProject(expected.knowledgeCategory);if(current==null)return "No active research in this category";if(current.defName!=c.Def)return "Research changed; refresh before stopping";Find.ResearchManager.StopProject(current);return null;}
  if(c.Value!=1)return "Invalid research action";
  var d=DefDatabase<ResearchProjectDef>.GetNamedSilentFail(c.Def);if(d==null||!Supported(d))return "Unknown or unsupported research";if(!d.CanStartNow)return Blocked(d);Find.ResearchManager.SetCurrentProject(d);return Find.ResearchManager.GetProject(d.knowledgeCategory)==d?null:"Research refused by the game";
 }
}
[HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.FinishProject))]
static class ResearchCompletionPatch {
 static void Prefix(bool doCompletionDialog,out Window[] __state){__state=Session.Hosting&&doCompletionDialog?Find.WindowStack.Windows.ToArray():Array.Empty<Window>();}
 static void Postfix(ResearchProjectDef proj,bool doCompletionDialog,Window[]? __state){if(Session.Hosting&&doCompletionDialog&&__state!=null)ResearchOrders.RegisterCompletion(proj,__state);}
}
}
