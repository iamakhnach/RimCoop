using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class ColonyInfoOrders {
 static readonly ObjectKeys<Letter> letters=new ObjectKeys<Letter>();static readonly ObjectKeys<Message> messageKeys=new ObjectKeys<Message>();static readonly Queue<Message> messages=new Queue<Message>();static Game? game;
 public static ObjectInfo? Reply;
 public static void Reset(){letters.Clear();messageKeys.Clear();messages.Clear();game=null;Reply=null;}
 static void World(){if(!ReferenceEquals(game,Current.Game)){Reset();game=Current.Game;}}
 static string Clip(string? s,int max=180)=>string.IsNullOrEmpty(s)?"":s!.Length>max?s.Substring(0,max)+"…":s;
 public static void Record(Message msg){if(!Session.Hosting||!Messages.IsLive(msg))return;World();if(messages.Contains(msg))return;messages.Enqueue(msg);while(messages.Count>128)messages.Dequeue();messageKeys.Retain(messages);}
 static void Location(InfoEntry e,LookTargets? targets,Map map){if(targets?.targets==null)return;foreach(var target in targets.targets){if(!target.IsValid||target.Map!=map)continue;var cell=target.Cell;if(!cell.InBounds(map)||cell.Fogged(map))continue;e.X=cell.x;e.Z=cell.z;if(target.HasThing&&target.Thing.Spawned)e.Target=target.Thing.thingIDNumber;break;}}
 public static ColonyInfo Capture(Map map){World();var s=new ColonyInfo{Map=map.uniqueID.ToString(),Tick=Find.TickManager.TicksGame};
  var resources=map.resourceCounter.AllCountedAmounts.Where(e=>e.Value>0).OrderBy(e=>e.Key.label).ToList();s.Truncated=resources.Count>2048;foreach(var e in resources.Take(2048))s.Resources.Add(new InfoEntry{Key=Clip(e.Key.defName),Label=Clip(e.Key.LabelCap),Value=e.Value});
  var current=Find.LetterStack.LettersListForReading;letters.Retain(current);s.Truncated|=current.Count>256;foreach(var letter in current.OrderByDescending(l=>l.arrivalTick).Take(256)){var e=new InfoEntry{Key=letters.Get(letter),Label=Clip(letter.Label.ToString()),Text=Clip(letter.def.label),Value=letter.arrivalTick,Kind=(byte)(letter.CanDismissWithRightClick?1:0)};Location(e,letter.lookTargets,map);s.Letters.Add(e);}
  if(AccessTools.Field(typeof(Messages),"liveMessages").GetValue(null) is List<Message> live)foreach(var msg in live.ToArray())Record(msg);
  foreach(var msg in messages.Reverse()){var e=new InfoEntry{Key=messageKeys.Get(msg),Label=Clip(msg.text,500),Text=Clip(msg.def?.defName),Value=msg.startingTick};Location(e,msg.lookTargets,map);s.Messages.Add(e);}
  if(AccessTools.Field(typeof(AlertsReadout),"activeAlerts").GetValue(Find.Alerts) is List<Alert> alerts){s.Truncated|=alerts.Count>128;foreach(var alert in alerts.Where(a=>a.Active).Take(128)){try{s.Alerts.Add(new InfoEntry{Key=Clip(alert.GetType().FullName),Label=Clip(alert.Label),Text=Clip(alert.GetExplanation().ToString(),600),Value=(int)alert.Priority});}catch(Exception ex){Log.Warning("[RimCoop] Alert capture skipped: "+alert.GetType().Name+": "+ex.Message);}}}
  foreach(var target in map.attackTargetsCache.TargetsHostileToFaction(Faction.OfPlayer).OrderBy(t=>t.Thing.thingIDNumber)){var t=target.Thing;if(!t.Spawned||t.Destroyed||t.Position.Fogged(map)||!GenHostility.IsActiveThreatToPlayer(target,false))continue;if(s.Threats.Count>=2048){s.Truncated=true;break;}s.Threats.Add(new InfoEntry{Key=t.thingIDNumber.ToString(),Label=Clip(t.LabelCap),Text=Clip(t.Faction?.Name??"No faction"),Target=t.thingIDNumber,X=t.Position.x,Z=t.Position.z,Kind=(byte)(t is Pawn?1:0)});}
  var fires=map.listerThings.AllThings.OfType<Fire>().Where(f=>f.Spawned&&!f.Destroyed&&!f.Position.Fogged(map)).ToList();if(fires.Count>0&&s.Threats.Count<2048){var fire=fires[0];s.Threats.Add(new InfoEntry{Key="fires",Label="Visible fires: "+fires.Count,Target=fire.thingIDNumber,X=fire.Position.x,Z=fire.Position.z,Kind=2});}
  var lists=new[]{s.Resources,s.Letters,s.Messages,s.Alerts,s.Threats};long bytes=lists.Sum(l=>l.Sum(e=>(long)Bytes(e)));while(bytes>850000){var list=lists.OrderByDescending(l=>l.Sum(e=>(long)Bytes(e))).First();if(list.Count==0)break;bytes-=Bytes(list[list.Count-1]);list.RemoveAt(list.Count-1);s.Truncated=true;}return s;
 }
 static int Bytes(InfoEntry e)=>40+Encoding.UTF8.GetByteCount(e.Key)+Encoding.UTF8.GetByteCount(e.Label)+Encoding.UTF8.GetByteCount(e.Text);
 static void Add(ObjectInfo s,string label,string? text){if(string.IsNullOrEmpty(text))return;int start=0;long bytes=s.Sections.Sum(e=>(long)Bytes(e));while(start<text!.Length&&s.Sections.Count<256&&bytes<800000){int n=Math.Min(1600,text.Length-start);if(start+n<text.Length&&char.IsHighSurrogate(text[start+n-1]))n--;s.Sections.Add(new InfoEntry{Label=Clip(start==0?label:""),Text=text.Substring(start,n)});bytes+=Bytes(s.Sections[s.Sections.Count-1]);start+=n;}if(start<text.Length)s.Truncated=true;}
 public static string? Apply(Intent c,Map map){Reply=null;World();if(map!=Find.CurrentMap)return "Map changed; reopen information";var op=(InfoAction)c.Value;
  if(op==InfoAction.Letter||op==InfoAction.DismissLetter){var letter=letters.Resolve(c.Def);if(letter==null||!Find.LetterStack.LettersListForReading.Contains(letter))return "Letter expired or was removed";if(op==InfoAction.DismissLetter){if(!letter.CanDismissWithRightClick)return "This letter requires a decision on the host";Find.LetterStack.RemoveLetter(letter);return null;}var info=new ObjectInfo{Scope=c.Scope,Map=c.Map,Key=c.Def,Label=Clip(letter.Label.ToString(),500),Letter=true,CanDismiss=letter.CanDismissWithRightClick};Add(info,"Letter",letter is ChoiceLetter choice?choice.Text.ToString():((IArchivable)letter).ArchivedTooltip);Add(info,"Decisions","This view reads the letter. Quest offers and special choices are handled on the host.");Reply=info;return null;}
  if(op!=InfoAction.Object)return "Unknown information request";var thing=map.listerThings.AllThings.FirstOrDefault(t=>t.thingIDNumber==c.Target);if(thing==null||!thing.Spawned||thing.Destroyed||thing.Position.Fogged(map))return "Object no longer exists or is hidden";
  var s=new ObjectInfo{Scope=c.Scope,Map=c.Map,Target=thing.thingIDNumber,Label=Clip(thing.LabelCap,500)};
  Add(s,"Object",thing.def.LabelCap+"\n"+thing.def.defName+"\n"+thing.Position.x+", "+thing.Position.z+"\nCount: "+thing.stackCount+"\nFaction: "+(thing.Faction?.Name??"None"));
  if(thing.def.useHitPoints)Add(s,"Condition",thing.HitPoints+" / "+thing.MaxHitPoints);if(thing.Stuff!=null)Add(s,"Material",thing.Stuff.LabelCap);Add(s,"Description",thing.DescriptionDetailed);Add(s,"Current state",thing.GetInspectString());Add(s,"Additional state",thing.GetInspectStringLowPriority());
  Add(s,"Market value",thing.MarketValue.ToString("0.##"));if(thing.TryGetQuality(out QualityCategory quality))Add(s,"Quality",quality.ToString());
  if(thing is Pawn pawn){Add(s,"Work",pawn.CurJobDef?.label??"Idle");Add(s,"Health",string.Join("\n",pawn.health.hediffSet.hediffs.Where(h=>h.Visible).Select(h=>h.LabelCap+(h.Part==null?"":" · "+h.Part.Label)+" · "+h.Severity.ToString("0.##"))));Add(s,"Bleeding",pawn.health.hediffSet.BleedRateTotal.ToString("P1"));if(pawn.needs!=null)foreach(var need in pawn.needs.AllNeeds)Add(s,need.def.LabelCap,need.CurLevelPercentage.ToString("P0"));if(pawn.skills!=null)foreach(var skill in pawn.skills.skills)Add(s,skill.def.LabelCap,skill.Level+" · "+skill.passion);}
  Reply=s;return null;
 }
}
[HarmonyPatch(typeof(Messages),nameof(Messages.Message),new Type[]{typeof(Message),typeof(bool)})]
static class ColonyMessagePatch {static void Postfix(Message msg){ColonyInfoOrders.Record(msg);}}
}
