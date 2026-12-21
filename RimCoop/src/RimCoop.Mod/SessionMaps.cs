using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using RimWorld;
using Verse;
using Frame=RimCoop.Core.Frame;
namespace RimCoop {
public static partial class Session {
 internal static bool VisualScope(Peer peer,string scope,string map)=>ledgers.TryGetValue(peer,out var ledger)&&ledger.Scope==scope&&selectedMaps.TryGetValue(peer,out var id)&&id==map&&!worldBusy;
 static double nextWorld;
 static readonly Dictionary<string,double> visualDue=new Dictionary<string,double>();
 static void WorldFeeds(double now){WorldOrders.StepPlanetImage();if(now<nextWorld)return;nextWorld=now+2;var state=WorldOrders.Capture();foreach(var peer in guests.Where(p=>p.Connected)){state.Scope=ledgers[peer].Scope;peer.Send(Kind.PlanetState,PlanetWire.Encode(state));if(state.Texture.Length>0)VisualAssets.Allow(peer,state.Texture);}}
 static readonly Dictionary<Peer,string> selectedMaps=new Dictionary<Peer,string>();
 internal static IEnumerable<Map> AccessibleMaps()=>Find.Maps.Where(m=>m.IsPlayerHome||m.mapPawns.AllPawnsSpawned.Any(p=>p.Faction==Faction.OfPlayer));
 static Map? GuestMap(Peer peer){if(selectedMaps.TryGetValue(peer,out string id)){var found=AccessibleMaps().FirstOrDefault(m=>m.uniqueID.ToString()==id);if(found!=null)return found;}var fallback=AccessibleMaps().FirstOrDefault(m=>m==Find.CurrentMap)??AccessibleMaps().FirstOrDefault();if(fallback!=null){if(selectedMaps.ContainsKey(peer))CommitMap(peer,fallback.uniqueID.ToString());else selectedMaps[peer]=fallback.uniqueID.ToString();}return fallback;}
 static string? ApplyRemote(Peer peer,Intent c){if(c.Action==ActionKind.World&&c.Value==(int)WorldAction.SelectMap)return SelectMap(c);if(c.Action==ActionKind.World)return HostOnlyScope.Run(()=>WorldOrders.Apply(c));var map=GuestMap(peer);if(map==null||map.uniqueID.ToString()!=c.Map)return "Select this map before issuing an order";return HostOnlyScope.Run(()=>MapContext.Run(map,()=>HostOrders.Apply(c)));}
 static string? SelectMap(Intent c){return AccessibleMaps().Any(m=>m.uniqueID.ToString()==c.Option)?null:"Map is no longer available to the colony";}
 static void CommitMap(Peer peer,string id){WorldOrders.Forget(ledgers[peer].Scope);VisualAssets.Forget(peer);visualDue.Remove(id);selectedMaps[peer]=id;transfers.Remove(peer);publishers[peer].Recover();ledgers[peer]=new CommandLedger(Guid.NewGuid().ToString("N"));peer.Send(Kind.WorldState,WorldStateWire.Encode(new WorldState{Scope=ledgers[peer].Scope,Busy=false}));nextSnapshot=nextMap=nextWork=nextPolicies=nextAreas=nextProduction=nextInformation=nextBuildMenu=0;}
 // In lockstep every guest runs the shared game itself, so the observer feeds (map snapshots and their
 // chunked transfer, images, work/policy/area/production/info tables, menus, research, planet) are not
 // needed. Guests only get a small colony snapshot: it carries the session scope their orders use and
 // the host tick shown in their HUD.
 static bool LegacyFeeds(){
#if RIMCOOP_QA
  return GenCommandLine.CommandLineArgPassed("rimcooplegacyfeeds");
#else
  return false;
#endif
 }
 static void LockstepFeeds(double now){
  if(now<nextSnapshot)return;nextSnapshot=now+1;View=Capture();
  foreach(var group in guests.Where(p=>p.Connected).Select(p=>new{Peer=p,Map=GuestMap(p)}).Where(e=>e.Map!=null).GroupBy(e=>e.Map!)){
   var snapshot=Capture(group.Key);
   foreach(var entry in group){snapshot.Scope=ledgers[entry.Peer].Scope;entry.Peer.Send(Kind.Snapshot,Wire.Snapshot(snapshot));}
  }
  // A guest with no map to look at (it joined while the gravship was flying and the colony has no map) still
  // needs a snapshot: it carries the scope the guest's orders are sent with (chat, presence, the cutscene).
  ColonyView? mapless=null;
  foreach(var peer in guests.Where(p=>p.Connected&&GuestMap(p)==null)){mapless??=Capture(mapless:true);mapless.Scope=ledgers[peer].Scope;peer.Send(Kind.Snapshot,Wire.Snapshot(mapless));}
 }
 static void HostFeeds(double now){
  if(lockHost!=null&&!LegacyFeeds()){LockstepFeeds(now);return;}
  if(now>=nextResearch){nextResearch=now+2;try{Research=ResearchOrders.Capture();foreach(var p in guests){Research.Scope=ledgers[p].Scope;p.Send(Kind.ResearchState,ResearchWire.Encode(Research));}Research.Scope="";}catch(Exception e){Log.Warning("[RimCoop] Research capture: "+e.Message);}}
  bool snapshots=now>=nextSnapshot,mapsDue=now>=nextMap,menus=now>=nextBuildMenu,assignments=now>=nextWork;
  if(snapshots){nextSnapshot=now+0.5;View=Capture();}if(mapsDue)nextMap=now+2;if(menus)nextBuildMenu=now+10;if(assignments)nextWork=now+2;
  var groups=guests.Where(p=>p.Connected).Select(p=>new{Peer=p,Map=GuestMap(p)}).Where(e=>e.Map!=null).GroupBy(e=>e.Map!);
  foreach(var group in groups){var map=group.Key;MapContext.Run(map,()=>{
   MapView? captured=null;if(mapsDue)try{captured=MapCapture.Capture(map,++revision);}catch(Exception e){Log.Warning("[RimCoop] Map capture: "+e.Message);}
   if(captured!=null&&map==Find.CurrentMap)hostMap=captured;
   VisualState? visual=null;if(captured!=null){string id=map.uniqueID.ToString();if(!visualDue.TryGetValue(id,out double due)||now>=due){visual=VisualAssets.Capture(map,captured);visualDue[id]=now+5;}}
   ColonyView? snapshot=snapshots?Capture(map):null;
   WorkState? work=null;PawnPolicyState? policies=null;AreaState? areas=null;ProductionState? production=null;ColonyInfo? information=null;byte[]? builds=null,zones=null;
   if(assignments){try{work=WorkOrders.Capture(map);}catch(Exception e){Log.Warning("[RimCoop] Work capture: "+e.Message);}try{policies=PawnPolicyOrders.Capture(map);}catch(Exception e){Log.Warning("[RimCoop] Policy capture: "+e.Message);}try{areas=AreaOrders.Capture(map);}catch(Exception e){Log.Warning("[RimCoop] Area capture: "+e.Message);}try{production=ProductionOrders.Capture(map);}catch(Exception e){Log.Warning("[RimCoop] Production capture: "+e.Message);}try{information=ColonyInfoOrders.Capture(map);}catch(Exception e){Log.Warning("[RimCoop] Information capture: "+e.Message);}}
   if(menus){try{builds=BuildMenuWire.Encode(BuildOrders.Catalogue());zones=ZoneMenuWire.Encode(ZoneOrders.Catalogue());}catch(Exception e){Log.Warning("[RimCoop] Catalogue capture: "+e.Message);}}
   foreach(var entry in group){var peer=entry.Peer;var scope=ledgers[peer].Scope;if(snapshot!=null){snapshot.Scope=scope;peer.Send(Kind.Snapshot,Wire.Snapshot(snapshot));}if(work!=null){work.Scope=scope;peer.Send(Kind.WorkState,WorkWire.Encode(work));}if(policies!=null){policies.Scope=scope;peer.Send(Kind.PawnPolicyState,PawnPolicyWire.Encode(policies));}if(areas!=null){areas.Scope=scope;peer.Send(Kind.AreaState,AreaWire.Encode(areas));}if(production!=null){production.Scope=scope;peer.Send(Kind.ProductionState,ProductionWire.Encode(production));}if(information!=null){information.Scope=scope;peer.Send(Kind.ColonyInfo,InfoWire.Encode(information));}if(builds!=null)peer.Send(Kind.BuildMenu,builds);if(zones!=null)peer.Send(Kind.ZoneMenu,zones);if(visual!=null){visual.Scope=scope;VisualAssets.Offer(peer,visual);}
    var publisher=publishers[peer];if(publisher.Pending!=null&&now-publisher.PendingSince>30){peer.Dispose();continue;}if(captured!=null&&!transfers.ContainsKey(peer)){var frames=publisher.Prepare(captured,now);if(frames!=null)transfers[peer]=new Queue<Frame>(frames);}
   }return true;
  });}
  foreach(var transfer in transfers.ToArray()){var p=transfer.Key;var queue=transfer.Value;int budget=8,bytes=128*1024;while(budget-->0&&bytes>0&&queue.Count>0&&p.Connected&&p.OutgoingCount<12){var f=queue.Dequeue();bytes-=f.Payload.Length;p.Send(f.Kind,f.Payload);}if(queue.Count==0||!p.Connected)transfers.Remove(p);}
  WorldFeeds(now);VisualAssets.FlushRequests();
 }
}
}
