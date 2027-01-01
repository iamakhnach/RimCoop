using System;
namespace RimCoop.Core {
/// <summary>Squads of one colony: who may order whom. Team 0 means "no squad".</summary>
public static class SquadRules {
 public const int Teams=4;
 static bool Valid(int team)=>team>=0&&team<=Teams;
 /// <summary>A pawn of no squad takes orders from everyone; a squad's pawn only from that squad.</summary>
 public static bool MayOrder(int playerTeam,int pawnTeam)=>pawnTeam==0||pawnTeam==playerTeam;
 /// <summary>Only the host puts players into squads.</summary>
 public static bool MayAssignPlayer(bool host,int team)=>host&&Valid(team);
 /// <summary>The host moves any pawn. A squad member takes a free pawn into the own squad,
 /// or hands an own pawn to another squad or releases it.</summary>
 public static bool MayAssignPawn(bool host,int playerTeam,int pawnTeam,int newTeam)=>
  Valid(newTeam)&&(host||playerTeam>0&&(pawnTeam==playerTeam||pawnTeam==0&&newTeam==playerTeam));
 /// <summary>A chat line that starts with "/t " or "/о " is for the writer's squad only.</summary>
 public static bool TeamChat(string text,out string body){
  foreach(var prefix in new[]{"/t ","/о "})
   if(text.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){body=text.Substring(prefix.Length).Trim();return true;}
  body=text;return false;
 }
}
}
