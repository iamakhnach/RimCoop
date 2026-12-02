#if RIMCOOP_QA
using System;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
// QA probes for the lockstep clock. Both are opt-in command line flags and only exist in QA builds.
static class QaLockstepSmoke {
 static double next;
 static bool joined;
 public static void Update() {
  LockstepCommandProbe.Update();
  QaGravship.Update();
  if(GenCommandLine.CommandLineArgPassed("rimcoopautohost")) Host();
  if(GenCommandLine.TryGetCommandLineArg("rimcoopautoclient", out string target)) Client(target);
  if(GenCommandLine.CommandLineArgPassed("rimcoopqalobbyhost")) LobbyHost();
 }
 static bool lobbyOpened;
 /// <summary>qa/run.sh --manual: the host opens a lobby in the main menu and shows it; everything after that is done by hand.</summary>
 static void LobbyHost() {
  if(lobbyOpened||Current.ProgramState!=ProgramState.Entry||LongEventHandler.AnyEventNowOrWaiting||Find.WindowStack==null) return;
  lobbyOpened=true;
  if(!Session.Hosting) Session.Host("127.0.0.1",30513,"654321");
  if(!Find.WindowStack.IsOpen<CoopMenuWindow>()) Find.WindowStack.Add(new CoopMenuWindow());
  Log.Message("[RimCoop QA] manual lobby listening on 30513");
 }
 static bool savedProbe;
 static void Host() {
  if(Current.ProgramState!=ProgramState.Playing||Current.Game==null) return;
  if(GenCommandLine.CommandLineArgPassed("rimcoopsaveprobe")&&!savedProbe&&Find.TickManager.TicksGame>300){
   savedProbe=true;
   var map=Find.CurrentMap;
   int filth=System.Linq.Enumerable.Count(map.listerThings.AllThings,t=>t is RimWorld.Filth);
   GameDataSaveLoader.SaveGame("QaProbe");
   Log.Message("[RimCoop QA SAVEPROBE] tick="+Find.TickManager.TicksGame+" things="+map.listerThings.AllThings.Count+" filth="+filth);
  }
  if(!Session.Hosting) { Session.Host("127.0.0.1",30513,"654321"); Log.Message("[RimCoop QA] autohost listening on 30513"); }
  Report("HOST");
 }
 static void Client(string target) {
  if(!joined) {
   if(Current.ProgramState!=ProgramState.Entry) return;
   var parts=target.Split(':');
   if(parts.Length!=3||!int.TryParse(parts[1],out int port)) { Log.Error("[RimCoop QA] bad autoclient target: "+target); joined=true; return; }
   Session.Join(parts[0],port,parts[2]);
   joined=true;
   Log.Message("[RimCoop QA] autoclient joining "+target);
  }
  Report("CLIENT");
 }
 static void Report(string role) {
  double now=Time.realtimeSinceStartup;
  if(now<next) return;
  next=now+5;
  string tick="n/a",speed="n/a";
  try{if(Current.Game!=null){tick=Find.TickManager.TicksGame.ToString();speed=((int)Find.TickManager.CurTimeSpeed).ToString();}}catch{}
  Log.Message("[RimCoop QA LOCKSTEP "+role+"] tick="+tick+" speed="+speed
   +" hosting="+Session.Hosting+" connected="+Session.Connected
   +" native="+Session.NativeClientLoaded+" status="+Session.Status
   +" warning="+Session.SyncWarning);
 }
}
}
#endif
