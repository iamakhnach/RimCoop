using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Who is in which squad: a card per squad, then a row per player and per colonist with a circle per squad.
/// The window leaves the map usable, so the colonists selected there can be moved together.
/// </summary>
public sealed class SquadWindow : Window {
 Vector2 scroll;
 const float Row=44f, Chip=30f, CardHeight=86f, Gap=8f;

 public SquadWindow() { doCloseX=true; draggable=true; preventCameraMotion=false; closeOnClickedOutside=false; absorbInputAroundWindow=false; }
 public override Vector2 InitialSize => new Vector2(700f,Mathf.Min(560f,UI.screenHeight-60f));

 /// <summary>The window is as tall as its rows need, up to the screen.</summary>
 void Fit(float content) {
  float height=Mathf.Ceil(Mathf.Min(content+2f*Margin,UI.screenHeight-60f));
  if(Mathf.Abs(windowRect.height-height)<1f)return;
  windowRect.height=height;
  windowRect.y=Mathf.Clamp(windowRect.y,0f,UI.screenHeight-height);
 }

 public override void DoWindowContents(Rect rect) {
  var state=SquadState.Current;
  if(state==null||!Session.LockstepInputActive){Close();return;}
  var players=Session.Players.ToList();
  var pawns=PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction
   .Where(p=>p.RaceProps.Humanlike&&!p.Dead).OrderBy(p=>p.thingIDNumber).ToList();
  string me=Squads.LocalName;
  int own=state.OfPlayer(me);
  bool host=Session.Hosting;

  Text.Font=GameFont.Medium;
  Widgets.Label(new Rect(0f,0f,rect.width,32f),CoopUi.T("Squad.Title"));
  Text.Font=GameFont.Small;
  if(own>0)ModTheme.Dot(new Vector2(8f,45f),14f,Squads.ColorOf(own));
  Widgets.Label(new Rect(own>0?22f:0f,34f,rect.width,24f),own>0?CoopUi.T("Squad.You",Squads.NameOf(own)):CoopUi.T("Squad.YouNone"));

  float y=62f, card=(rect.width-Gap*(SquadRules.Teams-1))/SquadRules.Teams;
  for(int team=1;team<=SquadRules.Teams;team++)
   Card(new Rect((team-1)*(card+Gap),y,card,CardHeight),team,team==own,
    players.Where(p=>state.OfPlayer(p.Name)==team).Select(p=>p.Name).ToList(),pawns.Count(p=>state.OfPawn(p.thingIDNumber)==team));
  y+=CardHeight+Gap;

  string hint=CoopUi.T(host?"Squad.HintHost":"Squad.HintGuest");
  float height=Text.CalcHeight(hint,rect.width);
  GUI.color=CoopUi.Subtle;
  Widgets.Label(new Rect(0f,y,rect.width,height),hint);
  GUI.color=Color.white;
  y+=height+Gap;

  // The colonists selected on the map, moved together.
  var selected=Find.Selector.SelectedPawns.Where(pawns.Contains).ToList();
  if(selected.Count>0) {
   var bar=new Rect(0f,y,rect.width,Row);
   CoopUi.Panel(bar);
   Text.Anchor=TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(10f,y,rect.width/2f,Row),CoopUi.T("Squad.Selected",selected.Count));
   Text.Anchor=TextAnchor.UpperLeft;
   bool May(int t,Pawn p)=>SquadRules.MayAssignPawn(host,own,state.OfPawn(p.thingIDNumber),t);
   int to=Chips(rect.width-10f,y,-1,t=>selected.Any(p=>state.OfPawn(p.thingIDNumber)!=t&&May(t,p)));
   if(to>=0)foreach(var p in selected.Where(p=>state.OfPawn(p.thingIDNumber)!=to&&May(to,p)))
    DialogSync.SubmitSquad(Squads.PawnKind,p.thingIDNumber,"",to);
   y+=Row+Gap;
  }

