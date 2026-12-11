using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class BuildingWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";readonly int target;readonly bool zone;string key="",search="";float refresh;int tab;Vector2 scroll;readonly Dictionary<string,string> inputs=new Dictionary<string,string>();
 public BuildingWindow(int target,bool zone=false){this.target=target;this.zone=zone;doCloseX=true;draggable=true;absorbInputAroundWindow=true;Send(BuildingAction.Inspect);}
 public override Vector2 InitialSize=>new Vector2(Math.Min(960,UI.screenWidth-30),Math.Min(760,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map&&Session.View.CanBuild;
 void Send(BuildingAction action,string setting="",int x=0,int z=0,string option=""){if(!Current())return;Session.SendOrder(ActionKind.Building,0,x:action==BuildingAction.Inspect?(zone?1:0):x,z:z,value:(int)action,def:key,stuff:setting,target:target,mapId:map,option:option);refresh=Time.realtimeSinceStartup+2;}
 string Input(Rect rect,string id,string initial){if(!inputs.TryGetValue(id,out string value))value=initial;value=Widgets.TextField(rect,value);inputs[id]=value;return value;}
 public override void DoWindowContents(Rect r){
  if(!Current()){Widgets.Label(new Rect(0,0,r.width,70),CoopUi.T("Ui.WorldChangedOrColonyEditing"));return;}
  var s=Session.BuildingSettings;if(s?.Scope!=scope||s.Map!=map||s.Target!=target||s.Zone!=zone)s=null;
  if(Time.realtimeSinceStartup>=refresh)Send(BuildingAction.Inspect);
  if(s==null){Widgets.Label(new Rect(0,0,r.width,70),CoopUi.T("Ui.WaitingForBuildingSettings")+" "+Session.CommandStatus);return;}key=s.Key;
  Widgets.Label(new Rect(0,0,r.width-230,30),s.Label+(s.Group.Length>0?" · "+CoopUi.T("Ui.SharedStorage")+" "+s.Group:""));
  if(s.Dialogs.Count>0&&Widgets.ButtonText(new Rect(r.width-215,0,175,28),CoopUi.T("Ui.HostConfirmation"))){var dialog=s.Dialogs[0];var window=new Dialog_MessageBox(dialog.Text,dialog.A,()=>Send(BuildingAction.Dialog,x:0,option:dialog.Key),string.IsNullOrEmpty(dialog.B)?null:dialog.B,string.IsNullOrEmpty(dialog.B)?(Action?)null:()=>Send(BuildingAction.Dialog,x:1,option:dialog.Key));if(!string.IsNullOrEmpty(dialog.C)){window.buttonCText=dialog.C;window.buttonCAction=()=>Send(BuildingAction.Dialog,x:2,option:dialog.Key);}Find.WindowStack.Add(window);}
  if(Widgets.ButtonText(new Rect(0,35,150,30),CoopUi.T("Ui.BuildingSettings"))){tab=0;scroll=Vector2.zero;}
  if(s.Storage&&Widgets.ButtonText(new Rect(160,35,150,30),CoopUi.T("Ui.StorageFilters"))){tab=1;scroll=Vector2.zero;}
  if(s.Storage&&Widgets.ButtonText(new Rect(320,35,150,30),CoopUi.T("Ui.Categories"))){tab=2;scroll=Vector2.zero;}
  search=Widgets.TextField(new Rect(0,75,r.width,28),search);float width=r.width-20,y=0;float height=tab==0?Math.Max(250,s.Fields.Count*50+45):tab==1?Math.Max(300,150+s.Filters.Count*35):Math.Max(250,s.Categories.Count*35);
  Widgets.BeginScrollView(new Rect(0,115,r.width,r.height-165),ref scroll,new Rect(0,0,width,height));
  if(tab==0){if(s.Group.Length>0){string group=Input(new Rect(0,y,Math.Max(100,width-160),28),"group",s.Group);if(Widgets.ButtonText(new Rect(width-150,y,140,28),CoopUi.T("Ui.RenameGroup")))Send(BuildingAction.RenameGroup,option:group);y+=45;}if(s.Fields.Count==0)Widgets.Label(new Rect(0,0,width,50),s.Storage?CoopUi.T("Ui.OpenStorageFiltersToConfigure"):CoopUi.T("Ui.NoSupportedSettingsForThis"));foreach(var f in s.Fields){Widgets.Label(new Rect(0,y,width-340,35),Session.Localize(f.Label)+(f.Text.Length>0?" · "+Session.Localize(f.Text):""));if(f.Kind==0){if(Widgets.ButtonText(new Rect(width-260,y,250,30),f.Value==1?CoopUi.T("Ui.On"):CoopUi.T("Ui.Off")))Send(BuildingAction.Setting,f.Key,z:f.Value==1?0:1);}else if(f.Kind==2){if(Widgets.ButtonText(new Rect(width-260,y,250,30),f.Text.Length>0?Session.Localize(f.Text):CoopUi.T("Ui.Choose"))){var list=new List<FloatMenuOption>();foreach(var choice in f.Choices)list.Add(new FloatMenuOption(Session.Localize(choice.Label),()=>Send(BuildingAction.Setting,f.Key,option:choice.Def)));Find.WindowStack.Add(new FloatMenu(list));}}else{bool scaled=f.Key=="temperature"||f.Key=="fuel",hex=f.Key=="light";string initial=hex?f.Value.ToString("X6"):(scaled?f.Value/100f:f.Value).ToString("0.##",CultureInfo.InvariantCulture);string value=Input(new Rect(width-330,y,180,28),f.Key,initial);if(Widgets.ButtonText(new Rect(width-140,y,130,28),CoopUi.T("Ui.Apply"))){int n;if(hex){if(int.TryParse(value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out n))Send(BuildingAction.Setting,f.Key,z:n);}else if(decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out decimal number)&&number>=-1000000&&number<=1000000){n=(int)Math.Round(number*(scaled?100:1));Send(BuildingAction.Setting,f.Key,z:n);}}}y+=50;}}
  else if(tab==1&&s.Storage){if(Widgets.ButtonText(new Rect(0,y,210,30),CoopUi.T("Ui.Priority")+" "+(StoragePriority)s.Priority)){var list=new List<FloatMenuOption>();for(int i=0;i<=5;i++){int n=i;list.Add(new FloatMenuOption(((StoragePriority)i).ToString(),()=>Send(BuildingAction.Priority,z:n)));}Find.WindowStack.Add(new FloatMenu(list));}if(Widgets.ButtonText(new Rect(220,y,130,30),CoopUi.T("Ui.AllowAll")))Send(BuildingAction.AllowAll);if(Widgets.ButtonText(new Rect(360,y,130,30),CoopUi.T("Ui.DisallowAll")))Send(BuildingAction.Clear);if(Widgets.ButtonText(new Rect(500,y,170,30),CoopUi.T("Ui.CopySettings"))){var list=new List<FloatMenuOption>();foreach(var source in s.Sources.Where(c=>c.Key!=key))list.Add(new FloatMenuOption(source.Label,()=>Send(BuildingAction.Copy,option:source.Key)));Find.WindowStack.Add(new FloatMenu(list));}y+=40;
   Range(width,ref y,"HP %",s.HpMin,s.HpMax,BuildingAction.HitPoints);Range(width,ref y,"Quality 0–6",s.QualityMin,s.QualityMax,BuildingAction.Quality);
   foreach(var f in s.Filters.Where(f=>Match(f.Label)||Match(f.Def))){Widgets.Label(new Rect(0,y,width-160,30),(f.Special?CoopUi.T("Ui.Special")+" ":"")+f.Label);if(Widgets.ButtonText(new Rect(width-150,y,140,28),f.Allowed?CoopUi.T("Ui.Allowed"):CoopUi.T("Ui.Forbidden")))Send(f.Special?BuildingAction.Special:BuildingAction.Thing,f.Def,z:f.Allowed?0:1);y+=35;}
  }else if(tab==2&&s.Storage){Widgets.Label(new Rect(0,y,width,35),CoopUi.T("Ui.CategoryControlsChangeItemTypes"));y+=40;foreach(var c in s.Categories.Where(c=>Match(c.Label)||Match(c.Def))){Widgets.Label(new Rect(0,y,width-160,30),c.Label);if(Widgets.ButtonText(new Rect(width-150,y,140,28),c.State==0?CoopUi.T("Ui.Forbidden"):c.State==1?CoopUi.T("Ui.Allowed"):CoopUi.T("Ui.Mixed")))Send(BuildingAction.Category,c.Def,z:c.State==1?0:1);y+=35;}}
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-40,r.width,35),Session.CommandStatus);
 }
 bool Match(string value)=>search.Length==0||value.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0;
 void Range(float width,ref float y,string label,int min,int max,BuildingAction op){Widgets.Label(new Rect(0,y,150,30),label+" · "+min+"–"+max);string a=Input(new Rect(160,y,100,28),label+"min",min.ToString()),b=Input(new Rect(270,y,100,28),label+"max",max.ToString());if(Widgets.ButtonText(new Rect(380,y,110,28),CoopUi.T("Ui.Apply"))&&int.TryParse(a,out int lo)&&int.TryParse(b,out int hi))Send(op,x:lo,z:hi);y+=40;}
}
}
