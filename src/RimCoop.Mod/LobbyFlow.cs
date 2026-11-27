using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Globalization;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Frame=RimCoop.Core.Frame;

namespace RimCoop {
public static partial class Session {
 static bool lobbyActive,lobbyExpanded;static double nextLobbyFeed;static string lobbyPhase="Lobby open",selectedSave="";static string lobbyInput="",lobbyAddress="",lobbyCode="";static int lobbyPort;
 static readonly List<LobbyUiField> worldSetupFields=new List<LobbyUiField>();
 static readonly List<LobbyLine> lobbyChat=new List<LobbyLine>();
 public static LobbyState? Lobby;
 public static bool LobbyActive=>lobbyActive;
 public static string LobbyInput{get=>lobbyInput;set=>lobbyInput=(value??"").Length>300?(value??"").Substring(0,300):(value??"");}
 static string ClipLobby(string? value,int max=1800){if(string.IsNullOrEmpty(value))return "";string s=value!;return s.Length>max?s.Substring(0,max)+"…":s;}
 static string FieldValue(object? target,string name){if(target==null)return "";try{return AccessTools.Field(target.GetType(),name)?.GetValue(target)?.ToString()??"";}catch{return "";}}
 static string ScenarioName(){try{return Find.Scenario?.name??"";}catch{return "";}}
 static IEnumerable<FieldInfo> InstanceFields(Type type){for(var t=type;t!=null;t=t.BaseType)foreach(var f in t.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))if(!f.IsStatic&&!f.IsInitOnly&&!f.IsLiteral)yield return f;}
 static string? MirrorFieldValue(FieldInfo field,object? value){Type t=field.FieldType;if(value==null)return "";if(t==typeof(string)||t==typeof(bool)||t==typeof(int)||t==typeof(float)||t==typeof(double)||t.IsEnum)return Convert.ToString(value,CultureInfo.InvariantCulture);if(t==typeof(Vector2)){var v=(Vector2)value;return v.x.ToString("R",CultureInfo.InvariantCulture)+","+v.y.ToString("R",CultureInfo.InvariantCulture);}if(typeof(Def).IsAssignableFrom(t))return (value as Def)?.defName;if(typeof(Pawn).IsAssignableFrom(t))return SetupMirror.PawnRef(value as Pawn);if(typeof(Ideo).IsAssignableFrom(t))return value is Ideo ideo?"#i"+ideo.id:"";if(t==typeof(Scenario)){var scenario=(Scenario)value;return scenario.name+"\t"+scenario.fileName;}if(t.IsGenericType&&typeof(System.Collections.IEnumerable).IsAssignableFrom(t)){var item=t.GetGenericArguments()[0];if(typeof(Def).IsAssignableFrom(item)){var values=new List<string>();foreach(object? element in (System.Collections.IEnumerable)value)if(element is Def def)values.Add(def.defName);return string.Join("\n",values);}}return null;}
 static void CapturePageFields(object page,LobbyState state)=>CaptureFields(page,state.UiFields);
 /// <summary>A window's simple fields (and the difficulty values in it) for the guests' copy of the window.</summary>
 internal static void CaptureFields(object page,List<LobbyUiField> list){var state=new{UiFields=list};foreach(var field in InstanceFields(page.GetType())){if(state.UiFields.Count>=128)break;if(field.Name.IndexOf("scroll",StringComparison.OrdinalIgnoreCase)>=0||field.DeclaringType==typeof(Window))continue;try{var raw=field.GetValue(page);var value=MirrorFieldValue(field,raw);if(value!=null)state.UiFields.Add(new LobbyUiField{Name=field.Name,Type=field.FieldType.FullName??field.FieldType.Name,Value=value.Length>2048?value.Substring(0,2048):value});if(field.Name=="difficultyValues"&&raw!=null)foreach(var child in InstanceFields(raw.GetType())){if(state.UiFields.Count>=128)break;var nested=MirrorFieldValue(child,child.GetValue(raw));if(nested!=null)state.UiFields.Add(new LobbyUiField{Name=field.Name+"."+child.Name,Type=child.FieldType.FullName??child.FieldType.Name,Value=nested.Length>2048?nested.Substring(0,2048):nested});}}catch{}}}
 static LobbyState CaptureLobby(){var s=new LobbyState{Phase=lobbyPhase,Save=selectedSave,Players=guests.Count+1,Address=lobbyAddress,Port=lobbyPort,Code=lobbyCode};var game=Current.Game;if(game!=null){s.Scenario=ScenarioValue(game.Scenario);var storyteller=game.storyteller;if(storyteller!=null){s.Storyteller=storyteller.def?.defName??"";s.Difficulty=storyteller.difficultyDef?.defName??"";}if(game.InitData!=null){s.MapSize=game.InitData.mapSize;s.StartingTile=(int)game.InitData.startingTile;}}var windows=Find.WindowStack?.Windows;var page=windows?.LastOrDefault(w=>w is Page);if(page!=null){string name=page.GetType().Name;s.PageType=page.GetType().FullName??"";s.Page=ClipLobby(AccessTools.Property(page.GetType(),"PageTitle")?.GetValue(page,null)?.ToString()??name,180);CapturePageFields(page,s);if(name=="Page_SelectScenario"){var selected=AccessTools.Field(page.GetType(),"curScen")?.GetValue(page) as Scenario;if(selected!=null)s.Scenario=ScenarioValue(selected);}if(name=="Page_CreateWorldParams"){worldSetupFields.Clear();worldSetupFields.AddRange(s.UiFields.Select(f=>new LobbyUiField{Name=f.Name,Type=f.Type,Value=f.Value}));}var details=new List<string>();
   if(name=="Page_SelectScenario"){object? chosen=AccessTools.Field(page.GetType(),"curScen")?.GetValue(page);string scenario=chosen==null?"not selected":AccessTools.Field(chosen.GetType(),"name")?.GetValue(chosen)?.ToString()??AccessTools.Property(chosen.GetType(),"name")?.GetValue(chosen,null)?.ToString()??chosen.GetType().Name;details.Add("Scenario: "+ClipLobby(scenario,300));details.Add("Discuss the scenario and starting rules in chat.");}
   if(name=="Page_SelectStoryteller"){details.Add("Storyteller: "+FieldValue(page,"storyteller"));details.Add("Difficulty: "+FieldValue(page,"difficulty"));}
   if(name=="Page_CreateWorldParams"){foreach(var field in new[]{"seedString","planetCoverage","rainfall","temperature","population","landmarkDensity","pollution"}){string value=FieldValue(page,field);if(value.Length>0)details.Add(field+": "+ClipLobby(value,120));}}
   if(name=="Page_SelectStartingSite"){var init=Find.GameInitData;if(init!=null){details.Add("Map size: "+init.mapSize);details.Add("Starting tile: "+init.startingTile);}}
   if(name=="Page_ConfigureStartingPawns"){var init=Find.GameInitData;if(init!=null)details.Add("Starting pawns: "+init.startingPawnCount);}
   if(name=="Page_ConfigureIdeo"||name=="Page_ConfigureFluidIdeo")details.Add("Ideology setup is open on the host.");
   if(details.Count==0){string scenario=ScenarioName();if(scenario.Length>0)details.Add("Scenario: "+scenario);var init=Find.GameInitData;if(init!=null&&init.mapSize>0)details.Add("Map size: "+init.mapSize);}
   s.Summary=ClipLobby(string.Join("\n",details),1800);
  }else{s.Page="Lobby";s.Summary="Waiting for the host to choose new game or load a save.";}
  s.WorldFields.AddRange(worldSetupFields.Select(f=>new LobbyUiField{Name=f.Name,Type=f.Type,Value=f.Value}));
  s.Busy=LoadingScreen.HostBusy(selectedSave);s.Marks=HostMarks();if(s.PageType.Length==0)s.Saves=SavesText();if(!LongEventHandler.AnyEventNowOrWaiting)try{SetupMirror.CaptureHost(s,page);}catch(Exception e){var where=(e.StackTrace??"").Split('\n').Take(3).Select(l=>l.Trim());Log.WarningOnce("[RimCoop] Could not describe the setup for guests (the guest sees a plain lobby): "+e.Message+" at "+string.Join(" <- ",where),0x52435350);}
  s.Chat.AddRange(lobbyChat.Skip(Math.Max(0,lobbyChat.Count-64)));return s;
 }
 static string ScenarioValue(Scenario? scenario)=>scenario==null?"":scenario.name+"\t"+scenario.fileName;
 static void AddLobbyLine(string author,string text){text=new string((text??"").Where(c=>!char.IsControl(c)||c=='\n').ToArray()).Trim();if(text.Length==0)return;if(text.Length>300)text=text.Substring(0,300);lobbyChat.Add(new LobbyLine{Author=ClipLobby(author,80),Text=text});if(lobbyChat.Count>64)lobbyChat.RemoveRange(0,lobbyChat.Count-64);}
 public static void SendLobbyChat(string text){text=(text??"").Trim();if(text.Length==0)return;if(text.Length>300)text=text.Substring(0,300);if(Hosting&&lobbyActive)AddLobbyLine(PlayerName,text);else if(Connected&&Lobby!=null)client!.Send(Kind.LobbyChat,LobbyWire.Chat(text));}
 static string savesText="";static double savesAt=-100;
 /// <summary>Host: the saves list for the guests' copy of the lobby ("name\tdate" lines), read at most every 5 s.</summary>
 static string SavesText(){double now=Time.realtimeSinceStartup;if(now-savesAt<5)return savesText;savesAt=now;try{var sb=new System.Text.StringBuilder();foreach(var f in GenFilePaths.AllSavedGameFiles.OrderByDescending(f=>f.LastWriteTimeUtc).Take(100)){string line=Path.GetFileNameWithoutExtension(f.Name).Replace('\t',' ').Replace('\n',' ')+"\t"+f.LastWriteTime.ToString("g")+"\n";if(sb.Length+line.Length>11000)break;sb.Append(line);}savesText=sb.ToString();}catch{savesText="";}return savesText;}
 public static List<string> LobbySaves()=>GenFilePaths.AllSavedGameFiles.OrderByDescending(f=>f.LastWriteTimeUtc).Take(100).Select(f=>Path.GetFileNameWithoutExtension(f.Name)).ToList();
 public static void CreateNewLobbyGame(){if(!Hosting||!lobbyActive||Current.ProgramState!=ProgramState.Entry)return;selectedSave="";lobbyPhase="Host configuring a new colony";try{Find.WindowStack.Add(new Page_SelectScenario());}catch(Exception e){lobbyPhase="Could not open new game setup: "+e.GetBaseException().Message;Log.Error("[RimCoop] Cannot open scenario selection: "+e);}}
 public static void SelectLobbySave(string name){if(!Hosting||!lobbyActive)return;if(!LobbySaves().Contains(name,StringComparer.Ordinal))return;selectedSave=name;lobbyPhase="Save selected; waiting for host to load it";}
 public static void LoadLobbySave(){if(!Hosting||!lobbyActive||selectedSave.Length==0)return;if(!LobbySaves().Contains(selectedSave,StringComparer.Ordinal)){lobbyPhase="Selected save is no longer available";selectedSave="";return;}string save=selectedSave;lobbyPhase="Loading save: "+save;try{GameDataSaveLoader.LoadGame(save);}catch(Exception e){lobbyPhase="Could not load save: "+e.GetBaseException().Message;}}
 static void PumpLobby(){
  while(server!.Poll(out var peer)){if(guests.Count>=8)peer.Dispose();else{guests.Add(peer);checkpointWaiting.Add(peer);ledgers[peer]=new CommandLedger(Guid.NewGuid().ToString("N"));publishers[peer]=new MapPublisher();}}
  foreach(var peer in guests.ToArray()){if(!peer.Connected){guests.Remove(peer);ledgers.Remove(peer);publishers.Remove(peer);continue;}try{int budget=32;while(budget-->0&&peer.Poll(out var frame)){if(frame.Kind==Kind.Ping){if(frame.Payload.Length!=0)peer.Dispose();}else if(HostHandleProfile(peer,frame)){}else if(HostHandleCursor(peer,frame)){}else if(HostHandleLobbyScreen(peer,frame)){}else if(HostHandleLobbyStatus(peer,frame)){}else if(frame.Kind==Kind.LobbyChat){string text=LobbyWire.Chat(frame.Payload);if(text.Length>0)AddLobbyLine(NameOf(peer),text);}else peer.Dispose();}}catch{peer.Dispose();}}
  double now=Time.realtimeSinceStartup;if(now>=nextHostPing){nextHostPing=now+5;foreach(var peer in guests)peer.Send(Kind.Ping,Array.Empty<byte>());}HostSendRoster();if(now>=nextLobbyFeed){nextLobbyFeed=now+0.5;Lobby=CaptureLobby();byte[] payload=LobbyWire.Encode(Lobby);foreach(var peer in guests)peer.Send(Kind.LobbyState,payload);if(!LongEventHandler.AnyEventNowOrWaiting)try{SetupMirror.HostSendBlobs(guests);}catch(Exception e){Log.ErrorOnce("[RimCoop] Could not send the setup to guests: "+e.Message,0x52435351);}}
  LobbyScreenPump();
  UpdateHostBar();
 }
 /// <summary>Host, while a setup page is open: the small co-op bar in the screen's top-right corner (Window_HostSetupBar).</summary>
 internal static void UpdateHostBar(){
  bool want=lobbyActive&&Hosting&&Current.ProgramState==ProgramState.Entry&&Find.WindowStack!=null&&Find.WindowStack.Windows.Any(w=>w is Page);
  bool open=Find.WindowStack!=null&&Find.WindowStack.IsOpen<Window_HostSetupBar>();
  if(want&&!open)Find.WindowStack!.Add(new Window_HostSetupBar());
  else if(!want&&open)Find.WindowStack!.TryRemove(typeof(Window_HostSetupBar),false);
 }
 internal static bool HostBarExpanded=>lobbyExpanded;
 /// <summary>The host bar's contents: players, sharing the screen, the invitation, the guests' planets, the chat.</summary>
 internal static void DrawHostBar(Rect r){
  var s=Lobby??CaptureLobby();
  float y=r.y;
  if(Widgets.ButtonText(new Rect(r.x,y,r.width,28),CoopUi.T(lobbyExpanded?"OverlayHide":"OverlayShow",Players.Count)))lobbyExpanded=!lobbyExpanded;
  y+=32;
  if(guests.Count>0){var share=new Rect(r.x,y,r.width,26);GUI.color=ShareSetupScreen?CoopUi.Good:CoopUi.Subtle;if(Widgets.ButtonText(share,CoopUi.T(ShareSetupScreen?"ScreenShared":"ScreenHidden")))ShareSetupScreen=!ShareSetupScreen;GUI.color=Color.white;TooltipHandler.TipRegion(share,CoopUi.T("ScreenShareTip"));y+=30;}
  Text.Font=GameFont.Tiny;GUI.color=CoopUi.Subtle;Widgets.Label(new Rect(r.x,y,r.width,18),CoopUi.T("OverlayInvite",(LocalAddresses().FirstOrDefault()??"?")+":"+lobbyPort,lobbyCode).Truncate(r.width));GUI.color=Color.white;Text.Font=GameFont.Small;y+=20;
  y=DrawGuestPlanets(new Rect(r.x,y,r.width,r.yMax-y));
  if(HostOnSitePage){var tile=Find.WorldInterface?.SelectedTile??PlanetTile.Invalid;if(Widgets.ButtonText(new Rect(r.x,y+2,r.width,26),CoopUi.T("SetupTilePreview"),active:tile.Valid)&&tile.Valid)MapReroll.OpenPreview(tile);y+=30;}
  if(!lobbyExpanded)return;
  var area=new Rect(r.x,y+2,r.width,r.yMax-y-2);if(area.height<70)return;Widgets.DrawMenuSection(area);var inner=area.ContractedBy(6);
  var lines=s.Chat.Skip(Math.Max(0,s.Chat.Count-4)).ToArray();float cy=inner.y;
  if(lines.Length==0){GUI.color=CoopUi.Subtle;Widgets.Label(new Rect(inner.x,cy,inner.width,40),CoopUi.T("ChatEmpty"));GUI.color=Color.white;}
  foreach(var line in lines){GUI.color=CoopUi.Accent;Widgets.Label(new Rect(inner.x,cy,inner.width,20),line.Author);GUI.color=Color.white;float h=Math.Min(36,Text.CalcHeight(line.Text,inner.width));Widgets.Label(new Rect(inner.x,cy+18,inner.width,h),line.Text);cy+=h+22;if(cy>inner.yMax-40)break;}
  lobbyInput=Widgets.TextField(new Rect(inner.x,inner.yMax-28,inner.width-80,28),lobbyInput);
  if(Widgets.ButtonText(new Rect(inner.xMax-74,inner.yMax-28,74,28),CoopUi.T("Send"))){SendLobbyChat(lobbyInput);lobbyInput="";}
 }
}

