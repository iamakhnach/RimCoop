using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class PolicyEditorWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";string key="",name="",search="",drug="";bool creating;Vector2 scroll;float nextRefresh;readonly Dictionary<string,string> fields=new Dictionary<string,string>();
 public PolicyEditorWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1050,UI.screenWidth-30),Math.Min(760,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map&&Session.View.CanBuild;
 void Send(PolicyEditAction op,string stuff="",int x=0,int z=0,string option=""){if(Current()){Session.SendOrder(ActionKind.PolicyEdit,0,x:x,z:z,value:(int)op,def:key,stuff:stuff,mapId:map,option:option);nextRefresh=Time.realtimeSinceStartup+3;}}
 void Select(string value){key=value;name="";drug="";fields.Clear();scroll=Vector2.zero;Send(PolicyEditAction.Inspect);}
 void Numeric(Rect row,string id,string label,float current,int multiplier,PolicyEditAction op,int x,string stuff=""){if(!fields.TryGetValue(id,out string value))value=current.ToString("0.##",CultureInfo.InvariantCulture);Widgets.Label(new Rect(row.x,row.y,230,30),label);value=Widgets.TextField(new Rect(row.x+235,row.y,140,28),value);fields[id]=value;if(Widgets.ButtonText(new Rect(row.x+380,row.y,100,28),"Apply")&&float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float n)&&!float.IsNaN(n)&&!float.IsInfinity(n)&&Math.Abs(n)<=1000000){Send(op,stuff,x,(int)Math.Round(n*multiplier));}}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),"Colony policy editor");if(!Current()){Widgets.Label(new Rect(0,40,r.width,60),"World changed or colony editing disabled. Reopen policies.");return;}
  var catalog=Session.Policies;if(catalog?.Scope!=scope||catalog.Map!=map){Widgets.Label(new Rect(0,40,r.width,50),"Waiting for policy catalogue…");return;}
  if(Widgets.ButtonText(new Rect(0,35,330,30),catalog.Choices.FirstOrDefault(p=>p.Key==key)?.Label??"Select policy")){var menu=new List<FloatMenuOption>();foreach(var p in catalog.Choices)menu.Add(new FloatMenuOption((p.Kind==0?"Food · ":p.Kind==1?"Apparel · ":"Drugs · ")+p.Label,()=>Select(p.Key)));Find.WindowStack.Add(new FloatMenu(menu));}
  if(Widgets.ButtonText(new Rect(340,35,100,30),"New")){var menu=new List<FloatMenuOption>();for(int i=0;i<3;i++){int kind=i;menu.Add(new FloatMenuOption(i==0?"Food policy":i==1?"Apparel policy":"Drug policy",()=>{creating=true;Session.PolicyEditor=null;Send(PolicyEditAction.Create,x:kind);}));}Find.WindowStack.Add(new FloatMenu(menu));}
  var state=Session.PolicyEditor;if(creating&&state?.Scope==scope&&state.Map==map){creating=false;key=state.Key;name=state.Label;drug="";fields.Clear();}
  if(state?.Scope!=scope||state.Map!=map||state.Key!=key){if(key.Length>0&&Time.realtimeSinceStartup>=nextRefresh)Send(PolicyEditAction.Inspect);Widgets.Label(new Rect(0,85,r.width,50),creating?"Creating native policy…":"Choose a policy to edit.");return;}
  if(Time.realtimeSinceStartup>=nextRefresh)Send(PolicyEditAction.Inspect);
  if(name.Length==0)name=state.Label;name=Widgets.TextField(new Rect(0,75,330,28),name);if(Widgets.ButtonText(new Rect(340,75,100,28),"Rename"))Send(PolicyEditAction.Rename,option:name);
  if(Widgets.ButtonText(new Rect(450,35,150,30),state.Default?"Default policy":"Make default"))Send(PolicyEditAction.Default);
  if(Widgets.ButtonText(new Rect(610,35,150,30),"Copy from…")){var menu=new List<FloatMenuOption>();foreach(var p in catalog.Choices.Where(p=>p.Kind==state.Kind&&p.Key!=key))menu.Add(new FloatMenuOption(p.Label,()=>{fields.Clear();Send(PolicyEditAction.Copy,option:p.Key);}));Find.WindowStack.Add(new FloatMenu(menu));}
  if(Widgets.ButtonText(new Rect(770,35,105,30),"Delete")){Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("Delete policy '"+state.Label+"'? Native rules prevent deletion while it is assigned.",()=>{Send(PolicyEditAction.Delete);Session.PolicyEditor=null;key="";name="";}));}
  search=Widgets.TextField(new Rect(0,115,r.width,28),search);float width=r.width-20,y=0;var area=new Rect(0,155,r.width,r.height-205);float height=state.Kind==2?Math.Max(500,state.Drugs.Count*38+400):Math.Max(220,state.Filters.Count*34+160);Widgets.BeginScrollView(area,ref scroll,new Rect(0,0,width,height));
  if(state.Kind!=2){if(Widgets.ButtonText(new Rect(0,y,150,28),"Allow all"))Send(PolicyEditAction.AllowAll);if(Widgets.ButtonText(new Rect(160,y,150,28),"Disallow all"))Send(PolicyEditAction.Clear);y+=38;
   if(state.Kind==1){Widgets.Label(new Rect(0,y,140,30),"Hit points %");Range(new Rect(145,y,500,30),"hp",(int)Math.Round(state.HpMin*100),(int)Math.Round(state.HpMax*100),PolicyEditAction.HitPoints);y+=35;Widgets.Label(new Rect(0,y,140,30),"Quality 0–6");Range(new Rect(145,y,500,30),"quality",state.QualityMin,state.QualityMax,PolicyEditAction.Quality);y+=40;}
   foreach(var f in state.Filters.Where(f=>search.Length==0||f.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)){Widgets.Label(new Rect(0,y,width-140,30),(f.Special?"Special · ":"")+f.Label);if(Widgets.ButtonText(new Rect(width-135,y,130,28),f.Allowed?"Allowed":"Forbidden"))Send(f.Special?PolicyEditAction.Special:PolicyEditAction.Thing,stuff:f.Def,x:f.Allowed?0:1);y+=34;}
  }else{
   foreach(var d in state.Drugs.Where(d=>search.Length==0||d.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)){if(Widgets.ButtonText(new Rect(0,y,width,30),d.Label+(drug==d.Def?" · editing":""))){drug=d.Def;fields.Clear();}y+=38;if(drug!=d.Def)continue;
    string[] labels={"For addiction","For recreation","Scheduled"};bool[] flags={d.Addiction,d.Joy,d.Scheduled};for(int i=0;i<3;i++){int field=i;if(i==0&&!d.CanAddiction||i==1&&!d.CanJoy)continue;if(Widgets.ButtonText(new Rect(i*180,y,175,28),labels[i]+": "+(flags[i]?"on":"off")))Send(PolicyEditAction.Drug,d.Def,field,flags[i]?0:1);}y+=38;
    Numeric(new Rect(0,y,width,30),d.Def+"inventory","Carry in inventory (0–"+d.MaxInventory+")",d.Inventory,1,PolicyEditAction.Drug,3,d.Def);y+=35;
    Numeric(new Rect(0,y,width,30),d.Def+"days","Every N days (0.1–25)",d.Days,100,PolicyEditAction.Drug,4,d.Def);y+=35;
    Numeric(new Rect(0,y,width,30),d.Def+"mood","Only below mood %",d.Mood*100,1,PolicyEditAction.Drug,5,d.Def);y+=35;
    Numeric(new Rect(0,y,width,30),d.Def+"joy","Only below recreation %",d.Recreation*100,1,PolicyEditAction.Drug,6,d.Def);y+=45;
   }
  }
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-40,r.width,35),Session.CommandStatus);
 }
 void Range(Rect r,string id,int min,int max,PolicyEditAction op){if(!fields.ContainsKey(id+"min"))fields[id+"min"]=min.ToString();if(!fields.ContainsKey(id+"max"))fields[id+"max"]=max.ToString();fields[id+"min"]=Widgets.TextField(new Rect(r.x,r.y,90,28),fields[id+"min"]);fields[id+"max"]=Widgets.TextField(new Rect(r.x+100,r.y,90,28),fields[id+"max"]);if(Widgets.ButtonText(new Rect(r.x+200,r.y,100,28),"Apply")&&int.TryParse(fields[id+"min"],out int a)&&int.TryParse(fields[id+"max"],out int b))Send(op,x:a,z:b);}
}
}
