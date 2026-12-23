using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Squads of the shared colony: which squad each player and each colonist belongs to. Saved with the game, so
/// every peer and a joining player have the same lists; it changes only through the Dialog "Squad" command.
/// The simulation never reads it: the host checks it when it admits an order.
/// </summary>
public sealed class SquadState : GameComponent {
 Dictionary<string,int> players=new Dictionary<string,int>();
 Dictionary<int,int> pawns=new Dictionary<int,int>();

 public SquadState(Game game) {}

 internal static SquadState? Current => Verse.Current.Game?.GetComponent<SquadState>();
 internal int OfPlayer(string name) => players.TryGetValue(name,out int t)?t:0;
 internal int OfPawn(int id) => pawns.TryGetValue(id,out int t)?t:0;
 internal bool AnyPawns => pawns.Count>0;

 internal void SetPlayer(string name,int team) { if(team==0)players.Remove(name); else players[name]=team; }
 internal void SetPawn(int id,int team) { if(team==0)pawns.Remove(id); else pawns[id]=team; }

 public override void ExposeData() {
  Scribe_Collections.Look(ref players,"rimCoopSquadPlayers",LookMode.Value,LookMode.Value);
  Scribe_Collections.Look(ref pawns,"rimCoopSquadPawns",LookMode.Value,LookMode.Value);
  if(Scribe.mode==LoadSaveMode.PostLoadInit){players??=new Dictionary<string,int>();pawns??=new Dictionary<int,int>();}
 }
}

internal static class Squads {
 internal const string PlayerKind="player", PawnKind="pawn";

 static readonly Color[] colors={new Color(0.35f,0.65f,1f),new Color(1f,0.45f,0.35f),new Color(0.45f,0.85f,0.4f),new Color(1f,0.8f,0.25f)};
 internal static Color ColorOf(int team) => team>0&&team<=colors.Length?colors[team-1]:Color.gray;
 internal static string NameOf(int team) => team>0&&team<=colors.Length?CoopUi.T("Squad.Color"+team):CoopUi.T("Squad.None");

 /// <summary>The one colour of a player on the screen: the squad's, else the cursor's own.</summary>
 internal static Color PlayerColor(string name,int cursor) {
  int team=SquadState.Current?.OfPlayer(name)??0;
  return team>0?ColorOf(team):Session.CursorColor((byte)cursor);
 }

 /// <summary>This player's name as the others see it (the host adds a number to a repeated name).</summary>
 internal static string LocalName => Session.Players.FirstOrDefault(p=>p.You)?.Name??Session.PlayerName;

 internal static string? Apply(Intent c) {
  var state=SquadState.Current;
  if(state==null||c.Target<0||c.Target>SquadRules.Teams)return "Invalid value";
  if(c.Stuff==PlayerKind)state.SetPlayer(c.Option,c.Target);
  else if(c.Stuff==PawnKind)state.SetPawn(c.Pawn,c.Target);
  else return "Invalid value";
  return null;
 }

 /// <summary>Host, before an order is queued: why this player may not give it, or null.</summary>
 internal static string? Refusal(Intent c,string player,bool host) {
  var state=SquadState.Current;
  if(state==null)return null;
  int own=state.OfPlayer(player);
  if(c.Action==ActionKind.Dialog&&c.Value==(int)DialogSync.Op.Squad) {
   bool may=c.Stuff==PlayerKind?SquadRules.MayAssignPlayer(host,c.Target)
    :c.Stuff==PawnKind&&SquadRules.MayAssignPawn(host,own,state.OfPawn(c.Pawn),c.Target);
   return may?null:CoopUi.T("Squad.MayNotAssign");
  }
  if(!state.AnyPawns)return null;
  foreach(int id in Ordered(c)) {
   int team=state.OfPawn(id);
   if(SquadRules.MayOrder(own,team))continue;
   var name=(EditAddress.FindThing(id) as Pawn)?.LabelShort??"?";
   return CoopUi.T("Squad.NotYours",name,NameOf(team));
  }
  return null;
 }

