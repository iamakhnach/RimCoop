using System.Linq;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>Who is in which squad. The host puts players in; a row of buttons per player and per colonist.</summary>
public sealed class SquadWindow : Window {
 Vector2 scroll;
 const float Row=32f, Button=44f;

 public SquadWindow() { doCloseX=true; draggable=true; preventCameraMotion=false; closeOnClickedOutside=false; absorbInputAroundWindow=false; }
 public override Vector2 InitialSize => new Vector2(620f,560f);

 public override void DoWindowContents(Rect rect) {
  var state=SquadState.Current;
  if(state==null||!Session.LockstepInputActive){Close();return;}
  Text.Font=GameFont.Medium;
  Widgets.Label(new Rect(0f,0f,rect.width,32f),CoopUi.T("Squad.Title"));
  Text.Font=GameFont.Small;
  float hint=Text.CalcHeight(CoopUi.T("Squad.Hint"),rect.width);
  Widgets.Label(new Rect(0f,36f,rect.width,hint),CoopUi.T("Squad.Hint"));
  var players=Session.Players.ToList();
  var pawns=PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction
   .Where(p=>p.RaceProps.Humanlike&&!p.Dead).OrderBy(p=>p.thingIDNumber).ToList();
  var area=new Rect(0f,44f+hint,rect.width,rect.height-44f-hint);
  var view=new Rect(0f,0f,area.width-18f,(players.Count+pawns.Count+2)*Row);
  Widgets.BeginScrollView(area,ref scroll,view);
  float y=0f;
  Widgets.Label(new Rect(0f,y+6f,view.width,Row),CoopUi.T("Squad.Players")); y+=Row;
  string me=Squads.LocalName;
  int own=state.OfPlayer(me);
  foreach(var player in players) {
   int team=state.OfPlayer(player.Name);
   string name=player.Name+(player.You?" "+CoopUi.T("You"):"");
   int picked=Line(y,view.width,name,team,t=>SquadRules.MayAssignPlayer(Session.Hosting,t));
   if(picked>=0)DialogSync.SubmitSquad(Squads.PlayerKind,0,player.Name,picked);
   y+=Row;
  }
  Widgets.Label(new Rect(0f,y+6f,view.width,Row),CoopUi.T("Squad.Colonists")); y+=Row;
  foreach(var pawn in pawns) {
   int team=state.OfPawn(pawn.thingIDNumber);
   int picked=Line(y,view.width,pawn.LabelShortCap,team,t=>SquadRules.MayAssignPawn(Session.Hosting,own,team,t));
   if(picked>=0)DialogSync.SubmitSquad(Squads.PawnKind,pawn.thingIDNumber,"",picked);
   y+=Row;
  }
  Widgets.EndScrollView();
 }

 /// <returns>The squad clicked, or -1.</returns>
 static int Line(float y,float width,string name,int team,System.Func<int,bool> may) {
  float buttons=(SquadRules.Teams+1)*(Button+4f);
  var label=new Rect(8f,y+5f,width-buttons-16f,Row);
  GUI.color=team==0?Color.white:Squads.ColorOf(team);
  Widgets.Label(label,name.Truncate(label.width));
  GUI.color=Color.white;
  int picked=-1;
  float x=width-buttons;
  for(int t=0;t<=SquadRules.Teams;t++) {
   var at=new Rect(x,y+2f,Button,Row-4f);
   if(t==team)Widgets.DrawBoxSolid(at.ExpandedBy(2f),Squads.ColorOf(t));
   bool allowed=t!=team&&may(t);
   GUI.color=allowed||t==team?Color.white:new Color(1f,1f,1f,0.35f);
   if(Widgets.ButtonText(at,t==0?"—":t.ToString(),active:allowed)&&allowed)picked=t;
   GUI.color=Color.white;
   x+=Button+4f;
  }
  return picked;
 }
}
}
