using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using RimCoop.Core;
using UnityEngine;
using Verse;
using RimWorld;
using Frame=RimCoop.Core.Frame;

namespace RimCoop {
public sealed class CoopMod : Mod {
 public CoopMod(ModContentPack content):base(content){CoopLog.Init();SecureStream.IdentityPath=System.IO.Path.Combine(GenFilePaths.ConfigFolderPath,"RimCoop_HostKey.bin");CoopLog.ModList();HashSeedDeterminism.Apply();RimCoopSettings.Current=GetSettings<RimCoopSettings>();LogAutoOpen.Apply();ApplyPatches();Log.Message("[RimCoop] Initialized; patches follow when the game has loaded; protocol "+Wire.Version);}
 // PatchAll aborts on the first incompatible target, which silently disables the whole mod
 // when RimWorld changes one method signature. Apply each class independently instead.
 /// <summary>A patch class whose targets could not all be patched at once: each target on its own.</summary>
 static int PatchOneByOne(Harmony harmony,Type type,out List<string> bad){
  bad=new List<string>();int done=0;
  const System.Reflection.BindingFlags F=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic;
  var targets=new List<System.Reflection.MethodBase>();
  try{
   var many=type.GetMethod("TargetMethods",F,null,Type.EmptyTypes,null);var one=type.GetMethod("TargetMethod",F,null,Type.EmptyTypes,null);
   if(many!=null&&many.Invoke(null,null) is IEnumerable<System.Reflection.MethodBase> list)targets.AddRange(list.Where(m=>m!=null));
   else if(one!=null&&one.Invoke(null,null) is System.Reflection.MethodBase m1)targets.Add(m1);
  }catch(Exception e){bad.Add("targets: "+e.GetBaseException().Message);return 0;}
  // The class's own ordering ([HarmonyPriority], [HarmonyBefore], [HarmonyAfter]) goes with every method that has none of its own.
  HarmonyMethod? classWide=null;try{classWide=HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromType(type));}catch{}
  HarmonyMethod? H(string name){var m=type.GetMethod(name,F);if(m==null)return null;var h=new HarmonyMethod(m);
   if(classWide!=null){if(h.priority==-1&&classWide.priority!=-1)h.priority=classWide.priority;if(h.before==null&&classWide.before!=null)h.before=classWide.before;if(h.after==null&&classWide.after!=null)h.after=classWide.after;}
   return h;}
  var prefix=H("Prefix");var postfix=H("Postfix");var transpiler=H("Transpiler");var finalizer=H("Finalizer");
  foreach(var target in targets.Distinct()){
   try{
    var info=Harmony.GetPatchInfo(target);
    bool already=info!=null&&info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).Any(p=>p.owner==harmony.Id&&p.PatchMethod.DeclaringType==type);
    if(!already)harmony.Patch(target,prefix,postfix,transpiler,finalizer);
    done++;
   }catch(Exception e){bad.Add(target.DeclaringType?.FullName+"."+target.Name+" ("+e.GetBaseException().Message+")");}
  }
  return done;
 }

 /// <summary>
 /// In RimCoop's constructor only what must be in place before the other mods' constructors and static
 /// constructors: the [PatchEarly] classes. Everything else waits for <see cref="ApplyDeferredPatches"/>.
 /// </summary>
 static void ApplyPatches()=>AddPatches(typeof(CoopMod).Assembly);

 /// <summary>The patch classes of RimCoop or of RimCoop Connector: the early ones now, the rest with the others once the game has loaded.</summary>
 internal static void AddPatches(System.Reflection.Assembly assembly){
  var all=assembly.GetTypes().Where(t=>t.GetCustomAttributes(typeof(HarmonyPatch),true).Any()&&ModSupport.PatchApplies(t)).OrderBy(t=>t.FullName).ToArray();
  var early=all.Where(ModSupport.Early).ToArray();
  if(early.Length>0){var (a,e,f)=PatchClasses(early);Log.Message("[RimCoop] Early patch classes applied "+a+", empty "+e+", failed "+f+".");}
  deferredPatches=deferredPatches.Concat(all.Where(t=>!ModSupport.Early(t))).OrderBy(t=>t.FullName).ToArray();
 }

 static Type[] deferredPatches=Array.Empty<Type>();
 /// <summary>The result of patching, for the diagnostics report.</summary>
 internal static int PatchesApplied,PatchesEmpty,PatchesFailed;

 /// <summary>
 /// The patches, applied once the game has loaded (StaticConstructorOnStartup: main thread, defs,
 /// translations and textures ready). Patching a method on Mono can run the static constructors of the
 /// classes it touches at once, and many patches reach other mods' code (every designator, button, letter
 /// of every mod; the randomness rewrite of ModDeterminism). In RimCoop's own constructor that was too
 /// early: Adaptive Storage's ContentsITab and ThingExtensions read translations and defs in their static
 /// constructors, failed, and stayed broken for the whole session (storage tab, map generation); other
 /// mods' icons were loaded off the main thread. Nothing of RimCoop's is needed while the game loads.
 /// </summary>
 internal static void ApplyDeferredPatches(){
  var (applied,empty,failed)=PatchClasses(deferredPatches);
  PatchesApplied=applied;PatchesEmpty=empty;PatchesFailed=failed;
  Log.Message("[RimCoop] Patch classes applied "+applied+", empty "+empty+", failed "+failed+".");
  ModSupport.InitDeferred();
  LoadingPanel.StartupDone=true; }

 /// <summary>The class's own Prepare() said no (its DLC or mod is not active): nothing to warn about.</summary>
 static bool DeclinedByPrepare(Type type){var m=AccessTools.Method(type,"Prepare");if(m==null||!m.IsStatic||m.GetParameters().Length>0)return false;try{return m.Invoke(null,null) is bool b&&!b;}catch{return false;}}
 static (int applied,int empty,int failed) PatchClasses(IEnumerable<Type> types){
  var harmony=new Harmony("stickeers.rimcoop");int applied=0,empty=0,failed=0;
  foreach(var type in types){
   try{int count=harmony.CreateClassProcessor(type).Patch().Count;if(count==0){if(DeclinedByPrepare(type))continue;empty++;Log.Warning("[RimCoop] Patch class "+type.Name+" resolved no target methods; RimWorld API may have changed.");}else applied++;}
   catch(Exception e){
    // One bad target (often a method of another mod that Harmony cannot read) must not cost the whole class:
    // the designator bridge patches every designator of every mod, and without it every order desyncs.
    int partial=PatchOneByOne(harmony,type,out var bad);
    if(partial>0){applied++;Log.Warning("[RimCoop] Patch class "+type.Name+" applied to "+partial+" method(s) without "+bad.Count+": "+string.Join(", ",bad)+" ("+e.GetBaseException().Message+")");}
    else{failed++;Log.Error("[RimCoop] Patch class "+type.Name+" could not be applied: "+e.GetBaseException().Message);}
   }
  }
  return (applied,empty,failed);
 }
 public override string SettingsCategory()=>"RimCoop";
 public override void DoSettingsWindowContents(Rect rect)=>SettingsPanel.Draw(rect);
}
[HarmonyPatch(typeof(Root),nameof(Root.Update))]
static class PumpPatch { static void Postfix(){CoopSaveProtection.MarkGame();Session.Update();Session.UpdateGuestEdit();Session.UpdateModSettingsGuard();ModSettingsRestore.Update();ModSupport.Update();WelcomeWindow.Update();
#if RIMCOOP_QA
 GameSmoke.Update();
 QaLockstepSmoke.Update();
 UiTour.Update();
 QaSetupMirror.Update();
 PreviewCheck.Update();
 DevCheck.Update();
 QaPatchCoverage.Update();
 QaNoLinks.Update(); QaTendProbe.Update();
#endif
} }
public static partial class Session {
 static Game? hostedGame;static bool worldBusy;static double nextHostPing;
 public static bool HostBusy=>Hosting?worldBusy:remoteBusy;static bool remoteBusy;
 internal static string ConnectionScope="";
 sealed class JoinTarget{public string Address="",Token="";public int Port;}
 static JoinTarget? joinTarget;static double retryAt;static int retryDelay=1;
 // A guest that lost the host while in the shared game returns to the main menu and reconnects from there.
 static bool returningToMenu;
 internal static void BeforeMainMenuExit(){
  if(Current.ProgramState==ProgramState.Playing&&!returningToMenu&&(nativeClientLoaded||LockstepIsGuest))Stop();
 }
#if RIMCOOP_QA
 internal static readonly List<Outcome> QaResults=new List<Outcome>();
 internal static void QaSend(Intent intent){if(intent.Scope==ConnectionScope)commandId=Math.Max(commandId,intent.Id);client?.Send(Kind.Command,IntentWire.Encode(intent));}
 internal static void QaDropConnection()=>client?.Dispose();
#endif
 static Listener? server;static Peer? client;static readonly List<Peer> guests=new List<Peer>();
 static readonly Dictionary<Peer,Queue<Frame>> transfers=new Dictionary<Peer,Queue<Frame>>();
 static readonly MapReceiver maps=new MapReceiver();
 static readonly Dictionary<Peer,MapPublisher> publishers=new Dictionary<Peer,MapPublisher>();
 internal static int DeltaTransfers=>publishers.Values.Sum(p=>p.DeltaCount);
 internal static int FullTransfers=>publishers.Values.Sum(p=>p.FullCount);
 internal static long DeltaBytes=>publishers.Values.Sum(p=>p.DeltaBytes);
 internal static long FullBytes=>publishers.Values.Sum(p=>p.FullBytes);
 static int mapFailures;internal static int ClientMapRecoveries,ClientDeltaCommits;static double nextMap;static long revision;
 public static MapView? Map=>Hosting?hostMap:maps.Current;static MapView? hostMap;
 static Task<Peer>? connecting;static double nextSnapshot,nextPing;static string? fingerprint;
 static readonly Dictionary<Peer,CommandLedger> ledgers=new Dictionary<Peer,CommandLedger>();
 sealed class CheckpointSender{internal byte[] Data=Array.Empty<byte>();internal long Revision;internal int Offset;internal bool Began;}
 static readonly HashSet<Peer> checkpointWaiting=new HashSet<Peer>();static readonly Dictionary<Peer,CheckpointSender> checkpointSenders=new Dictionary<Peer,CheckpointSender>();static readonly GameCheckpointReceiver checkpointReceiver=new GameCheckpointReceiver();static bool checkpointCaptureQueued,nativeClientLoaded,applyingNativeSnapshot;static long checkpointRevision;
 internal static bool NativeClientLoaded=>nativeClientLoaded;
 internal static bool ApplyingNativeSnapshot { get=>applyingNativeSnapshot; set=>applyingNativeSnapshot=value; }
 internal static Outcome? LastOutcome;
 static long commandId;static Intent? lastCommand;public static string CommandStatus="";
 public static List<ZoneOption> ZoneOptions=new List<ZoneOption>();
 public static List<BuildOption> BuildOptions=new List<BuildOption>();public static BuildOption? BuildChoice;public static string BuildStuff="";public static int BuildRotation;
 static double nextBuildMenu;public static bool AllowBuild;
 public static VisualState? Visuals;public static PlanetState? Planet;public static NativePanel? Native;internal static readonly VisualCache VisualImages=new VisualCache();static readonly Queue<string> visualWanted=new Queue<string>();static double nextVisualRequest;
 internal static void RequestVisual(string key){if(Connected&&visualWanted.Count<32&&!visualWanted.Contains(key))visualWanted.Enqueue(key);}
 public static ColonyInfo? Information;public static ObjectInfo? Details;static double nextInformation;
 public static BuildingState? BuildingSettings;
 public static PawnCareState? Care;public static PolicyEditorState? PolicyEditor;
 public static PawnPolicyState? Policies;static double nextPolicies;
 public static AreaState? Areas;static double nextAreas;
 public static ProductionState? Production;static double nextProduction;
 public static ResearchState? Research;static double nextResearch;
 public static WorkState? Works;static double nextWork;
 public static bool AllowOrders;
 public static bool AllowControl;public static string Status="Offline";public static ColonyView? View;
 public static string SyncWarning="";static int syncMismatchCount,syncMatchCount;
 public static bool Hosting=>server!=null;public static bool Connected=>client!=null&&client.Connected;
 public static bool Busy=>connecting!=null;
 static List<string> compatibilityReport=new List<string>();
 /// <summary>Set when the host refused the join (different game or mods, wrong code): shown in the join tab, no retries.</summary>
 internal static string JoinRefused="";
 /// <summary>One frame per mod that has saved settings small enough to send.</summary>
 static List<byte[]> SettingsFrames(){
  var frames=new List<byte[]>();
  if(LocalModList==null)return frames;
  foreach(var f in LocalModList.Settings){try{
   var b=ModListWire.EncodeSettingsFile(f);if(b!=null)frames.Add(b);}catch{}}
  return frames;
 }
 internal static void CollectSettings(out List<KeyValuePair<string,string>> settings,out List<KeyValuePair<string,string>> values){
  settings=new List<KeyValuePair<string,string>>();
  foreach(var handle in LoadedModManager.ModHandles){
   if(handle is CoopMod||handle.Content==null||ModListDiff.Ignored(handle.Content.PackageId)||ModListDiff.HasPersonalSettings(handle.Content.PackageId))continue;
   string file=System.IO.Path.Combine(GenFilePaths.ConfigFolderPath,GenText.SanitizeFilename("Mod_"+handle.Content.FolderName+"_"+handle.GetType().Name+".xml"));
   settings.Add(new KeyValuePair<string,string>(ModListDiff.Normalize(handle.Content.PackageId)+"/"+handle.GetType().Name,file));
  }
  // Settings of mods that keep them outside Mod_*.xml (HugsLib's shared file): only the ones that change the game.
  values=new List<KeyValuePair<string,string>>();
  if(ModHooks.SharedSettings!=null)values.AddRange(ModHooks.SharedSettings().Where(v=>!SecretSettings.IsSecret(v.Key,v.Value)));
  // Names and generated texts are built by the language's own rules, so the players must use the same one.
  values.Add(new KeyValuePair<string,string>(ModListDiff.LanguageKey,GameLanguage()));
 }
 /// <summary>The active language's folder without the native name ("Russian (Русский)" and the old "Russian" are the same).</summary>
 static string GameLanguage()=>LanguageName(LanguageDatabase.activeLanguage?.folderName??"English");
 internal static string LanguageName(string folder){int cut=folder.IndexOf('(');return (cut>0?folder.Substring(0,cut):folder).Trim();}
 static string fingerprintLanguage="";
 internal static string Fingerprint(){
  if(fingerprint!=null&&fingerprintLanguage==GameLanguage())return fingerprint;
  fingerprintLanguage=GameLanguage();
  // Same game version, same mods in the same order with the same files, same saved settings of other mods.
  // Not compared: RimCoop's own settings (name, last address), ModsConfig, Core/DLC files (they differ between
  // Windows and Mac installs of the same version), Finder/Explorer files.
  var report=compatibilityReport=new List<string>();
  // Core and DLC count as the same content by their id wherever they are installed from (Steam, GOG, or
  // a DLC folder placed among the mods): their files differ between installs of the same version.
  // Saved settings of the active mods only, named by mod id and settings class (the file name holds the
  // mod's folder name, which differs between computers). RimCoop's own settings are personal.
  CollectSettings(out var settings,out var values);
  fingerprint=CompatibilityHash.Compute(typeof(Game).Assembly.Location,LoadedModManager.RunningModsListForReading.Select(m=>new ContentPack{Id=m.PackageId,Root=m.RootDir,Official=m.IsOfficialMod||m.PackageId.StartsWith("ludeon.rimworld",StringComparison.OrdinalIgnoreCase)}),GenFilePaths.ConfigFolderPath,VersionControl.CurrentVersionString,report,settings,values);
  Log.Message("[RimCoop] Compatibility "+fingerprint.Substring(0,12)+" (players can join each other only when this matches):\n  "+string.Join("\n  ",report));
  try{BuildModList(report,settings,values);}catch(Exception e){Log.Warning("[RimCoop] Could not list the mods for other players: "+e.Message);}
  return fingerprint;
 }