  float rows=(players.Count+pawns.Count)*Row+2f*30f+Gap;
  if(Event.current.type==EventType.Layout)Fit(y+rows);
  var area=new Rect(0f,y,rect.width,rect.height-y);
  var view=new Rect(0f,0f,area.width-(rows>area.height+1f?18f:0f),rows);
  Widgets.BeginScrollView(area,ref scroll,view);
  float at=0f;
  CoopUi.CardTitle(new Rect(-CoopUi.CardPad,at,view.width+2f*CoopUi.CardPad,30f),CoopUi.T("Squad.Players")); at+=30f;
  foreach(var player in players) {
   int team=state.OfPlayer(player.Name);
   Line(at,view.width,team,player.Name+(player.You?" "+CoopUi.T("You"):""),26f);
   ModTheme.Dot(new Vector2(20f,at+Row/2f),14f,Squads.ColorOf(team));
   int picked=Chips(view.width-6f,at,team,t=>SquadRules.MayAssignPlayer(host,t));
   if(picked>=0)DialogSync.SubmitSquad(Squads.PlayerKind,0,player.Name,picked);
   at+=Row;
  }
  at+=Gap;
  CoopUi.CardTitle(new Rect(-CoopUi.CardPad,at,view.width+2f*CoopUi.CardPad,30f),CoopUi.T("Squad.Colonists")); at+=30f;
  foreach(var pawn in pawns) {
   int team=state.OfPawn(pawn.thingIDNumber);
   Line(at,view.width,team,pawn.LabelShortCap,48f);
   // Head and shoulders, so that colonists can be told apart at this size.
   GUI.DrawTexture(new Rect(8f,at+1f,Row-2f,Row-2f),PortraitsCache.Get(pawn,new Vector2(96f,96f),Rot4.South,new Vector3(0f,0f,0.3f),1.8f));
   int picked=Chips(view.width-6f,at,team,t=>SquadRules.MayAssignPawn(host,own,team,t));
   // A squad member's two everyday actions, said in words.
   if(!host&&own>0&&(team==0||team==own)) {
    var button=new Rect(view.width-6f-(SquadRules.Teams+1)*(Chip+6f)-128f,at+4f,118f,Row-8f);
    if(CoopUi.SecondaryButton(button,CoopUi.T(team==0?"Squad.Take":"Squad.Release")))picked=team==0?own:0;
   }
   if(picked>=0)DialogSync.SubmitSquad(Squads.PawnKind,pawn.thingIDNumber,"",picked);
   at+=Row;
  }
  Widgets.EndScrollView();
 }

 static void Card(Rect r,int team,bool mine,List<string> players,int colonists) {
  var color=Squads.ColorOf(team);
  Widgets.DrawBoxSolid(r,new Color(color.r,color.g,color.b,mine?0.22f:0.10f));
  Widgets.DrawBoxSolid(new Rect(r.x,r.y,r.width,4f),color);
  ModTheme.Dot(new Vector2(r.x+15f,r.y+20f),14f,color);
  Widgets.Label(new Rect(r.x+28f,r.y+9f,r.width-32f,24f),Squads.NameOf(team).Truncate(r.width-32f));
  string names=players.Count==0?CoopUi.T("Squad.Empty"):string.Join(", ",players);
  Widgets.Label(new Rect(r.x+8f,r.y+34f,r.width-12f,24f),names.Truncate(r.width-12f));
  GUI.color=CoopUi.Subtle;
  Widgets.Label(new Rect(r.x+8f,r.y+58f,r.width-12f,24f),CoopUi.T("Squad.Count",colonists));
  GUI.color=Color.white;
  if(players.Count>0)TooltipHandler.TipRegion(r,string.Join("\n",players));
 }

 /// <summary>The background of a row, striped in the squad's colour, and its name.</summary>
 static void Line(float y,float width,int team,string name,float indent) {
  var row=new Rect(0f,y+1f,width,Row-2f);
  Widgets.DrawBoxSolid(row,new Color(0f,0f,0f,0.22f));
  if(team>0){var tint=Squads.ColorOf(team);tint.a=0.10f;Widgets.DrawBoxSolid(row,tint);}
  if(team>0)Widgets.DrawBoxSolid(new Rect(0f,row.y,4f,row.height),Squads.ColorOf(team));
  Text.Anchor=TextAnchor.MiddleLeft;
  float x=indent+10f, room=width-x-(SquadRules.Teams+1)*(Chip+6f)-140f;
  Widgets.Label(new Rect(x,y,room,Row),name.Truncate(room));
  Text.Anchor=TextAnchor.UpperLeft;
 }

 /// <summary>"No squad" and a circle per squad, ending at <paramref name="right"/>.</summary>
 /// <returns>The squad clicked, or -1.</returns>
 static int Chips(float right,float y,int current,System.Func<int,bool> may) {
  int picked=-1;
  float x=right-(SquadRules.Teams+1)*(Chip+6f)+6f;
  for(int t=0;t<=SquadRules.Teams;t++,x+=Chip+6f) {
   var at=new Rect(x,y+(Row-Chip)/2f,Chip,Chip);
   bool chosen=t==current, allowed=!chosen&&may(t);
   var color=Squads.ColorOf(t);
   color.a=chosen||allowed?1f:0.25f;
   if(chosen)ModTheme.Dot(at.center,26f,Color.white);
   else if(allowed&&Mouse.IsOver(at))ModTheme.Dot(at.center,24f,new Color(1f,1f,1f,0.5f));
   ModTheme.Dot(at.center,chosen?19f:18f,color);
   if(t==0) {
    Text.Anchor=TextAnchor.MiddleCenter;
    GUI.color=new Color(1f,1f,1f,color.a);
    Widgets.Label(at,"—");
    GUI.color=Color.white;
    Text.Anchor=TextAnchor.UpperLeft;
   }
   TooltipHandler.TipRegion(at,Squads.NameOf(t));
   if(allowed&&Widgets.ButtonInvisible(at))picked=t;
  }
  return picked;
 }
}
}