// RimWorld's normal world-parameter page expects a stitched page chain. The
// lobby can enter the wizard directly from the main menu, so provide a safe
// final fallback in case a mod replaces the normal chain-building callback.
[HarmonyPatch(typeof(Page_CreateWorldParams),MethodType.Constructor)]
static class WorldParamsSiteFallbackPatch {
 static void Postfix(Page_CreateWorldParams __instance){
  var next=AccessTools.Field(typeof(Page),"next");
  if(next!=null&&next.GetValue(__instance)==null){var site=new Page_SelectStartingSite();site.prev=__instance;next.SetValue(__instance,site);}
 }
}

/// <summary>Host: the co-op bar above the setup pages (it used to be drawn inside the page and covered its buttons).</summary>
internal sealed class Window_HostSetupBar : Window {
 public Window_HostSetupBar(){
  layer=WindowLayer.Super;absorbInputAroundWindow=false;closeOnClickedOutside=false;closeOnCancel=false;closeOnAccept=false;
  doCloseX=false;doCloseButton=false;preventCameraMotion=false;draggable=true;drawShadow=false;forcePause=false;soundAppear=null;soundClose=null;
 }
 float height=150f;
 public override Vector2 InitialSize=>new Vector2(330f,height);
 protected override float Margin=>8f;
 protected override void SetInitialSizeAndPosition()=>windowRect=new Rect(UI.screenWidth-InitialSize.x-8f,8f,InitialSize.x,InitialSize.y);
 public override void DoWindowContents(Rect rect){
  float want=(Session.HostBarExpanded?340f:150f)+Session.GuestPlanetLines*20f+(Session.HostOnSitePageForBar?30f:0f);
  Session.DrawWaitForGuests();
  if(Math.Abs(windowRect.height-want)>1f)windowRect.height=want;
  Session.DrawHostBar(rect);
 }
}
}