 /// <summary>Name of an active mod that is another multiplayer implementation (the Multiplayer mod itself and the like), or null.</summary>
 internal static string? ConflictingMultiplayerMod()=>LoadedModManager.RunningModsListForReading.FirstOrDefault(m=>m.PackageId.IndexOf("multiplayer",StringComparison.OrdinalIgnoreCase)>=0)?.Name;

 public static void Host(string address,int port,string token){
  DevTools.ResetForSession();
  if(Current.ProgramState!=ProgramState.Playing&&Current.ProgramState!=ProgramState.Entry)throw new InvalidOperationException("Open a lobby from the main menu or a loaded colony");
  var otherMultiplayer=ConflictingMultiplayerMod();if(otherMultiplayer!=null)throw new InvalidOperationException("Disable other multiplayer mods first ("+otherMultiplayer+")");
  bool pregame=Current.ProgramState==ProgramState.Entry;Stop();var cfg=RimCoopSettings.Current;AllowControl=cfg.guestsMaySpeed;AllowOrders=cfg.guestsMayOrderPawns;AllowBuild=cfg.guestsMayOrderColony;hostedGame=pregame?null:Current.Game;bool viaSteam=cfg.allowSteam&&SteamTransport.Available;if(!cfg.allowIp&&!viaSteam)throw new InvalidOperationException(CoopUi.T("Host.NoWay"));server=new Listener(address,port,token,Fingerprint(),tcp:cfg.allowIp){ModList=LocalModList!=null?ModListWire.Encode(LocalModList):Array.Empty<byte>(),ModSettingsFrames=SettingsFrames(),RimCoopVersion=OwnVersion()};HostAdmission.Attach(server);if(viaSteam)SteamTransport.StartHosting(server,cfg.steamVisibility);lobbyActive=pregame;lobbyAddress=address;lobbyPort=port;lobbyCode=token;lobbyPhase="Lobby open — waiting for players";lobbyChat.Clear();selectedSave="";Lobby=pregame?CaptureLobby():null;Status=(pregame?"Lobby open on ":"Hosting on ")+address+":"+port;nextSnapshot=0;
  CoopLog.SessionStarted("HOST",(pregame?"lobby":"colony")+" on "+address+":"+port+(SteamTransport.Available?", Steam on":""));
 }
 public static void Join(string address,int port,string token){
  if(Current.ProgramState==ProgramState.Playing)throw new InvalidOperationException("Connect from the main menu; this observer does not replace a loaded colony");
#if !RIMCOOP_QA
  // The first time with a host: a word about whom to join, before anything is sent to it.
  if(!HostWarned(address,port)){WarnAboutHost(address,port,token);return;}
#endif
  DevTools.ResetForSession();
  JoinRefused="";
  Stop();Refusal=null;HostModList=null;ModDiff=null;NoteJoin(address,port,token);joinTarget=new JoinTarget{Address=address,Port=port,Token=token};StartConnecting();
  CoopLog.SessionStarted("GUEST","joining "+address+(SteamTransport.TryParseAddress(address,out _)?"":":"+port));
 }
 static void StartConnecting(){var target=joinTarget!;string hash=Fingerprint();Status="Connecting…";CoopLog.Write("NET","Connecting to "+target.Address+(SteamTransport.TryParseAddress(target.Address,out _)?" (Steam)":":"+target.Port));HostAdmission.PrepareHello(SteamTransport.TryParseAddress(target.Address,out _)?target.Address:target.Address+":"+target.Port);var trusted=HostCheck(target.Address,target.Port);connecting=SteamTransport.TryParseAddress(target.Address,out ulong steamHost)?Task.Run(()=>SteamTransport.Connect(steamHost,target.Token,hash)):Task.Run(()=>Listener.Connect(target.Address,target.Port,target.Token,hash,trusted));}
 /// <summary>The connection to the host was lost during a shared game: this player's copy (complete up to the
 /// last step) is saved, so the colony can be continued — for example by hosting it.</summary>
 static string SaveGuestBackup(){
  try{string name=CoopSaveProtection.UniqueRecoveryName("RimCoop "+(Find.World?.info?.name??"colony"));CoopSaveProtection.SaveChecked(name,recovery:true);TidyBackups();Log.Message("[RimCoop] Saved this player's copy of the shared colony as "+name);return name;}
  catch(Exception e){Log.Warning("[RimCoop] Could not save a copy of the colony: "+e.Message);return "";}
 }
 static void TidyBackups(){
  try{int moved=BackupShelf.Tidy(GenFilePaths.SavedGamesFolderPath);if(moved>0)Log.Message("[RimCoop] Moved "+moved+" older colony copies to the folder "+BackupShelf.Folder+" next to the saves.");}
  catch(Exception e){Log.Warning("[RimCoop] Could not tidy the colony copies: "+e.Message);}
 }
 /// <summary>Guest: the host said why it is ending this connection.</summary>
 static void HandleHostError(string reason){
  CoopLog.Write("NET","The host ended the connection: "+reason);
  CoopSaveProtection.NoteFault();
  bool inSharedGame=nativeClientLoaded||LockstepIsGuest;
  string backup=inSharedGame&&Current.ProgramState==ProgramState.Playing?SaveGuestBackup():"";
  Stop();Status="Stopped: "+reason;
  pendingNotice=Localize(reason)+(backup.Length>0?"\n\n"+CoopUi.T("Connect.CopySaved",backup):"");pendingNoticeTitle=CoopUi.T("Connect.Ended");
  if(inSharedGame&&Current.ProgramState==ProgramState.Playing){returningToMenu=true;GenScene.GoToMainMenu();}
 }
 /// <summary>Commands that order a pawn about through a button or a settings window, not through an order kind.</summary>
 static bool ControlsPawn(Intent c){
  if(c.Action==ActionKind.Dialog)return c.Value==(int)DialogSync.Op.Job;
  if(c.Action!=ActionKind.Gizmo&&!(c.Action==ActionKind.Edit&&c.Value==(int)EditWatch.Op.Fields))return false;
  var target=EditAddress.Resolve(c.Def);
  return target is Pawn||target is RimWorld.Pawn_PlayerSettings||target is RimWorld.Pawn_TrainingTracker||target is RimWorld.Pawn_GuestTracker
   ||target is RimWorld.Pawn_PsychicEntropyTracker||target is Gene||target is MechanitorControlGroup||target is ThingComp{parent:Pawn}
   ||c.Def.StartsWith("ppart:",StringComparison.Ordinal);
 }
 /// <summary>Host: the permission boxes are remembered for the next session.</summary>
 public static void KeepPermissions(){
  var cfg=RimCoopSettings.Current;
  if(cfg.guestsMaySpeed==AllowControl&&cfg.guestsMayOrderPawns==AllowOrders&&cfg.guestsMayOrderColony==AllowBuild)return;
  cfg.guestsMaySpeed=AllowControl;cfg.guestsMayOrderPawns=AllowOrders;cfg.guestsMayOrderColony=AllowBuild;cfg.Write();
 }
 static bool SignsName(DialogSync.Op op)=>op==DialogSync.Op.Chat||op==DialogSync.Op.Ping||op==DialogSync.Op.Presence||op==DialogSync.Op.LetterChoice||op==DialogSync.Op.TreeChoice||op==DialogSync.Op.Squad;
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Peer,Queue<float>> talk=new System.Runtime.CompilerServices.ConditionalWeakTable<Peer,Queue<float>>();
 /// <summary>Host: a guest may send eight chat lines or pings in five seconds.</summary>
 static bool TalksTooMuch(Peer p,Intent c)=>c.Action==ActionKind.Dialog&&(c.Value==(int)DialogSync.Op.Chat||c.Value==(int)DialogSync.Op.Ping)&&ChatsTooMuch(p);
 static bool ChatsTooMuch(Peer p){
  var sent=talk.GetOrCreateValue(p);float now=Time.realtimeSinceStartup;
  while(sent.Count>0&&now-sent.Peek()>5f)sent.Dequeue();
  if(sent.Count>=8)return true;
  sent.Enqueue(now);return false;
 }
 static void ClearClientWorld(bool resetIds=true){SetupMirror.Clear();worldSetupFields.Clear();Visuals=null;Planet=null;Native=null;Lobby=null;VisualImages.Dispose();visualWanted.Clear();Information=null;Details=null;nextInformation=0;BuildingSettings=null;Care=null;PolicyEditor=null;Policies=null;nextPolicies=0;Areas=null;nextAreas=0;Production=null;nextProduction=0;Research=null;nextResearch=0;Works=null;nextWork=0;View=null;maps.Reset();mapFailures=0;remoteBusy=false;ConnectionScope="";if(resetIds)commandId=0;lastCommand=null;LastOutcome=null;CommandStatus="";BuildChoice=null;BuildOptions.Clear();ZoneOptions.Clear();}
 /// <summary>When the attempts to reach the host started (-1: connected or not retrying).</summary>
 static double retryingSince=-1;
 const double RetryGiveUpSeconds=300;
 static void ScheduleRetry(string reason,bool neverConnected=false){
  // The host has been unreachable for minutes (it quit the game or stopped hosting): stop knocking.
  double now=Time.realtimeSinceStartup;if(retryingSince<0)retryingSince=now;
  if(now-retryingSince>RetryGiveUpSeconds){CoopLog.Write("NET","No answer from the host for "+(int)(RetryGiveUpSeconds/60)+" min; stopped reconnecting: "+reason);retryingSince=-1;retryDelay=1;joinTarget=null;ClearClientWorld();JoinRefused=CoopUi.T("Connect.GaveUp",(int)(RetryGiveUpSeconds/60));Status="Offline";return;}
  DiagConnectionLost(reason,neverConnected);ClearClientWorld();retryAt=Time.realtimeSinceStartup+retryDelay;Status=(neverConnected?"Cannot reach the host — retrying in ":"Connection lost — retrying in ")+retryDelay+"s: "+(neverConnected?ExplainConnectFailure(reason):reason);retryDelay=Math.Min(10,retryDelay*2);CoopLog.Write("NET",Status);}
 /// <summary>What a failed first connection usually means, in words a player can act on.</summary>
 static string ExplainConnectFailure(string reason){
  var r=reason??"";
  bool Has(string w)=>r.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0;
  if(Has("timeout")||Has("timed out"))return CoopUi.T("Connect.Timeout");
  if(Has("refused"))return CoopUi.T("Connect.Refused");
  if(Has("unreachable")||Has("No route"))return CoopUi.T("Connect.Unreachable");
  // The host closed the connection without a word: an older RimCoop that cannot read this one's handshake.
  if(Has("end of the stream")||Has("EndOfStream")||Has("end of stream"))return CoopUi.T("Connect.Closed");
  if(Has("Steam is not running"))return CoopUi.T("Connect.NoSteam");
  if(Has("did not answer through Steam"))return CoopUi.T("Connect.SteamTimeout");
  if(Has("No such host")||Has("not known"))return CoopUi.T("Connect.BadAddress");
  return CoopUi.T("Connect.Other",r);
 }

