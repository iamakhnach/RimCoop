#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using Verse;
using UnityEngine;
namespace RimCoop {
static class ZoneClientSmoke {
 static double nextReport,finish;static ZoneWindow? window;
 static int stage,sx,sz,gx,gz,tx,tz,item,stock,grow,temp;
 static ZoneView? Zone(int id)=>Session.Map?.Zones.FirstOrDefault(z=>z.Id==id);
 static int At(int x,int z)=>Session.Map==null?0:ZoneWire.At(Session.Map,z*Session.Map.Width+x);
 static void Send(ZoneAction action,int target=0,int parameter=0,string def="",int x=0,int z=0,int x2=0,int z2=0)=>Session.SendOrder(ActionKind.Zone,parameter,x,z,(int)action,def,target:target,x2:x2,z2:z2);
 static void Accepted(){if(Session.LastOutcome?.Accepted!=true)throw new Exception("Zone command failed: "+Session.LastOutcome?.Reason);}
 public static bool Update(string path){
  if(stage==0){GameSmoke.Publish(path+".zones","ready");stage=1;}
  if(stage==1&&File.Exists(path+".zonetargets")){var data=File.ReadAllLines(path+".zonetargets").Select(int.Parse).ToArray();sx=data[0];sz=data[1];gx=data[2];gz=data[3];tx=data[4];tz=data[5];item=data[6];Send(ZoneAction.Stockpile,x:sx,z:sz,x2:sx+1,z2:sz+1);stage=2;}
  if(stage==2&&At(sx,sz)!=0){stock=At(sx,sz);Session.RetryLast();stage=3;}
  if(stage==3&&Session.LastOutcome?.Replayed==true){Log.Message("[RimCoop CLIENT QA] Stockpile creation and duplicate result confirmed");Send(ZoneAction.ClearFilter,stock);stage=4;}
  if(stage==4&&Zone(stock)?.Allowed.Count==0){Send(ZoneAction.Allow,stock,def:"ChunkMarble");Send(ZoneAction.Priority,stock,5);Send(ZoneAction.Rename,stock,def:"Remote marble storage");stage=5;}
  if(stage==5&&Zone(stock)?.Allowed.SequenceEqual(new[]{"ChunkMarble"})==true&&Zone(stock)?.Priority==5&&Zone(stock)?.Label=="Remote marble storage"){Send(ZoneAction.Growing,x:gx,z:gz,x2:gx+1,z2:gz+1);stage=6;}
  if(stage==6&&At(gx,gz)!=0){grow=At(gx,gz);Send(ZoneAction.Sow,grow,0);Send(ZoneAction.Harvest,grow,0);stage=7;}
  if(stage==7&&Zone(grow)?.Sow==false&&Zone(grow)?.Harvest==false){Send(ZoneAction.Plant,grow,def:"Steel");stage=8;}
  if(stage==8&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Nonplant crop accepted");Send(ZoneAction.Plant,grow,def:"Plant_Rice");Send(ZoneAction.Sow,grow,1);Send(ZoneAction.Harvest,grow,1);stage=9;}
  if(stage==9&&Zone(grow)?.Plant=="Plant_Rice"&&Zone(grow)?.Sow==true&&Zone(grow)?.Harvest==true){Log.Message("[RimCoop CLIENT QA] Crop, sow/harvest toggles and storage filter/priority replicated");Send(ZoneAction.Shrink,stock,x:sx+1,z:sz+1,x2:sx+1,z2:sz+1);stage=10;}
  if(stage==10&&At(sx+1,sz+1)==0){Send(ZoneAction.Expand,stock,x:sx+1,z:sz+1,x2:sx+1,z2:sz+1);stage=11;}
  if(stage==11&&At(sx+1,sz+1)==stock){Send(ZoneAction.Stockpile,x:tx,z:tz,x2:tx,z2:tz);stage=12;}
  if(stage==12&&At(tx,tz)!=0){temp=At(tx,tz);Send(ZoneAction.Delete,temp);stage=13;}
  if(stage==13&&At(tx,tz)==0&&Zone(temp)==null){Log.Message("[RimCoop CLIENT QA] Zone shrink, expand and deletion replicated");Send(ZoneAction.Growing,x:sx,z:sz,x2:sx+1,z2:sz+1);stage=14;}
  if(stage==14&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Zone overlap accepted");Send(ZoneAction.Stockpile,x:-1,z:0,x2:1,z2:1);stage=15;}
  if(stage==15&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Out-of-map zone accepted");Log.Message("[RimCoop CLIENT QA] Invalid crop, overlap and zone bounds rejected");Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Haul,target:item);Session.Speed(3);stage=16;}
  if(stage==16){var m=Session.Map!;bool hauled=m.Entities.Any(e=>e.Id==item&&At(e.X,e.Z)==stock);bool sown=m.Entities.Any(e=>e.Def=="Plant_Rice"&&At(e.X,e.Z)==grow);if(UnityEngine.Time.realtimeSinceStartup>=nextReport){nextReport=UnityEngine.Time.realtimeSinceStartup+10;Log.Message("[RimCoop CLIENT QA] Zone completion: hauled="+hauled+" sown="+sown);}if(hauled&&sown){Log.Message("[RimCoop CLIENT QA] Native hauling and planted crop received through deltas");Session.Speed(0);stage=17;}}
  if(stage==17&&Session.View?.Speed==0){window=new ZoneWindow(Session.Map!.Id,(_,__)=>{});window.SelectZone(stock);Find.WindowStack.Add(window);finish=Time.realtimeSinceStartup+3;stage=18;}
  if(stage==18&&Time.realtimeSinceStartup>=finish){if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot.Replace("-map.png","-zones.png"));finish=Time.realtimeSinceStartup+3;stage=19;}
  if(stage==19&&Time.realtimeSinceStartup>=finish){window!.Close();stage=20;Log.Message("[RimCoop CLIENT QA] Zone settings window rendered");}
  return stage==20;
 }
}
}
#endif