 /// <summary>The pawns a command gives an order to (targets of an attack or a rescue do not count).</summary>
 static IEnumerable<int> Ordered(Intent c) {
  switch(c.Action) {
   case ActionKind.Draft: case ActionKind.Move: case ActionKind.Attack: case ActionKind.Stop: case ActionKind.Work:
   case ActionKind.Schedule: case ActionKind.ScheduleBatch: case ActionKind.PawnPolicy: case ActionKind.PawnCare:
   case ActionKind.Ability:
    return new[]{c.Pawn};
   case ActionKind.Area:
    return c.Value==(int)AreaAction.Assign?new[]{c.Pawn}:Array.Empty<int>();
   case ActionKind.FloatOption:
    try{return TargetList.Decode(c.Option).Select(t=>t.Thing).ToArray();}
    catch(System.IO.InvalidDataException){return Array.Empty<int>();}
   case ActionKind.Gizmo: {
    var parts=(c.Option??"").Split('\u001f');
    var list=new List<string>{c.Def};
    // The other objects selected when the button was pressed act too.
    if(parts.Length>3&&parts[3].StartsWith(GizmoInput.SelectionTag,StringComparison.Ordinal))list.AddRange(parts[3].Substring(GizmoInput.SelectionTag.Length).Split('\u001d'));
    else if(parts.Length>4)list.AddRange(parts[4].Split('\u001d'));
    return PawnsAt(list);
   }
   case ActionKind.Edit:
    return PawnsAt(new[]{c.Def});
   case ActionKind.Dialog:
    switch((DialogSync.Op)c.Value) {
     case DialogSync.Op.Job: return Number((c.Option??"").Split('\u001d')[0]);
     case DialogSync.Op.PawnPolicy: return Number(c.Option);
     case DialogSync.Op.PawnName: return new[]{c.Pawn};
     default: return Array.Empty<int>();
    }
   default: return Array.Empty<int>();
  }
 }

 static int[] Number(string text) => int.TryParse(text,out int id)?new[]{id}:Array.Empty<int>();

 static IEnumerable<int> PawnsAt(IEnumerable<string> addresses) {
  foreach(var address in addresses) {
   if(string.IsNullOrEmpty(address))continue;
   var pawn=PawnOf(EditAddress.Resolve(address));
   if(pawn!=null)yield return pawn.thingIDNumber;
  }
 }

 /// <summary>The pawn an object belongs to: the pawn itself, its tracker, its gene or what it wears.</summary>
 static Pawn? PawnOf(object? o) {
  switch(o) {
   case null: return null;
   case Pawn p: return p;
   case Apparel a: return a.Wearer;
   case ThingComp comp: return PawnOf(comp.parent);
   case Thing t: return (t.ParentHolder as Pawn_EquipmentTracker)?.pawn;
   default: return AccessTools.Field(o.GetType(),"pawn")?.GetValue(o) as Pawn;
  }
 }
}

/// <summary>A circle in the squad's colour beside the name of a colonist on the map.</summary>
[HarmonyPatch(typeof(PawnUIOverlay),nameof(PawnUIOverlay.DrawPawnGUIOverlay))]
static class SquadMarkPatch {
 static readonly AccessTools.FieldRef<PawnUIOverlay,Pawn> pawnOf=AccessTools.FieldRefAccess<PawnUIOverlay,Pawn>("pawn");
 static void Postfix(PawnUIOverlay __instance) {
  if(!Session.LockstepInputActive||Event.current.type!=EventType.Repaint)return;
  var pawn=pawnOf(__instance);
  if(pawn==null||!pawn.Spawned||pawn.Map.fogGrid.IsFogged(pawn.Position))return;
  int team=SquadState.Current?.OfPawn(pawn.thingIDNumber)??0;
  if(team==0)return;
  var at=GenMapUI.LabelDrawPosFor(pawn,-0.6f);
  var font=Text.Font;
  Text.Font=GameFont.Tiny;
  float name=Text.CalcSize(pawn.LabelShortCap).x;
  Text.Font=font;
  ModTheme.Dot(new Vector2(at.x-name/2f-10f,at.y+6f),10f,Squads.ColorOf(team));
 }
}

/// <summary>The same circle on the colonist's portrait in the bar at the top of the screen.</summary>
[HarmonyPatch(typeof(ColonistBarColonistDrawer),nameof(ColonistBarColonistDrawer.DrawColonist))]
static class SquadPortraitMarkPatch {
 static void Postfix(Rect rect,Pawn colonist) {
  if(!Session.LockstepInputActive||Event.current.type!=EventType.Repaint||colonist==null)return;
  int team=SquadState.Current?.OfPawn(colonist.thingIDNumber)??0;
  if(team==0)return;
  float size=Mathf.Max(8f,rect.width*0.26f);
  ModTheme.Dot(new Vector2(rect.x+size/2f+2f,rect.y+size/2f+2f),size,Squads.ColorOf(team));
 }
}
}