 static double colonyWaitSince=-1,colonyWaitLog;
 /// <summary>Host: a joining guest has waited more than 10 s for the colony to be saved; says why (every 10 s) in the RimCoop log.</summary>
 static void NoteColonyNotSent(){
  if(checkpointWaiting.Count==0||checkpointCaptureQueued){colonyWaitSince=-1;return;}
  double now=Time.realtimeSinceStartup;
  if(colonyWaitSince<0){colonyWaitSince=now;colonyWaitLog=now+10;return;}
  if(now<colonyWaitLog)return;
  colonyWaitLog=now+10;
  bool control=false;try{control=Current.Game!=null&&Current.Game.PlayerHasControl;}catch{}
  CoopLog.Write("NET","Colony not sent yet after "+(int)(now-colonyWaitSince)+" s: waiting="+checkpointWaiting.Count+" worldBusy="+worldBusy+" longEvent="+LongEventHandler.AnyEventNowOrWaiting+" scribe="+Scribe.mode+" playerHasControl="+control+" fading="+ScreenFader.IsFading+" reloadPending="+lockHostReloadPending+" suppressBarrier="+lockSuppressWorldBarrier+" state="+Current.ProgramState);
 }
 static void BeginWorldBarrier(){
  ResearchOrders.RotateCompletionKeys();ProductionOrders.Reset();PawnPolicyOrders.Reset();PawnCareOrders.Reset();BuildingOrders.Reset();ColonyInfoOrders.Reset();VisualAssets.Reset();WorldOrders.Reset();nextWorld=0;visualDue.Clear();PolicyEditorOrders.Reply=null;worldBusy=true;hostMap=null;View=null;Visuals=null;Planet=null;Native=null;VisualImages.Dispose();visualWanted.Clear();Information=null;Details=null;nextInformation=0;BuildingSettings=null;Care=null;PolicyEditor=null;Policies=null;nextPolicies=0;Areas=null;nextAreas=0;Production=null;nextProduction=0;Research=null;nextResearch=0;Works=null;nextWork=0;transfers.Clear();
  // Guests still waiting for the colony (or receiving one) get it once the world is back: the barrier used to drop
  // them, and a guest from the lobby then waited for the new colony until it reconnected.
  foreach(var p in checkpointWaiting.Concat(checkpointSenders.Keys))checkpointAfterBarrier.Add(p);
  checkpointSenders.Clear();checkpointWaiting.Clear();BuildChoice=null;
  foreach(var p in guests){publishers[p].Recover();ledgers[p]=new CommandLedger(Guid.NewGuid().ToString("N"));p.Send(Kind.WorldState,WorldStateWire.Encode(new WorldState{Scope=ledgers[p].Scope,Busy=true}));}
  Status="Host is saving or loading";
 }
 static readonly HashSet<Peer> checkpointAfterBarrier=new HashSet<Peer>();
 static void ResumeWorld(){bool replaced=!ReferenceEquals(hostedGame,Current.Game);worldBusy=false;hostedGame=Current.Game;foreach(var p in checkpointAfterBarrier)if(p.Connected&&guests.Contains(p))checkpointWaiting.Add(p);checkpointAfterBarrier.Clear();nextMap=nextSnapshot=nextBuildMenu=0;foreach(var p in guests)p.Send(Kind.WorldState,WorldStateWire.Encode(new WorldState{Scope=ledgers[p].Scope,Busy=false}));LockstepHostStarted(replaced);Status="Hosting — world resumed";}
 public static void Stop(){CoopSaveProtection.NoteSessionEnding();ResetProtectedHostSave();CoopLog.SessionEnded("left the session");takeoverSave="";takeoverDialog?.Close(false);takeoverDialog=null;
  SetupMirror.Clear();worldSetupFields.Clear();Visuals=null;Planet=null;Native=null;Lobby=null;VisualImages.Dispose();visualWanted.Clear();Information=null;Details=null;nextInformation=0;BuildingSettings=null;Care=null;PolicyEditor=null;Policies=null;nextPolicies=0;Areas=null;nextAreas=0;Production=null;nextProduction=0;Research=null;nextResearch=0;Works=null;nextWork=0;ResearchOrders.Reset();ProductionOrders.Reset();PawnPolicyOrders.Reset();PawnCareOrders.Reset();BuildingOrders.Reset();ColonyInfoOrders.Reset();VisualAssets.Reset();WorldOrders.Reset();nextWorld=0;visualDue.Clear();lobbyActive=false;lobbyExpanded=false;lobbyPhase="Lobby open";selectedSave="";lobbyAddress=lobbyCode="";lobbyPort=0;lobbyChat.Clear();CoopChat.Clear();PolicyEditorOrders.Reply=null;joinTarget=null;retryAt=0;retryDelay=1;retryingSince=-1;hostedGame=null;worldBusy=false;remoteBusy=false;ConnectionScope="";nextHostPing=0;
  if(server!=null){SteamTransport.StopHosting();if(Find.WindowStack!=null)foreach(var door in Find.WindowStack.Windows.OfType<Dialog_JoinRequest>().ToList())door.Dismiss();}server?.Dispose();server=null;client?.Dispose();client=null;
  foreach(var p in guests)p.Dispose();guests.Clear();ForgetGuestSetups();SetupMirror.ForgetPeers();selectedMaps.Clear();ledgers.Clear();checkpointWaiting.Clear();checkpointAfterBarrier.Clear();checkpointSenders.Clear();checkpointReceiver.Reset();checkpointCaptureQueued=false;lockHostCheckpoint=null;lockHostReloadPending=false;lockHostLoadStarted=false;lockLoadedCheckpoint=false;lockSuppressWorldBarrier=false;LockstepReset();ClearNotices();ClearPauseNotice();ClearRoster();hostPauseAnnounced=false;lockPauseReason="";nativeClientLoaded=false;returningToMenu=false;commandId=0;lastCommand=null;LastOutcome=null;CommandStatus="";transfers.Clear();publishers.Clear();mapFailures=0;ClientMapRecoveries=ClientDeltaCommits=0;maps.Reset();hostMap=null;nextMap=0;
  var pending=connecting;connecting=null;
  if(pending!=null&&!pending.IsCompleted){Listener.CancelConnect();SteamTransport.CancelJoin();}
  if(pending!=null)pending.ContinueWith(t=>{if(t.Status==TaskStatus.RanToCompletion)t.Result.Dispose();else if(t.IsFaulted){var ignored=t.Exception;}});
  AllowControl=false;AllowOrders=false;AllowBuild=false;BuildChoice=null;BuildOptions.Clear();ZoneOptions.Clear();nextBuildMenu=0;View=null;SyncWarning="";syncMismatchCount=syncMatchCount=0;Status="Offline";
 }
 public static void Speed(int speed){if(lockHost!=null&&Current.ProgramState==ProgramState.Playing){Find.TickManager.CurTimeSpeed=(TimeSpeed)Mathf.Clamp(speed,0,3);return;}SendOrder(ActionKind.Speed,0,0,0,speed);}
 internal static void SendNativeDraft(int pawn,bool drafted,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Draft,pawn,value:drafted?1:0,mapId:map);}
 internal static void SendNativeWork(int pawn,string work,int priority,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Work,pawn,value:priority,def:work,mapId:map);}
 internal static void SendNativeSchedule(int pawn,int hour,string assignment,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Schedule,pawn,value:hour,def:assignment,mapId:map);}
 internal static void ApplyNativeWork(WorkState state){if(!nativeClientLoaded||Current.Game==null||lockClient!=null)return;var map=Current.Game.Maps.FirstOrDefault(m=>m.uniqueID.ToString()==state.Map);if(map==null)return;applyingNativeSnapshot=true;try{Find.PlaySettings.useWorkPriorities=state.Manual;foreach(var row in state.Pawns){var pawn=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==row.Id);if(pawn?.workSettings==null)continue;for(int i=0;i<state.Work.Count&&i<row.Priorities.Length;i++){var def=DefDatabase<WorkTypeDef>.GetNamedSilentFail(state.Work[i].Def);if(def!=null&&!pawn.WorkTypeIsDisabled(def)&&pawn.workSettings.GetPriority(def)!=row.Priorities[i])pawn.workSettings.SetPriority(def,row.Priorities[i]);}if(pawn.timetable!=null)for(int h=0;h<24&&h<row.Hours.Length;h++){var assignment=DefDatabase<TimeAssignmentDef>.GetNamedSilentFail(row.Hours[h]);if(assignment!=null&&pawn.timetable.GetAssignment(h)!=assignment)pawn.timetable.SetAssignment(h,assignment);}}}finally{applyingNativeSnapshot=false;}}
 internal static void SendNativeSpeed(int speed){if(lockHost!=null){Find.TickManager.CurTimeSpeed=(TimeSpeed)Mathf.Clamp(speed,0,4);return;}if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Speed,0,value:speed);}
 internal static void SendNativeMove(int pawn,int x,int z,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Move,pawn,x,z,mapId:map);}
 internal static void SendNativeAttack(int pawn,int target,int mode,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Attack,pawn,value:mode,target:target,mapId:map);}
 internal static void SendNativeStop(int pawn,string map){if(!LockstepInputActive)return;SubmitLockstep(ActionKind.Stop,pawn,mapId:map);}
 /// <summary>Commands this player has submitted so far (ModWindowWatch: did a window's own code send one?).</summary>
 internal static int SubmittedCommands;
 internal static void SubmitLockstep(ActionKind action,int pawn,int x=0,int z=0,int value=0,string def="",string stuff="",int target=0,string mapId="",int x2=0,int z2=0,string option=""){SubmittedCommands++;if(lockHost!=null)LockstepSubmitLocal(LockstepLocalIntent(action,pawn,x,z,value,def,stuff,target,mapId.Length>0?mapId:LockstepMapId(),x2,z2,option));else SendOrder(action,pawn,x,z,value,def,stuff,target,mapId.Length>0?mapId:LockstepMapId(),x2,z2,option);}
 internal static void ApplyNativeSnapshot(ColonyView view){if(!nativeClientLoaded||Current.Game==null||lockClient!=null||lockClientPending)return;applyingNativeSnapshot=true;try{Find.TickManager.CurTimeSpeed=(TimeSpeed)(view.ForcedPause?0:view.Speed);var map=Current.Game.Maps.FirstOrDefault(m=>m.uniqueID.ToString()==view.Map);if(map!=null){foreach(var state in view.Pawns){var pawn=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==state.Id);if(pawn?.drafter!=null&&pawn.drafter.Drafted!=state.Drafted)pawn.drafter.Drafted=state.Drafted;}var local=Capture(map);if(SyncDigest.Pawns(local.Pawns)!=view.PawnDigest){syncMismatchCount++;syncMatchCount=0;if(syncMismatchCount>=3)SyncWarning="Local simulation differs from host pawn state ("+syncMismatchCount+" snapshots)";}else{syncMismatchCount=0;if(++syncMatchCount>=3)SyncWarning="";}}}finally{applyingNativeSnapshot=false;}}
 public static void SendOrder(ActionKind action,int pawn,int x=0,int z=0,int value=0,string def="",string stuff="",int target=0,string mapId="",int x2=0,int z2=0,string option=""){
  if(lockHost!=null&&Current.ProgramState==ProgramState.Playing){LockstepSubmitLocal(LockstepLocalIntent(action,pawn,x,z,value,def,stuff,target,mapId.Length>0?mapId:LockstepMapId(),x2,z2,option));return;}
  if(!Connected||remoteBusy||View==null||View.Scope.Length!=32){CommandStatus="Wait for connection state";return;}
  LastOutcome=null;lastCommand=new Intent{Scope=View.Scope,Id=++commandId,Action=action,Map=mapId.Length>0?mapId:View.Map,Pawn=pawn,X=x,Z=z,Value=value,Def=def,Stuff=stuff,Target=target,X2=x2,Z2=z2,Option=option,Queued=NativeInputEvent.QueueHeld()};
  if(!IntentWire.Fits(lastCommand)){lastCommand=null;Notify(CommandTooLarge);return;}
  client!.Send(Kind.Command,IntentWire.Encode(lastCommand));DevJournal.TrackAdmission(lastCommand);CommandStatus="Command "+lastCommand.Id+" sent";
 }
 public static void RetryLast(){if(Connected&&lastCommand!=null&&View?.Scope==lastCommand.Scope){LastOutcome=null;client!.Send(Kind.Command,IntentWire.Encode(lastCommand));CommandStatus="Retrying command "+lastCommand.Id;}}
 public static void Update(){CoopLog.Frame();LockstepFrameStart();
  SteamJoins.Update();
  try{
   FlushNotices();CheckpointCleanup.RunOnce();
#if RIMCOOP_QA
   PerfSample();UiLeakProbe.Report();UiWriteProbe.Report();
   // QA logs a line per tick; RimWorld stops logging after 10 000 messages, which hid the end of long runs.
   Log.ResetMessageCount();
#endif
   UpdatePauseNotice();
   DesignationBatcher.Flush();
   if(connecting!=null&&connecting.IsCompleted){var done=connecting;connecting=null;KeepSeenHostKey();if(done.IsFaulted){var failure=done.Exception!.GetBaseException();var why=failure.Message;Log.Message("[RimCoop] Could not connect to "+joinTarget?.Address+":"+joinTarget?.Port+": "+why);
    // The host answered and refused (other game or mods, wrong code): retrying cannot help.
    if(failure is System.IO.InvalidDataException||failure is JoinRefusedException||failure is ProtocolMismatchException){var refusal=failure as JoinRefusedException??(failure is ProtocolMismatchException pm?new JoinRefusedException(Wire.RefuseProtocol,pm.Remote+"||",Array.Empty<byte>()):new JoinRefusedException("",why,Array.Empty<byte>()));JoinRefused=ExplainRefusal(refusal);joinTarget=null;Status="Offline";Log.Message("[RimCoop] Join refused ("+refusal.Code+"): "+JoinRefused);}
    else ScheduleRetry(why,neverConnected:true);}else{client=done.Result;SendProfile(client);retryDelay=1;retryingSince=-1;Status="Connected; waiting for host snapshot";CoopLog.Write("NET","Connected to the host; waiting for the colony");nextPing=0;}}
   if(client==null&&connecting==null&&joinTarget!=null&&Time.realtimeSinceStartup>=retryAt){if(Current.ProgramState!=ProgramState.Entry){if(!returningToMenu)Stop();return;}returningToMenu=false;StartConnecting();}
   RejoinAfterRestart();
   JoinProgressTick();
   LoadingScreen.Update();
   CheckOwnDuplicates();
   if(server!=null){
    server.Unavailable=ClockFaulted?Wire.RefuseStopped:guests.Count>=8?Wire.RefuseFull:"";
    ReportRefusals();HostAdmission.Tick(server);
    if(lobbyActive&&Current.ProgramState==ProgramState.Playing){lobbyActive=false;hostedGame=Current.Game;nextMap=nextSnapshot=nextBuildMenu=0;foreach(var peer in guests)checkpointWaiting.Add(peer);LockstepHostStarted();foreach(var peer in guests)LockstepPeerJoined(peer);Status="Hosting — world created or loaded";}
    if(lobbyActive){PumpLobby();return;}
    NoteColonyNotSent();
    if(lockHostReloadPending){LockstepPollHostReload();return;}
    if(lockSuppressWorldBarrier){if(LongEventHandler.AnyEventNowOrWaiting||Scribe.mode!=LoadSaveMode.Inactive)return;lockSuppressWorldBarrier=false;}
     if(Current.ProgramState==ProgramState.Playing&&!worldBusy&&lockHost==null)LockstepHostStarted();
    bool busyNow=LongEventHandler.AnyEventNowOrWaiting||Scribe.mode!=LoadSaveMode.Inactive;
    // A save of the hosted game keeps the session: no barrier, the clock just waits (HostSaving.cs).
    bool savingOnly=busyNow&&!worldBusy&&HostIsOnlySaving();
    bool checkpointOnly=busyNow&&!worldBusy&&checkpointCaptureQueued&&HostHasOnlyLongEvents(key=>key=="RimCoopNativeGameCheckpoint");
    bool gravshipEvent=busyNow&&!worldBusy&&Scribe.mode==LoadSaveMode.Inactive&&GravshipCutscene.Running
     &&HostHasOnlyLongEvents(GravshipCutsceneEventPatch.IsTransitionEvent);
    if(savingOnly)NoteHostSaving();else if(!busyNow)NoteHostSaveFinished();
    if(busyNow&&!savingOnly&&!checkpointOnly&&!gravshipEvent){if(!worldBusy)BeginWorldBarrier();}
    else{
     if(Current.ProgramState!=ProgramState.Playing){Stop();return;}
     if(!ReferenceEquals(hostedGame,Current.Game)&&!worldBusy){foreach(var peer in guests)checkpointWaiting.Add(peer);BeginWorldBarrier();}
     if(worldBusy&&Current.Game.PlayerHasControl)ResumeWorld();
    }
    while(!lockAwaitingCheckpointReady&&server.Poll(out var p)){if(ClockFaulted||guests.Count>=8)p.Dispose();else {guests.Add(p);checkpointWaiting.Add(p);LockstepPeerJoined(p);ledgers[p]=new CommandLedger(Guid.NewGuid().ToString("N"));publishers[p]=new MapPublisher();nextSnapshot=nextMap=nextWork=nextBuildMenu=0;if(worldBusy)p.Send(Kind.WorldState,WorldStateWire.Encode(new WorldState{Scope=ledgers[p].Scope,Busy=true}));}}
    foreach(var p in guests.ToArray()){
     if(!p.Connected){CoopLog.Write("SESSION","Player \""+NameOf(p)+"\" left"+(p.Error.Length>0?": "+p.Error:""));PawnCareOrders.Forget(ledgers[p].Scope);BuildingOrders.Forget(ledgers[p].Scope);WorldOrders.Forget(ledgers[p].Scope);VisualAssets.Forget(p);guests.Remove(p);LockstepPeerLeft(p);checkpointWaiting.Remove(p);checkpointSenders.Remove(p);selectedMaps.Remove(p);transfers.Remove(p);ledgers.Remove(p);publishers.Remove(p);continue;}
     try {
     int budget=32;
     long networkStart=System.Diagnostics.Stopwatch.GetTimestamp();
     while(budget-->0&&NetworkFrameBudgetRemaining(networkStart)&&p.Poll(out var frame)){
      if(HostHandleProfile(p,frame))continue;
      if(HostHandleCursor(p,frame))continue;
      if(LockstepHandleHostFrame(p,frame))continue;
       if(frame.Kind==Kind.Ping){if(frame.Payload.Length!=0)p.Dispose();continue;}
      if(frame.Kind==Kind.LobbyChat){if(!lobbyActive)LobbyWire.Chat(frame.Payload);continue;}
      // A guest that has not left the lobby yet (the colony is still on its way) may send a late screen
      // acknowledgement, pointer or setup status: harmless now. Dropping the guest for it made the new
      // colony reach guests only after their automatic reconnect.
      if(frame.Kind==Kind.LobbyScreenAck||frame.Kind==Kind.LobbyPoint||frame.Kind==Kind.LobbyStatus)continue;
      if(frame.Kind==Kind.VisualRequest){if(!worldBusy&&GuestMap(p) is Map requestedMap)VisualAssets.Request(p,frame.Payload,ledgers[p].Scope,requestedMap.uniqueID.ToString());continue;}
      if(frame.Kind==Kind.MapAck){if(!publishers[p].Acknowledge(frame.Payload))throw new InvalidDataException("Unexpected map acknowledgement");continue;}
      if(frame.Kind==Kind.MapRequest){if(frame.Payload.Length!=0)throw new InvalidDataException("Invalid map request");publishers[p].Recover();transfers.Remove(p);continue;}
      if(frame.Kind!=Kind.Command){p.Dispose();break;}
      var intent=IntentWire.Decode(frame.Payload);
      // The name shown with a chat line or a ping is the one the host knows the player by, not one the command claims.
      if(intent.Action==ActionKind.Dialog&&SignsName((DialogSync.Op)intent.Value))intent.Def=NameOf(p);
      bool allowed=AuthorityPolicy.Allows(intent,AllowControl,AllowOrders,AllowBuild)&&(AllowOrders||!ControlsPawn(intent))&&DevTools.GuestMay(intent)&&!TalksTooMuch(p,intent)&&ModHooks.GuestMayCall?.Invoke(intent)!=false;
      ClearReplies();
      var outcome=ledgers[p].Execute(intent,allowed,worldBusy?0:Find.TickManager.TicksGame,c=>worldBusy?"Host is saving or loading; issue a new order afterwards":LockstepEnqueueRemote(p,c));
      if(outcome.ProtocolViolation)throw new InvalidDataException(outcome.Reason);
      DevJournal.HostAdmission(intent,outcome,ledgers[p].Scope);
      p.Send(Kind.CommandResult,IntentWire.Encode(outcome));
      if(outcome.Accepted&&!outcome.Replayed&&intent.Action==ActionKind.World&&intent.Value==(int)WorldAction.SelectMap)CommitMap(p,intent.Option);
      if(outcome.Accepted&&!outcome.Replayed)SendReplies(p);
     }
     } catch(Exception e) { p.Dispose(); Log.Warning("[RimCoop] Guest rejected: "+e.Message); }
    }
    double now=Time.realtimeSinceStartup;
    if(now>=nextHostPing){nextHostPing=now+5;foreach(var guest in guests)guest.Send(Kind.Ping,Array.Empty<byte>());}
    HostSendRoster();PumpCursors();
    if(savingOnly||checkpointOnly||gravshipEvent)return;
#if RIMCOOP_QA
    QaHostAutosave();
#endif
    PumpNativeCheckpoints();LocalEditWatcher.Check();EditWatch.Flush();SharedTrade.Flush();GizmoInput.FlushMenus();Decisions.Update();LockstepPumpHost();SampleClock();
    // The panels sent to guests are only information: a mod that breaks one of them does not end the session.
    if(!worldBusy)try{HostFeeds(now);}catch(Exception e){Log.ErrorOnce("[RimCoop] Could not send the colony panels to guests: "+e,0x52435354);}
   }
   if(client!=null){
    LockstepPollClientLoad();
    if(!client.Connected){string reason=client.Error;client.Dispose();client=null;bool inSharedGame=nativeClientLoaded||LockstepIsGuest;LockstepReset();nativeClientLoaded=false;ScheduleRetry(reason);if(inSharedGame)LeaveToReconnect(reason);return;}
    if(Current.ProgramState==ProgramState.Playing&&!nativeClientLoaded&&!lockClientPending){Stop();Status="Connection stopped because a local colony was loaded";return;}
    double now=Time.realtimeSinceStartup;if(now>=nextPing){nextPing=now+5;client.Send(Kind.Ping,Array.Empty<byte>());}PumpCursors();
    if(now>=nextVisualRequest&&View!=null&&!remoteBusy){nextVisualRequest=now+0.1;int images=2;while(images-->0&&visualWanted.Count>0&&client.OutgoingCount<16)client.Send(Kind.VisualRequest,VisualWire.Request(ConnectionScope,View.Map,visualWanted.Dequeue()));}
    // On the higher speeds the host sends hundreds of small steps a second. A lower cap left them unread, the
    // transport stopped reading and the ping grew with the backlog. The time budget still bounds the frame.
    int budget=512;
    long networkStart=System.Diagnostics.Stopwatch.GetTimestamp();
    while(budget-->0&&NetworkFrameBudgetRemaining(networkStart)&&client.Poll(out var f)){
     if(f.Kind==Kind.Kick){HandleKicked();return;}
     if(f.Kind==Kind.Error){HandleHostError(Wire.Decode(f.Payload,r=>Wire.Text(r)));return;}
     if(ClientHandleRoster(f))continue;
     if(ClientHandleCursors(f))continue;
     if(ClientHandleSettingsChanged(f))return;
     if(LockstepHandleClientFrame(f))continue;
     if(f.Kind==Kind.Ping){if(f.Payload.Length!=0)throw new InvalidDataException("Invalid heartbeat");continue;}
     if(f.Kind==Kind.GameStateBegin||f.Kind==Kind.GameStateChunk||f.Kind==Kind.GameStateEnd){ReceiveNativeCheckpoint(f);continue;}
     if(f.Kind==Kind.WorldState){var state=WorldStateWire.Decode(f.Payload);ClearClientWorld(ConnectionScope!=state.Scope);ConnectionScope=state.Scope;remoteBusy=state.Busy;Status=state.Busy?"Host is saving or loading":"Waiting for restored world";continue;}
     if(f.Kind==Kind.LobbyScreen)continue;
     if(f.Kind==Kind.LobbyBlob){SetupMirror.ReceiveBlob(LobbyBlobWire.Decode(f.Payload));continue;}
     if(f.Kind==Kind.LobbyState){Lobby=LobbyWire.Decode(f.Payload);Status="Lobby · "+Lobby.Page;continue;}
     if(f.Kind==Kind.VisualState){var state=VisualWire.State(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Visuals=state;continue;}
     if(f.Kind==Kind.VisualAsset){var asset=VisualWire.Asset(f.Payload);if(asset.Scope==ConnectionScope&&asset.Map==View?.Map)VisualImages.Add(asset);continue;}
     if(f.Kind==Kind.PlanetState){var state=PlanetWire.Decode(f.Payload);if(state.Scope==ConnectionScope)Planet=state;continue;}
     if(f.Kind==Kind.NativePanel){var state=PlanetWire.Panel(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Native=state;continue;}
     if(f.Kind==Kind.ColonyInfo){var state=InfoWire.Overview(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Information=state;continue;}
     if(f.Kind==Kind.ObjectInfo){var state=InfoWire.Detail(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Details=state;continue;}
     if(f.Kind==Kind.BuildingState){var state=BuildingWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)BuildingSettings=state;continue;}
     if(f.Kind==Kind.PawnCareState){var state=PawnCareWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Care=state;continue;}
     if(f.Kind==Kind.PolicyEditorState){var state=PolicyEditorWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)PolicyEditor=state;continue;}
     if(f.Kind==Kind.PawnPolicyState){var state=PawnPolicyWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Policies=state;continue;}
     if(f.Kind==Kind.AreaState){var state=AreaWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Areas=state;continue;}
     if(f.Kind==Kind.ProductionState){var state=ProductionWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map)Production=state;continue;}
     if(f.Kind==Kind.ResearchState){var state=ResearchWire.Decode(f.Payload);if(state.Scope==ConnectionScope)Research=state;continue;}
     if(f.Kind==Kind.WorkState){var state=WorkWire.Decode(f.Payload);if(state.Scope==ConnectionScope&&state.Map==View?.Map){Works=state;ApplyNativeWork(state);}continue;}
     if(f.Kind==Kind.ZoneMenu){ZoneOptions=ZoneMenuWire.Decode(f.Payload);continue;}
     if(f.Kind==Kind.BuildMenu){BuildOptions=BuildMenuWire.Decode(f.Payload);}
     else if(f.Kind==Kind.Snapshot){var view=Wire.Snapshot(f.Payload);SetupMirror.Clear();Lobby=null;if(ConnectionScope!=view.Scope){lastCommand=null;commandId=0;LastOutcome=null;CommandStatus="";}ConnectionScope=view.Scope;View=view;ApplyNativeSnapshot(view);remoteBusy=false;Status=nativeClientLoaded?"Native colony · host tick "+View.Tick:"Live observer — host tick "+View.Tick;}
     else if(MapWire.IsMessage(f.Kind)){
      try{if(maps.Accept(f)){if(f.Kind==Kind.DeltaEnd)ClientDeltaCommits++;client.Send(Kind.MapAck,DeltaWire.Ack(maps.Current!));mapFailures=0;}}
      catch(Exception e) when(e is InvalidDataException||e is BaselineMismatch){if(++mapFailures>3)throw;ClientMapRecoveries++;maps.BeginRecovery();client.Send(Kind.MapRequest,Array.Empty<byte>());Status="Recovering map snapshot";}
     }
     else if(f.Kind==Kind.CommandResult){var result=IntentWire.Result(f.Payload);
#if RIMCOOP_QA
      QaResults.Add(result);
#endif
      if(result.Scope!=ConnectionScope)continue;DevJournal.GuestAdmission(result);LastOutcome=result;if(!result.Accepted&&!result.Replayed)Notify(result.Reason);else CommandStatus="Command "+result.Id+": "+result.Reason+(result.Replayed?" (cached)":"");}
     else throw new InvalidDataException("Unexpected server message");
    }
    if(lockClient!=null){LocalEditWatcher.Check();EditWatch.Flush();SharedTrade.Flush();GizmoInput.FlushMenus();Decisions.Update();LockstepPumpClient();SampleClock();}
   }
  }catch(Exception e){HandlePumpError(e);}
 }
 /// <summary>Guest, after the connection to a shared colony is gone: a copy is kept and the game goes to the menu.</summary>
 static void LeaveToReconnect(string reason){
  if(Current.ProgramState!=ProgramState.Playing)return;
  string backup=SaveGuestBackup();if(backup.Length>0)OfferTakeover(backup);returningToMenu=true;Status="Connection lost — returning to the main menu to reconnect: "+reason+(backup.Length>0?"\nYour copy of the colony was saved as \""+backup+"\"":"");GenScene.GoToMainMenu();
 }
 static readonly StepFailureBudget pumpFailures=new StepFailureBudget();
 /// <summary>
 /// An error in the per-frame session work. A few of them are recovered from (the host reloads everyone,
 /// a guest reconnects); one that keeps coming back ends the session.
 /// </summary>
 static void HandlePumpError(Exception e){
  Log.Warning("[RimCoop] "+e);
  CoopLog.Write("ERROR","Session error: "+e.GetType().Name+": "+e.Message);
  bool retry=pumpFailures.Take(Time.realtimeSinceStartup);
  try{
   if(retry&&server!=null&&!ClockFaulted&&!lobbyActive&&Current.ProgramState==ProgramState.Playing){RequestResync("host error: "+e.Message);return;}
   if(retry&&server==null&&client!=null){
    client.Dispose();client=null;bool inSharedGame=nativeClientLoaded||LockstepIsGuest;LockstepReset();nativeClientLoaded=false;ScheduleRetry(e.Message);
    if(inSharedGame)LeaveToReconnect(e.Message);return;
   }
  }catch(Exception second){Log.Warning("[RimCoop] Could not recover from the session error: "+second);}
  CoopSaveProtection.NoteFault();Stop();Status="Stopped: "+e.Message;
 }
 // The frame-count limit also bounds very small messages; finish a frame once dequeued.
 static bool NetworkFrameBudgetRemaining(long start) =>
  System.Diagnostics.Stopwatch.GetTimestamp() - start < System.Diagnostics.Stopwatch.Frequency / 500;
 // Window replies produced by the last executed command (inspect panels, policy editor, care, ...).
 static void ClearReplies(){PawnCareOrders.Reply=null;PolicyEditorOrders.Reply=null;BuildingOrders.Reply=null;ColonyInfoOrders.Reply=null;WorldOrders.Reply=null;}
 static void SendReplies(Peer p){if(WorldOrders.Reply is NativePanel native)p.Send(Kind.NativePanel,PlanetWire.Encode(native));if(ColonyInfoOrders.Reply is ObjectInfo detail)p.Send(Kind.ObjectInfo,InfoWire.Encode(detail));if(BuildingOrders.Reply is BuildingState building)p.Send(Kind.BuildingState,BuildingWire.Encode(building));if(PawnCareOrders.Reply is PawnCareState care)p.Send(Kind.PawnCareState,PawnCareWire.Encode(care));if(PolicyEditorOrders.Reply is PolicyEditorState editor)p.Send(Kind.PolicyEditorState,PolicyEditorWire.Encode(editor));ClearReplies();}
 static ColonyView Capture(Map? selectedMap=null,bool mapless=false){
  var map=mapless?null:selectedMap??Find.CurrentMap;
  var v=new ColonyView{Tick=Find.TickManager.TicksGame,Speed=Math.Min(3,(int)Find.TickManager.CurTimeSpeed),CanControl=AllowControl,CanOrder=AllowOrders,CanBuild=AllowBuild,ForcedPause=Find.TickManager.ForcePaused,PauseReason=Find.TickManager.ForcePaused?(Find.WindowStack.WindowsForcePause?"Host dialog pauses simulation":"Host world action pauses simulation"):""};
  if(map==null){v.PawnDigest=SyncDigest.Pawns(v.Pawns);return v;}v.Map=map.uniqueID.ToString();v.Width=map.Size.x;v.Height=map.Size.z;
  foreach(var p in map.mapPawns.AllPawnsSpawned.OrderBy(p=>p.thingIDNumber)){
   var pawn = CapturePawnState(p);
   pawn.Name = p.LabelShort;
   pawn.Def = p.def.defName;
   var drawPos = p.DrawPos;
   pawn.DrawX = Mathf.Clamp(drawPos.x, 0, map.Size.x);
   pawn.DrawZ = Mathf.Clamp(drawPos.z, 0, map.Size.z);
   pawn.Controllable = HostOrders.Controllable(p);
   pawn.Tasks = DesignationOrders.Marks(p, map);
   v.Pawns.Add(pawn);
  }v.PawnDigest=SyncDigest.Pawns(v.Pawns);return v;
 }

 static PawnView CapturePawnState(Pawn pawn) => new PawnView {
  Id = pawn.thingIDNumber,
  X = pawn.Position.x,
  Z = pawn.Position.z,
  Job = pawn.CurJob?.def.defName ?? "",
  Health = pawn.health.summaryHealth.SummaryHealthPercent,
  Dead = pawn.Dead,
  Drafted = pawn.Drafted,
  Downed = pawn.Downed,
  Relation = (byte)(pawn.Faction == Faction.OfPlayer ? 1 : pawn.HostileTo(Faction.OfPlayer) ? 2 : 0)
 };
}
public sealed partial class CoopWindow : Window {
 string address="127.0.0.1",port="30503",token=NewRoomCode();Vector2 scroll,lobbySaveScroll,lobbyMessagesScroll;bool mapTab=true;readonly ObserverMap observer=new ObserverMap();
 static string NewRoomCode(){using(var rng=RandomNumberGenerator.Create()){var bytes=new byte[4];const ulong range=1UL<<32,limit=range/1000000UL*1000000UL;uint value;do{rng.GetBytes(bytes);value=BitConverter.ToUInt32(bytes,0);}while((ulong)value>=limit);return (value%1000000U).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);}}
 static string SixDigits(string value){return new string((value??"").Where(char.IsDigit).Take(6).ToArray());}
 internal Func<MapView?>? MapSource = null;
 internal int SelectedPawn=>observer.SelectedPawn;
 internal void SelectPawn(int id)=>observer.SelectedPawn=id;
 public override void PostClose(){observer.Dispose();base.PostClose();}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1500,UI.screenWidth-30),Math.Min(1000,UI.screenHeight-30));
 public CoopWindow(){doCloseX=true;draggable=true;resizeable=false;}
 public override void DoWindowContents(Rect rect){
  if(Session.Hosting&&Session.LobbyActive){DrawLobby(rect,true);return;}
  if(Session.Connected&&Session.View==null){DrawLobby(rect,false);return;}
  if(Session.Connected&&Session.View!=null&&!connectionPanel&&!Session.LockstepIsGuest){DrawGame(rect);return;}
  if(connectionPanel&&Widgets.ButtonText(new Rect(rect.width-170,0,140,28),CoopUi.T("Ui.ReturnToColony")))connectionPanel=false;
  Widgets.Label(new Rect(0,0,rect.width-180,30),CoopUi.T("Ui.RimCoopMultiplayerLobbyAndColony"));
  float addressWidth=(rect.width-200)*0.7f;
  Widgets.Label(new Rect(0,35,65,25),CoopUi.T("Ui.Address"));address=Widgets.TextField(new Rect(65,35,addressWidth,28),address);
  float px=75+addressWidth;Widgets.Label(new Rect(px,35,45,25),CoopUi.T("Ui.Port"));port=Widgets.TextField(new Rect(px+45,35,80,28),port);
  Widgets.Label(new Rect(0,70,120,25),CoopUi.T("Ui.RoomCode6Digits"));token=SixDigits(Widgets.TextField(new Rect(125,70,rect.width-125,28),token));
  float bw=(rect.width-24)/4;
  if(Widgets.ButtonText(new Rect(0,105,bw,32),Current.ProgramState==ProgramState.Entry?CoopUi.T("Ui.HostLobby"):CoopUi.T("Ui.HostColony")))Run(()=>Session.Host(address,Port(),Token()));
  if(Widgets.ButtonText(new Rect(bw+8,105,bw,32),Session.Busy?CoopUi.T("Ui.Connecting"):CoopUi.T("Ui.Connect"))&&!Session.Busy)Run(()=>Session.Join(address,Port(),Token()));
  if(Widgets.ButtonText(new Rect((bw+8)*2,105,bw,32),CoopUi.T("Ui.Disconnect")))Session.Stop();
  if(Widgets.ButtonText(new Rect((bw+8)*3,105,bw,32),CoopUi.T("Ui.NewCode")))token=NewRoomCode();
  Widgets.Label(new Rect(0,145,rect.width,45),Session.Localize(Session.Status));
  if(Session.Hosting)Widgets.CheckboxLabeled(new Rect(0,195,rect.width/3-10,25),CoopUi.T("Ui.AllowPauseSpeed"),ref Session.AllowControl);
  if(Session.Hosting)Widgets.CheckboxLabeled(new Rect(rect.width/3,195,rect.width/3,25),CoopUi.T("Ui.AllowPawnOrders"),ref Session.AllowOrders);
  if(Session.Hosting)Widgets.CheckboxLabeled(new Rect(rect.width*2/3,195,rect.width/3,25),CoopUi.T("Ui.AllowColonyOrders"),ref Session.AllowBuild);
  if(Session.Hosting)Session.KeepPermissions();
  var v=Session.View;if(v==null){Widgets.Label(new Rect(0,205,rect.width,90),CoopUi.T("Ui.HostCreateALobbyFrom"));return;}
  Widgets.Label(new Rect(0,230,rect.width,25),CoopUi.T("Ui.Tick")+" "+v.Tick+" | "+CoopUi.T("Ui.Map_377")+" "+v.Map+" | "+v.Width+"×"+v.Height+" | "+CoopUi.T("Ui.Pawns_89c")+" "+v.Pawns.Count+" | "+CoopUi.T("Ui.Speed_92b")+" "+v.Speed+(v.ForcedPause?" | "+v.PauseReason:""));
  if(Session.Connected&&v.CanControl)for(int i=0;i<=3;i++){int s=i;if(Widgets.ButtonText(new Rect(i*75,260,70,28),i==0?CoopUi.T("Ui.Pause"):CoopUi.T("Ui.Speed")+" "+i))Session.Speed(s);}
  if(Session.Connected&&(v.CanBuild||v.CanOrder)&&Widgets.ButtonText(new Rect(rect.width-460,260,90,28),CoopUi.T("Ui.Areas"))){mapTab=true;observer.OpenAreas(v.Map);}
  if(Session.Connected&&v.CanBuild&&Widgets.ButtonText(new Rect(rect.width-365,260,95,28),CoopUi.T("Ui.Research")))Find.WindowStack.Add(new ResearchWindow());
  if(Session.Connected&&v.CanOrder&&Widgets.ButtonText(new Rect(rect.width-265,260,105,28),CoopUi.T("Ui.Assignments")))Find.WindowStack.Add(new WorkWindow());
  if(Widgets.ButtonText(new Rect(rect.width-150,260,70,28),CoopUi.T("Ui.Map")))mapTab=true;
  if(Widgets.ButtonText(new Rect(rect.width-75,260,70,28),CoopUi.T("Ui.Pawns")))mapTab=false;
  if(Session.Connected&&Widgets.ButtonText(new Rect(rect.width-120,295,115,28),CoopUi.T("Ui.ColonyInfo"))){mapTab=true;Find.WindowStack.Add(new ColonyInfoWindow((target,x,z)=>observer.Focus(target,x,z)));}
  Widgets.Label(new Rect(0,295,rect.width-130,28),Session.CommandStatus);
  if(mapTab){observer.Draw(new Rect(0,330,rect.width,Math.Max(80,rect.height-330)),MapSource!=null?MapSource():Session.Map,v);return;}
  var area=new Rect(0,300,rect.width,Math.Max(80,rect.height-300));var content=new Rect(0,0,area.width-20,Math.Max(area.height,v.Pawns.Count*27+30));
  Widgets.BeginScrollView(area,ref scroll,content);
  Widgets.Label(new Rect(0,0,content.width,25),CoopUi.T("Ui.PawnCoordinatesHealthCurrentJob"));
  for(int i=0;i<v.Pawns.Count;i++){var p=v.Pawns[i];Widgets.Label(new Rect(0,30+i*27,content.width,25),p.Name+" ["+p.Id+"] | "+p.X+", "+p.Z+" | "+(p.Health*100).ToString("F0")+"% | "+p.Job);}
  Widgets.EndScrollView();
 }
 void DrawLobby(Rect r,bool host){var state=Session.Lobby;Widgets.Label(new Rect(0,0,r.width-125,35),host?CoopUi.T("Ui.RimCoopPreGameLobby"):CoopUi.T("Ui.RimCoopConnectedToLobby"));if(Widgets.ButtonText(new Rect(r.width-120,0,115,28),host?CoopUi.T("Ui.CloseLobby"):CoopUi.T("Ui.Leave")))Session.Stop();if(state==null){Widgets.Label(new Rect(0,44,r.width,40),Session.Localize(Session.Status));return;}
  float left=host?Math.Min(400,r.width*0.4f):0;float rightX=host?left+15:0;float rightW=r.width-rightX;
  if(host){Widgets.Label(new Rect(0,42,left,30),CoopUi.T("Ui.Players")+" "+state.Players+" / 9");Widgets.Label(new Rect(0,74,left,38),state.Phase);Widgets.Label(new Rect(0,112,left,40),CoopUi.T("Ui.Address_303")+" "+state.Address+"\n"+CoopUi.T("Ui.Port_448")+" "+state.Port+" · "+CoopUi.T("Ui.Code")+" "+state.Code);if(Widgets.ButtonText(new Rect(0,157,left,34),CoopUi.T("Ui.CreateNewColony")))Session.CreateNewLobbyGame();Widgets.Label(new Rect(0,196,left,27),CoopUi.T("Ui.OrSelectAHostSave"));var saves=Session.LobbySaves();Widgets.BeginScrollView(new Rect(0,224,left,Math.Max(80,r.height-326)),ref lobbySaveScroll,new Rect(0,0,left-20,saves.Count*34));for(int i=0;i<saves.Count;i++){string save=saves[i];if(Widgets.ButtonText(new Rect(0,i*34,left-26,30),save+(save==state.Save?" · "+CoopUi.T("Ui.Selected"):"")))Session.SelectLobbySave(save);}Widgets.EndScrollView();if(Widgets.ButtonText(new Rect(0,r.height-88,left,34),CoopUi.T("Ui.LoadSelectedSave"))&&state.Save.Length>0)Session.LoadLobbySave();Widgets.Label(new Rect(0,r.height-50,left,42),CoopUi.T("Ui.ShareTheAddressPortAnd"));}
  else{float mirrorWidth=r.width*0.70f;rightX=mirrorWidth+14;rightW=r.width-rightX;Widgets.Label(new Rect(0,42,mirrorWidth,28),state.Phase+" · "+state.Players+" "+CoopUi.T("Ui.Players_291"));Widgets.Label(new Rect(0,72,mirrorWidth,30),CoopUi.T("Ui.Host")+" "+state.Address+":"+state.Port+" · "+CoopUi.T("Ui.Code")+" "+state.Code);Widgets.Label(new Rect(0,106,mirrorWidth,28),state.Page);var pageRect=new Rect(0,138,mirrorWidth,Math.Max(100,r.height-194));{Widgets.DrawMenuSection(pageRect);Widgets.Label(new Rect(12,150,mirrorWidth-24,Math.Max(80,pageRect.height-20)),state.Summary);}if(state.Save.Length>0)Widgets.Label(new Rect(0,r.height-48,mirrorWidth,32),CoopUi.T("Ui.HostSave")+" "+state.Save);}
  float chatY=42;float chatH=r.height-120;Widgets.Label(new Rect(rightX,chatY,rightW,28),CoopUi.T("Ui.DiscussTheSetupWithThe"));var contentH=Math.Max(chatH,state.Chat.Count*50+10);Widgets.BeginScrollView(new Rect(rightX,chatY+30,rightW,chatH-35),ref lobbyMessagesScroll,new Rect(0,0,rightW-24,contentH));for(int i=0;i<state.Chat.Count;i++){var line=state.Chat[i];float y=i*50;Widgets.Label(new Rect(4,y,rightW-34,20),line.Author);float textH=Math.Min(30,Text.CalcHeight(line.Text,rightW-38));Widgets.Label(new Rect(4,y+20,rightW-34,textH),line.Text);}Widgets.EndScrollView();float inputY=chatY+chatH;string input=Session.LobbyInput;input=Widgets.TextField(new Rect(rightX,inputY,rightW-100,30),input);if(Widgets.ButtonText(new Rect(rightX+rightW-92,inputY,92,30),CoopUi.T("Ui.Send"))){Session.SendLobbyChat(input);input="";}Session.LobbyInput=input;
 }
 int Port(){if(!int.TryParse(port,out int p)||p<1024||p>65535)throw new InvalidOperationException("Port must be 1024–65535");return p;}
 string Token(){token=SixDigits(token);if(token.Length!=6)throw new InvalidOperationException("Room code must contain exactly 6 digits");return token;}
 static void Run(Action action){try{action();}catch(Exception e){Session.Status=e.Message;}}
}
}
