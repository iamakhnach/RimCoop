using System.Threading;
using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
using RimCoop.Core;
using System.Text;
int passed=0;
// Recorded on a Mac (ARM). The same checks run on Windows or Linux must produce it.
const ulong SharedMathFingerprint=0x0B155D6EE2567173UL;
void Check(string name,Action action){action();passed++;Console.WriteLine("PASS "+name);}
void Assert(bool value){if(!value)throw new Exception("Assertion failed");}
void Reject(Action action){try{action();}catch(InvalidDataException){return;}catch(JoinRefusedException){return;}catch(ProtocolMismatchException){return;}catch(EndOfStreamException){return;}throw new Exception("Malformed data accepted");}
Frame F(Kind k,byte[] data)=>new Frame{Kind=k,Sequence=1,Payload=data};
byte[] Encode(Frame f){using var s=new MemoryStream();Wire.Write(s,f);return s.ToArray();}
Check("squads: who may order, who may assign, squad chat",()=>{
 Assert(SquadRules.MayOrder(0,0)&&SquadRules.MayOrder(2,0)&&SquadRules.MayOrder(2,2));
 Assert(!SquadRules.MayOrder(1,2)&&!SquadRules.MayOrder(0,1));
 Assert(SquadRules.MayAssignPlayer(true,4)&&!SquadRules.MayAssignPlayer(true,5)&&!SquadRules.MayAssignPlayer(false,1));
 Assert(SquadRules.MayAssignPawn(true,0,2,3)&&SquadRules.MayAssignPawn(false,1,0,1)&&SquadRules.MayAssignPawn(false,1,1,2)&&SquadRules.MayAssignPawn(false,1,1,0));
 Assert(!SquadRules.MayAssignPawn(false,1,0,2)&&!SquadRules.MayAssignPawn(false,1,2,1)&&!SquadRules.MayAssignPawn(false,0,0,0)&&!SquadRules.MayAssignPawn(true,1,0,-1));
 Assert(SquadRules.TeamChat("/t go",out var en)&&en=="go"&&SquadRules.TeamChat("/О идём",out var ru)&&ru=="идём"&&!SquadRules.TeamChat("go /t",out var all)&&all=="go /t");
 var squad=new Intent{Action=ActionKind.Dialog,Value=AuthorityPolicy.DialogSquad};
 Assert(AuthorityPolicy.Allows(squad,false,false,false));
});
Check("desync class: what a silent repair may copy",()=>{
 const string host="colony.tick=60\ncolony.rand=1:5\ncolony.research=A:10\ncolony.ids=Thing:10 Job:5\nmap0.hash=AA\nmap0.hash.things=BB\nmap0.hash.pawns=CC\nmap0.things.Filth_Dirt=3\nmap0.things.Steel=2\nmap0.area.Area_Home/1=10\nmap0.zone.4=Zone_Stockpile 9";
 DesyncClass Of(params (string from,string to)[] changes){var g=host;foreach(var c in changes)g=g.Replace(c.from,c.to);return DesyncClass.Of(host,g,n=>n.StartsWith("Filth_"));}
 var research=Of(("research=A:10","research=A:12"),("rand=1:5","rand=1:9"));
 Assert(research.Repairable&&research.Research&&research.Parts.SetEquals(new[]{"rand","research"}));
 var filth=Of(("Filth_Dirt=3","Filth_Dirt=4"),("hash=AA","hash=AB"),("hash.things=BB","hash.things=BC"),("Thing:10","Thing:11"));
 Assert(filth.Repairable&&filth.Filth.SetEquals(new[]{0}));
 var area=Of(("Area_Home/1=10","Area_Home/1=11"),("hash=AA","hash=AB"));
 Assert(area.Repairable&&area.Areas.SetEquals(new[]{(0,1)}));
 Assert(Of(("Zone_Stockpile 9","Zone_Stockpile 8"),("hash=AA","hash=AB")).Zones.SetEquals(new[]{(0,4)}));
 Assert(Of(("rand=1:5","rand=1:9")).Blocker=="rand-only");
 Assert(Of(("Steel=2","Steel=3")).Blocker=="things");
 Assert(Of(("hash.pawns=CC","hash.pawns=CD")).Blocker=="pawns");
 Assert(Of(("Job:5","Job:6"),("research=A:10","research=A:12")).Blocker=="ids");
 Assert(Of(("Thing:10","Thing:11"),("research=A:10","research=A:12")).Blocker=="ids");
 Assert(Of(("hash=AA","hash=AB"),("research=A:10","research=A:12")).Blocker=="unexplained-map");
 Assert(Of().Blocker=="nothing-to-copy"&&!DesyncClass.Of("","",n=>false).Repairable);
});
Check("desync class: a local notification does not block a policy repair",()=>{
 const string host="colony.ids=Thing:10 Job:5 Message:74\ncolony.settings=host\nsettings.policy.apparel.1 Any=host";
 const string guest="colony.ids=Thing:10 Job:5 Message:75\ncolony.settings=guest\nsettings.policy.apparel.1 Any=guest";
 var policy=DesyncClass.Of(host,guest,_=>false);
 Assert(policy.Repairable&&policy.Parts.SetEquals(new[]{"settings"})&&policy.Settings.Count==1);
 var jobs=DesyncClass.Of(host,guest.Replace("Job:5","Job:6"),_=>false);
 Assert(!jobs.Repairable&&jobs.Blocker=="ids");
});
Check("repair wire: round trip, broken data refused",()=>{
 var order=new RepairOrder{Checkpoint=7,Batch=9,Tick=120,NextThingId=55,Research=true,ResearchProject="A",ResearchProgress=1.5f};
 order.Settings.Add(new RepairSetting{Key="settings.x",Hash="H",State=new(){new("@defs",new string('a',20000))}});
 order.Filth.Add(new RepairFilthLayer{Map=1,Items={new RepairFilth{Id=3,Def="Filth_Dirt",X=1,Z=2,Thickness=2}}});
 order.Marks.Add(new RepairMarks{Map=1,Items={new RepairMark{Def="Mine",X=4,Z=5}}});
 order.Zones.Add(new RepairCells{Map=1,Id=2,Cells={3,4}});order.Areas.Add(new RepairCells{Map=1,Id=3});
 var back=RepairWire.Decode(RepairWire.Encode(order));
 Assert(back.Batch==9&&back.NextThingId==55&&back.ResearchProgress==1.5f&&back.Settings[0].State[0].Value.Length==20000&&back.Filth[0].Items[0].Id==3&&back.Marks[0].Items[0].Z==5&&back.Zones[0].Cells.Count==2&&back.Areas[0].Id==3);
 bool refused=false;try{RepairWire.Decode(new byte[]{1,2,3});}catch(Exception){refused=true;}Assert(refused);
});
Check("mod starts: newest first, a list once, the newest other",()=>{
 var lines=ModStarts.Add(new string[0],"1",new[]{"a","b"});
 lines=ModStarts.Add(lines,"2",new[]{"a"});
 lines=ModStarts.Add(lines,"3",new[]{"A","B"});
 Assert(lines.Count==2&&lines[0]=="3|A,B"&&ModStarts.Other(lines,new[]{"a","b"}) is {When:"2"});
 Assert(ModStarts.Other(ModStarts.Add(new string[0],"1",new[]{"a"}),new[]{"a"})==null);
 for(int i=0;i<9;i++)lines=ModStarts.Add(lines,"x",new[]{"m"+i});
 Assert(lines.Count==ModStarts.Kept);
});
Check("mod translations: language, name",()=>{
 var all=ModTranslations.Languages;
 var ru=all[ModTranslations.Of("Russian (Русский)")];var zh=all[ModTranslations.Of("ChineseSimplified (简体中文)")];
 Assert(ru.Code=="ru"&&zh.Code=="zh"&&all[ModTranslations.Of("Klingon")].Code=="en");
 Assert(ModTranslations.Speaks(ru,"[sbz] Fridge RUS","")&&ModTranslations.Speaks(ru,"Холодильник","")&&!ModTranslations.Speaks(ru,"Fridge","A fridge."));
 Assert(ModTranslations.Speaks(zh,"Fridge 汉化","")&&!ModTranslations.Speaks(zh,"Fridge rus",""));
 Assert(ModTranslations.Names("Vanilla Furniture Expanded - Russian","Vanilla Furniture Expanded")&&!ModTranslations.Names("Fridge rus","Vanilla Furniture Expanded"));
});
Check("mod search: fields, typos, layout, initials, exclusions",()=>{
 var doc=new ModSearchDoc("Vanilla Furniture Expanded","Oskar Potocki, Taranchuk","vanillaexpanded.vfecore","Добавляет много мебели: столы, стулья и ёлку.");
 ModSearchHit Hit(string q){Assert(new ModSearch(q).Match(doc,out var h));return h;}
 void No(string q)=>Assert(!new ModSearch(q).Match(doc,out _));
 Assert(Hit("furniture").Fields==ModSearchField.Name&&!Hit("furniture").Inexact);
 Assert(Hit("vfe").Fields==ModSearchField.Name);
 Assert(Hit("oskar").Fields==ModSearchField.Author&&Hit("@taranchuk").Fields==ModSearchField.Author&&Hit("автор: oskar").Fields==ModSearchField.Author);
 Assert(Hit("furnitrue").Inexact&&Hit("oscar").Fields==ModSearchField.Author);
 Assert(Hit("агктшегку").Inexact&&Hit("агктшегку").Fields==ModSearchField.Name);
 Assert(Hit("елку").Fields==ModSearchField.Description&&Hit("елку").Snippet.Contains("ёлку"));
 Assert(Hit("furniture oskar стулья").Fields==(ModSearchField.Name|ModSearchField.Author|ModSearchField.Description));
 Assert(Hit("vfecore").Fields==ModSearchField.PackageId);
 No("weapons");No("furniture weapons");No("furniture -oskar");No("author:furniture");No("стуля");
 Assert(Hit("furniture").Score>Hit("мебели").Score&&new ModSearch("  ").Empty);
 // Dependencies answer only when asked for by name; tags answer any query.
 var needs=new ModSearchDoc("Wall Lights","someone","x.lights","",dependencies:"Harmony brrainz.harmony",tags:"свет уют");
 Assert(!new ModSearch("harmony").Match(needs,out _));
 Assert(new ModSearch("зависимость:harmony").Match(needs,out var dep)&&dep.Fields==ModSearchField.Dependency);
 Assert(new ModSearch("уют").Match(needs,out var tag)&&tag.Fields==ModSearchField.Tag);
 Assert(new ModSearch("tag:свет").Match(needs,out _)&&!new ModSearch("тег:мебель").Match(needs,out _));
});
Check("mod list history: undo, redo and unsaved changes",()=>{
 var h=new ModListHistory();
 h.Record(new[]{"a","b","c","d"});h.Record(new[]{"a","b","c","d"});Assert(!h.CanUndo);
 h.Record(new[]{"d","a","b","c"});h.Record(new[]{"d","a","c","e"});
 var changes=ModListChanges.Between(h.Opened,new[]{"d","a","c","e"});
 Assert(changes.Moved.SequenceEqual(new[]{"d"})&&changes.Enabled.SequenceEqual(new[]{"e"})&&changes.Disabled.SequenceEqual(new[]{"b"})&&changes.Count==3);
 Assert(h.Undo()!.SequenceEqual(new[]{"d","a","b","c"})&&h.Undo()!.SequenceEqual(h.Opened)&&h.Undo()==null&&h.CanRedo);
 Assert(h.Redo()!.SequenceEqual(new[]{"d","a","b","c"}));
 h.Restored(new[]{"d","a","b"});h.Record(new[]{"d","a","b"});Assert(h.CanRedo);
 h.Record(new[]{"a"});Assert(!h.CanRedo&&h.Undo()!.SequenceEqual(new[]{"d","a","b"}));
 h.Reset();Assert(!h.CanUndo&&!h.CanRedo&&ModListChanges.Between(h.Opened,new string[0]).Count==0);
});
Check("mod place: RimCoop and Connector stay right after the game",()=>{
 const string H="brrainz.harmony",R="stickeers.rimcoop",C="stickeers.rimcoop.connector";
 // Core and the DLCs are official; "pre" loads before the game, "lib" before RimCoop, and "base" is what "lib" needs.
 ModPlaceEntry M(string id)=>new ModPlaceEntry(id,id=="core"||id.StartsWith("dlc"),
  id=="pre"?new[]{"core"}:id=="lib"?new[]{"Stickeers.RimCoop"}:null,id=="lib"?new[]{"base"}:id.StartsWith(R)?new[]{H}:null);
 List<ModPlaceEntry> L(string ids)=>ids.Replace("H",H).Replace("RC",C).Replace("RR",R).Split(' ').Select(M).ToList();
 void Gives(string from,string to){
  var placed=ModPlace.Arrange(L(from));
  if(!placed.Select(m=>m.Id).SequenceEqual(L(to).Select(m=>m.Id)))throw new Exception(from+" -> "+string.Join(" ",placed.Select(m=>m.Id)));
  Assert(ModPlace.InPlace(placed)&&ModPlace.Arrange(placed).SequenceEqual(placed));
 }
 Gives("H core dlc1 dlc2 RR RC a b","H core dlc1 dlc2 RR RC a b");
 Gives("H core dlc1 a RR b RC","H core dlc1 RR RC a b");
 Gives("H core RC a RR","H core RR RC a");
 Gives("RR RC H core dlc1 a","H core dlc1 RR RC a");
 Gives("H core RR RC a dlc1 b","H core dlc1 RR RC a b");
 Gives("core RR a H","H core RR a");
 // Without Connector, without RimCoop, without either, without the game.
 Gives("H core a RR b","H core RR a b");
 Gives("H core a RC b","H core RC a b");
 Gives("core a H dlc1","core a H dlc1");
 Gives("a RR","a RR");
 // A second copy of the mod has the game's ending.
 Gives("H core a RR_steam RC_steam","H core RR_steam RC_steam a");
 // Mods above the game stay; so do the ones RimCoop must follow, but not the ones only standing there.
 Gives("pre H x core a RR RC","pre H x core RR RC a");
 Gives("H core base a lib RR RC b","H core base lib RR RC a b");
 Gives("H core RR RC a lib","H core RR RC a lib");

 ModPlaceRefusal Try(string ids,int from,int to)=>ModPlace.Refusal(L(ids),from,to);
 const string good="H core dlc1 RR RC a b";
 Assert(Try(good,3,7)==ModPlaceRefusal.RimCoop&&Try(good,3,5)==ModPlaceRefusal.RimCoop&&Try(good,3,0)==ModPlaceRefusal.RimCoop);
 Assert(Try(good,4,7)==ModPlaceRefusal.Connector&&Try(good,4,3)==ModPlaceRefusal.Connector);
 Assert(Try(good,5,3)==ModPlaceRefusal.Other&&Try(good,5,4)==ModPlaceRefusal.Other&&Try(good,6,2)==ModPlaceRefusal.Other);
 Assert(Try(good,0,7)==ModPlaceRefusal.Harmony&&Try(good,1,0)==ModPlaceRefusal.OfficialBeforeHarmony&&Try(good,2,7)==ModPlaceRefusal.OfficialAfterRimCoop);
 // Allowed: other mods among themselves, above the game, and a drop on the same spot.
 Assert(Try(good,6,5)==ModPlaceRefusal.None&&Try(good,5,7)==ModPlaceRefusal.None&&Try(good,5,1)==ModPlaceRefusal.None&&Try(good,3,4)==ModPlaceRefusal.None);
 Assert(Try("H core RR a lib",4,2)==ModPlaceRefusal.None);
 // A list that is out of order refuses nothing; no RimCoop, no rules.
 Assert(Try("H core a RR b",3,5)==ModPlaceRefusal.None&&Try("H core a b",3,0)==ModPlaceRefusal.None&&Try(good,9,0)==ModPlaceRefusal.None);
});
Check("snapshot roundtrip with Unicode and identities",()=>{
 var v=new ColonyView{Tick=125,Speed=2,Width=250,Height=250,Map="колония",CanControl=true};v.Pawns.Add(new PawnView{Id=42,X=3,Z=4,Name="Иван 🐈",Health=0.5f,Job="Haul"});
 var copy=Wire.Snapshot(Wire.Snapshot(v));Assert(copy.Tick==125&&copy.Pawns[0].Name==v.Pawns[0].Name&&copy.CanControl);
});
Check("pawn digest is order-independent and detects gameplay state changes",()=>{var a=new PawnView{Id=2,X=3,Z=4,Job="Haul",Health=0.9f,Drafted=true};var b=new PawnView{Id=1,X=1,Z=2,Job="Idle",Health=1};var first=SyncDigest.Pawns(new[]{a,b});Assert(first==SyncDigest.Pawns(new[]{b,a})&&SyncDigest.Valid(first));b.X++;Assert(first!=SyncDigest.Pawns(new[]{b,a}));});
Check("diagnostic journal bounds work per tick and preserves chronological order", () => {
 var trace = new TickTraceBuffer();
 trace.Add(2, "first");
 for (int i = 0; i < TickTraceBuffer.EventsPerTick + 1; i++) trace.Add(3, "op" + i);
 trace.Add(4, "last\nline");
 var lines = trace.Lines(4).ToArray();
 Assert(lines.Length == TickTraceBuffer.EventsPerTick + 3);
 Assert(lines[0].EndsWith("=first") && lines[lines.Length - 2].EndsWith(".overflow=1"));
 Assert(lines.Last().EndsWith("=last line"));
 trace.Advance(2 + TickTraceBuffer.Window);
 Assert(!trace.Lines(2 + TickTraceBuffer.Window).Any(line => line.EndsWith("=first")));
 Assert(!trace.Reserve(2));
 trace.Advance(2000);
 Assert(!trace.Lines(2000).Any());
 trace.Clear();
 trace.Add(5, "new checkpoint");
 Assert(trace.Lines(5).Single().EndsWith("=new checkpoint"));
});
Check("snapshot carries and validates pawn digest",()=>{var v=new ColonyView{Width=10,Height=10};v.Pawns.Add(new PawnView{Id=7,X=2,Z=3,Health=1,Job="Idle"});var copy=Wire.Snapshot(Wire.Snapshot(v));Assert(copy.PawnDigest==SyncDigest.Pawns(copy.Pawns)&&SyncDigest.Valid(copy.PawnDigest));var bytes=Wire.Snapshot(v);bytes[bytes.Length-60]^=1;Reject(()=>Wire.Snapshot(bytes));});
Check("lobby setup UI and world mirror state roundtrip",()=>{var state=new LobbyState{Phase="Creating world",Page="Create world",PageType="RimWorld.Page_CreateWorldParams",Scenario="Crashlanded\tScenario_Crashlanded",Storyteller="Cassandra",Difficulty="Rough",MapSize=250,StartingTile=-1,Address="127.0.0.1",Port=30503,Code="123456",Players=2};state.UiFields.Add(new LobbyUiField{Name="seedString",Type="System.String",Value="Иван seed"});state.UiFields.Add(new LobbyUiField{Name="planetCoverage",Type="System.Single",Value="0.5"});state.WorldFields.Add(new LobbyUiField{Name="factions",Type="System.Collections.Generic.List`1[[RimWorld.FactionDef]]",Value="Faction_Ancients\nFaction_Pirate"});state.Chat.Add(new LobbyLine{Author="Host",Text="Looks good"});var copy=LobbyWire.Decode(LobbyWire.Encode(state));Assert(copy.PageType==state.PageType&&copy.UiFields.Count==2&&copy.UiFields[0].Value=="Иван seed"&&copy.WorldFields.Count==1&&copy.Scenario==state.Scenario&&copy.Storyteller==state.Storyteller&&copy.MapSize==250&&copy.Chat[0].Text=="Looks good"&&copy.Code=="123456"&&copy.Port==30503);});
Check("native game checkpoint transfers in bounded ordered chunks",()=>{var data=Enumerable.Range(0,GameCheckpointWire.ChunkBytes+37).Select(i=>(byte)(i*31)).ToArray();var frames=GameCheckpointWire.Encode(9,data);var receiver=new GameCheckpointReceiver();byte[]? result=null;foreach(var frame in frames)result=receiver.Accept(frame)??result;Assert(result!=null&&result.SequenceEqual(data)&&!receiver.Active);});
Check("native game checkpoint rejects reordered chunks",()=>{var frames=GameCheckpointWire.Encode(10,new byte[GameCheckpointWire.ChunkBytes+5]);var receiver=new GameCheckpointReceiver();receiver.Accept(frames[0]);Reject(()=>receiver.Accept(frames[2]));});
Check("native game checkpoint rejects checksum mismatch",()=>{var frames=GameCheckpointWire.Encode(11,new byte[]{1,2,3,4});var payload=(byte[])frames[1].Payload.Clone();payload[payload.Length-1]^=1;frames[1].Payload=payload;var receiver=new GameCheckpointReceiver();receiver.Accept(frames[0]);receiver.Accept(frames[1]);Reject(()=>receiver.Accept(frames[2]));});
Check("a last message is written before the connection closes",()=>{for(int i=0;i<50;i++){var sink=new SinkStream();bool closed=false;var peer=new Peer(sink,()=>{closed=true;sink.Unblock();});peer.SendAndClose(Kind.Error,Wire.Payload(w=>Wire.Text(w,"why")));peer.Send(Kind.Ping,Array.Empty<byte>());Assert(SpinWait.SpinUntil(()=>closed,2000));var bytes=new MemoryStream(sink.Written);var frame=Wire.Read(bytes);while(frame.Kind!=Kind.Error)frame=Wire.Read(bytes);Assert(Wire.Decode(frame.Payload,r=>Wire.Text(r))=="why"&&bytes.Position==bytes.Length);}});
Check("chat, pings and presence need no host permission",()=>{Intent Dialog(int op)=>new Intent{Id=1,Action=ActionKind.Dialog,Value=op};foreach(int op in new[]{AuthorityPolicy.DialogPresence,AuthorityPolicy.DialogChat,AuthorityPolicy.DialogPing})Assert(AuthorityPolicy.Allows(Dialog(op),false,false,false));Assert(!AuthorityPolicy.Allows(Dialog(0),true,true,false));});
Check("settings are copied without keys, and each player keeps their own",()=>{
 byte[] B(string xml)=>System.Text.Encoding.UTF8.GetBytes(xml);string T(byte[] x)=>System.Text.Encoding.UTF8.GetString(x);
 var host=B("<S><M><speed>2</speed><OpenAIKey>abcd1234abcd1234abcd</OpenAIKey><service>q7Rk2Lm9Xb4Tn8Wc1Zp6Hd3F</service><keys><li>openai password</li></keys><values><li>hunter2</li></values></M></S>");
 var cut=new System.Collections.Generic.List<string>();var sent=SecretSettings.Strip(host,cut)!;
 Assert(cut.Count==3&&T(sent).Contains("<speed>2</speed>")&&!T(sent).Contains("abcd1234")&&!T(sent).Contains("q7Rk2")&&!T(sent).Contains("hunter2"));
 Assert(SecretSettings.Digest(sent)==SecretSettings.Digest(host));
 var guest=B("<S>\r\n <M>\r\n  <speed>9</speed>\r\n  <OpenAIKey>zzzz9999zzzz9999zzzz</OpenAIKey>\r\n </M>\r\n</S>");
 var merged=SecretSettings.KeepOwn(sent,guest);
 Assert(T(merged).Contains("zzzz9999")&&T(merged).Contains("<speed>2</speed>")&&SecretSettings.Digest(merged)==SecretSettings.Digest(host));
 var only=SecretSettings.OnlySecrets(guest)!;Assert(T(only).Contains("zzzz9999")&&!T(only).Contains("speed")&&SecretSettings.Digest(only)==null);
 var plain=B("<S><showSecretPassages>False</showSecretPassages><secretCount>5</secretCount><toggleKey>LeftShift</toggleKey><li>VFE_PowerGenerator2</li><name>RimWorld15CompatibilityPatch2</name><id>12345678901234567890</id><guid>3f9a1c7e-5b2d-4f8a-9c0e-1b6d7a2f4c8e</guid></S>");
 Assert(ReferenceEquals(SecretSettings.Strip(plain),plain));
 // A dictionary's secret goes back under its own name, wherever that name stands in the host's file.
 var hostMap=SecretSettings.Strip(B("<S><keys><li>colour</li><li>api_key</li></keys><values><li>red</li><li>hostsecret</li></values></S>"))!;
 var ownMap=B("<S><keys><li>api_key</li><li>colour</li></keys><values><li>mysecret</li><li>blue</li></values></S>");
 Assert(T(SecretSettings.KeepOwn(hostMap,ownMap)).Contains("<values><li>red</li><li>mysecret</li></values>"));
 // A block holding only a key: the host need not have it, and the settings still match after it is put back.
 var bare=B("<S><speed>2</speed></S>");var nested=B("<S><speed>9</speed><net Class=\"N\"><password>own</password></net></S>");
 var back=SecretSettings.KeepOwn(bare,nested);
 Assert(T(back).Contains("<net Class=\"N\"><password>own</password></net>")&&SecretSettings.Digest(back)==SecretSettings.Digest(bare));
 Assert(SecretSettings.IsSecret("discordWebhook","https://x")&&SecretSettings.IsSecret("x","ghp_abcdefghijklmnopqrstu")&&!SecretSettings.IsSecret("apiKey",""));
});
Check("a folder on this computer kept in settings is neither sent nor compared",()=>{
 byte[] B(string xml)=>System.Text.Encoding.UTF8.GetBytes(xml);string T(byte[] x)=>System.Text.Encoding.UTF8.GetString(x);
 var host=B("<S><M><level>2</level><logDirectory>/Users/anna/Library/RimWorld/RimLogging</logDirectory></M></S>");
 var guest=B("<S><M><level>2</level><logDirectory>C:\\Users\\boris\\AppData\\RimLogging</logDirectory></M></S>");
 Assert(SecretSettings.Digest(host)==SecretSettings.Digest(guest));
 Assert(SecretSettings.Digest(host)==SecretSettings.Digest(B("<S><M><level>2</level><logDirectory /></M></S>")));
 var sent=SecretSettings.Strip(host)!;Assert(!T(sent).Contains("anna"));
 var merged=SecretSettings.KeepOwn(sent,guest);Assert(T(merged).Contains("boris")&&SecretSettings.Digest(merged)==SecretSettings.Digest(host));
 // Paths inside the game's content are settings like any other.
 var content=B("<S><M><texPath>Things/Item/A</texPath></M></S>");
 Assert(ReferenceEquals(SecretSettings.Strip(content),content)&&SecretSettings.Digest(content)!=SecretSettings.Digest(B("<S><M><texPath>Things/Item/B</texPath></M></S>")));
});
Check("a small frame cannot unpack without limit",()=>{var ms=new MemoryStream();using(var gz=new System.IO.Compression.GZipStream(ms,System.IO.Compression.CompressionLevel.Optimal,true))using(var w=new BinaryWriter(gz)){w.Write("modlist-1");w.Write(new string('a',ModListWire.MaxListUnpacked+1));}bool refused=false;try{ModListWire.Decode(ms.ToArray());}catch(InvalidDataException){refused=true;}Assert(refused);});
Check("a report line loses addresses and ids",()=>{foreach(var line in new[]{"Connecting to home.example.org:25555","joining 192.168.1.5:25555","peer fe80::1a2b:3c4d","peer 2001:db8:0:1:2:3:4:5","steam:76561198000000001 left"})Assert(Redact.Line(line)!=line&&!Redact.Line(line).Contains("example")&&!Redact.Line(line).Contains("db8")&&!Redact.Line(line).Contains("fe80")&&!Redact.Line(line).Contains("7656"));Assert(Redact.Line("12:34:56.789 | CoopMod::Update ran")=="12:34:56.789 | CoopMod::Update ran");});
Check("older colony copies are moved aside, not deleted",()=>{string dir=Path.Combine(Path.GetTempPath(),"rimcoop-shelf-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);try{for(int i=0;i<7;i++){string f=Path.Combine(dir,"RimCoop Town 2026-12-16 10-0"+i+".rws");File.WriteAllText(f,"x");File.SetLastWriteTimeUtc(f,DateTime.UtcNow.AddMinutes(i-10));}File.WriteAllText(Path.Combine(dir,"My save.rws"),"x");File.WriteAllText(Path.Combine(dir,"RimCoop mine.rws"),"x");Assert(BackupShelf.Tidy(dir)==2&&Directory.GetFiles(dir).Length==7&&File.Exists(Path.Combine(dir,BackupShelf.Folder,"RimCoop Town 2026-12-16 10-00.rws"))&&BackupShelf.Tidy(dir)==0);}finally{Directory.Delete(dir,true);}});
Check("fragmented TCP reads",()=>{var f=Wire.Read(new Fragmented(Encode(F(Kind.Ping,Array.Empty<byte>()))));Assert(f.Kind==Kind.Ping);});
Check("oversized frame rejected before allocation",()=>Reject(()=>Wire.Read(new MemoryStream(BitConverter.GetBytes(Wire.MaxFrame+1)))));
Check("negative frame length rejected",()=>Reject(()=>Wire.Read(new MemoryStream(BitConverter.GetBytes(-1)))));
Check("truncated frame rejected",()=>Reject(()=>Wire.Read(new MemoryStream(Encode(F(Kind.Ping,Array.Empty<byte>())).Take(10).ToArray()))));
Check("unknown message rejected",()=>{var b=Encode(F(Kind.Ping,Array.Empty<byte>()));b[12]=255;Reject(()=>Wire.Read(new MemoryStream(b)));});
Check("wrong protocol rejected",()=>{var b=Encode(F(Kind.Ping,Array.Empty<byte>()));b[8]=99;Reject(()=>Wire.Read(new MemoryStream(b)));});
Check("wrong token rejected",()=>Reject(()=>Wire.CheckHello(F(Kind.Hello,Wire.Hello("bad","hash")),"good","hash")));
Check("different build rejected",()=>Reject(()=>Wire.CheckHello(F(Kind.Hello,Wire.Hello("good","other")),"good","hash")));
Check("a mods refusal carries the guest's mod list",()=>{var saved=Wire.LocalModList;try{Wire.LocalModList=new byte[]{1,2,3};try{Wire.CheckHello(F(Kind.Hello,Wire.Hello("good","other")),"good","hash");Assert(false);}catch(JoinRefusedException e){Assert(e.Code==Wire.RefuseMods&&e.Extra.Length==3&&e.Extra[2]==3);}Wire.CheckHello(F(Kind.Hello,Wire.Hello("good","hash")),"good","hash");}finally{Wire.LocalModList=saved;}});
Check("trailing command payload rejected",()=>Reject(()=>Wire.Decode(new byte[8],r=>r.ReadInt32())));
Check("duplicate pawn IDs rejected",()=>{var v=new ColonyView{Width=10,Height=10};v.Pawns.Add(new PawnView{Id=1});v.Pawns.Add(new PawnView{Id=1});Reject(()=>Wire.Snapshot(Wire.Snapshot(v)));});
Check("NaN health rejected",()=>{var v=new ColonyView{Width=10,Height=10};v.Pawns.Add(new PawnView{Health=float.NaN});Reject(()=>Wire.Snapshot(Wire.Snapshot(v)));});
Check("loopback handshake, snapshot, command, reconnect",()=>{
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 using var listener=new Listener("127.0.0.1",port,"1234567890abcdef","build");
 for(int round=0;round<2;round++){
  using var client=Listener.Connect("127.0.0.1",port,"1234567890abcdef","build");
  Peer? host=null;SpinWait.SpinUntil(()=>listener.Poll(out host!),3000);Assert(host!=null);using(host!){
   host!.Send(Kind.Snapshot,Wire.Snapshot(new ColonyView{Tick=101+round,Width=50,Height=50}));Frame? snapshot=null;Assert(SpinWait.SpinUntil(()=>client.Poll(out snapshot!),3000));Assert(Wire.Snapshot(snapshot!.Payload).Tick==101+round);
   client.Send(Kind.Speed,Wire.Payload(w=>w.Write(0)));Frame? command=null;Assert(SpinWait.SpinUntil(()=>host.Poll(out command!),3000));Assert(command!.Sequence==2&&Wire.Decode(command.Payload,r=>r.ReadInt32())==0);
  }
 }
});
Check("a mods refusal brings the host's settings, one frame per mod",()=>{
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 var big=new ModSettingsFile{Key="a.b/AMod",Hash="H1",Content=new string('x',3*1024*1024)};var small=new ModSettingsFile{Key="c.d/CMod",Hash="H2",Content="<s/>"};
 using var listener=new Listener("127.0.0.1",port,"1234567890abcdef","build"){ModSettingsFrames=new System.Collections.Generic.List<byte[]>{ModListWire.EncodeSettingsFile(big)!,ModListWire.EncodeSettingsFile(small)!}};
 try{Listener.Connect("127.0.0.1",port,"1234567890abcdef","other");Assert(false);}
 catch(JoinRefusedException e){Assert(e.Code==Wire.RefuseMods&&e.Settings.Count==2&&ModListWire.DecodeSettingsFile(e.Settings[0]).Content.Length==big.Content.Length&&ModListWire.DecodeSettingsFile(e.Settings[1]).Content=="<s/>");}
});
Check("admission rule: known players, right code, no code, wrong code",()=>{
 Assert(Wire.Decide(false,false,true,true,true)==Wire.Admission.Accept&&Wire.Decide(false,true,true,true,false)==Wire.Admission.Accept);
 Assert(Wire.Decide(true,true,false,true,true)==Wire.Admission.Ask&&Wire.Decide(true,true,false,true,false)==Wire.Admission.Accept&&Wire.Decide(true,true,true,false,true)==Wire.Admission.Accept);
 Assert(Wire.Decide(false,false,false,true,true)==Wire.Admission.Ask&&Wire.Decide(false,false,false,true,false)==Wire.Admission.Refuse);
 Assert(Wire.Decide(false,true,false,true,true)==Wire.Admission.Refuse&&Wire.Decide(false,false,true,false,false)==Wire.Admission.Refuse);});
Check("hello carries the player's key and name; an older hello reads without them",()=>{var sk=Wire.LocalGuestKey;var sn=Wire.LocalGuestName;try{
 Wire.LocalGuestKey="abc123";Wire.LocalGuestName="Иван";var h=Wire.ParseHello(F(Kind.Hello,Wire.Hello("111111","fp")));Assert(h.Token=="111111"&&h.Fingerprint=="fp"&&h.Key=="abc123"&&h.Name=="Иван");
 var old=Wire.ParseHello(F(Kind.Hello,Wire.Payload(w=>{Wire.Text(w,"222222");Wire.Text(w,"fp");w.Write(0);})));Assert(old.Token=="222222"&&old.Key==""&&old.Name=="");
 }finally{Wire.LocalGuestKey=sk;Wire.LocalGuestName=sn;}});
Check("hello with a truncated mod list is rejected; a complete one reads whole",()=>{
 var cut=Wire.Payload(w=>{Wire.Text(w,"333333");Wire.Text(w,"fp");w.Write(10);w.Write(new byte[]{1,2,3});});
 bool rejected=false;try{Wire.ParseHello(F(Kind.Hello,cut));}catch(InvalidDataException){rejected=true;}Assert(rejected);
 var full=Wire.ParseHello(F(Kind.Hello,Wire.Payload(w=>{Wire.Text(w,"333333");Wire.Text(w,"fp");w.Write(3);w.Write(new byte[]{1,2,3});})));Assert(full.Mods.Length==3);});
Check("HugsLib settings keep nested elements and attributes, in a fixed order",()=>{
 var a=System.Xml.Linq.XElement.Parse("<Mod><B><Enabled>true</Enabled><Level v=\"2\">5</Level></B><A> x </A></Mod>");
 var b=System.Xml.Linq.XElement.Parse("<Mod><A>x</A><B><Level v=\"2\">5</Level><Enabled>true</Enabled></B></Mod>");
 var text=XmlCanonical.Text(a);Assert(text==XmlCanonical.Text(b));
 Assert(text=="<Mod><A>x</A><B><Enabled>true</Enabled><Level v=\"2\">5</Level></B></Mod>");
 Assert(XmlCanonical.Text(System.Xml.Linq.XElement.Parse("<Mod><B><Enabled>true</Enabled></B></Mod>"))!=XmlCanonical.Text(System.Xml.Linq.XElement.Parse("<Mod><B>true</B></Mod>")));});
Check("host decides at the door: waiting, let in, known without code, refused",()=>{var sk=Wire.LocalGuestKey;var sn=Wire.LocalGuestName;try{
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 using var listener=new Listener("127.0.0.1",port,"123456","build"){AskNew=true,AutoAdmitKnown=true,AskTimeoutMs=4000};
 var known=new HashSet<string>();listener.IsKnown=k=>{lock(known)return known.Contains(k);};
 Wire.LocalGuestKey="guest-key";Wire.LocalGuestName="Гость";
 // A new player with the right code waits until the host lets it in.
 var join=System.Threading.Tasks.Task.Run(()=>Listener.Connect("127.0.0.1",port,"123456","build"));
 JoinRequest? asked=null;Assert(SpinWait.SpinUntil(()=>listener.Requests.TryDequeue(out asked!),3000));Assert(asked!.Name=="Гость"&&asked.Key=="guest-key"&&asked.CodeOk&&asked.Where=="127.0.0.1");
 Assert(SpinWait.SpinUntil(()=>Listener.AwaitingApproval,2000));Assert(!join.IsCompleted);
 asked.Answer(true);Assert(join.Wait(3000));
 (string key,string name) admitted=default;Assert(SpinWait.SpinUntil(()=>listener.Admitted.TryDequeue(out admitted),2000)&&admitted.key=="guest-key");
 Peer? p1=null;Assert(SpinWait.SpinUntil(()=>listener.Poll(out p1!),3000));p1!.Dispose();join.Result.Dispose();
 // Known now: enters without the code and without a question.
 lock(known)known.Add("guest-key");
 using(var again=Listener.Connect("127.0.0.1",port,"","build")){Assert(listener.Requests.IsEmpty);
  Peer? p2=null;Assert(SpinWait.SpinUntil(()=>listener.Poll(out p2!),3000));p2!.Dispose();}
 // A stranger without the code: the host says no.
 Wire.LocalGuestKey="stranger";
 var knock=System.Threading.Tasks.Task.Run(()=>Listener.Connect("127.0.0.1",port,"","build"));
 JoinRequest? second=null;Assert(SpinWait.SpinUntil(()=>listener.Requests.TryDequeue(out second!),3000));Assert(!second!.CodeOk);second.Answer(false);
 try{knock.Wait(3000);Assert(false);}catch(AggregateException e){Assert(e.InnerException is JoinRefusedException r&&r.Code==Wire.RefuseDeclined);}
 // A wrong code is refused at once.
 try{Listener.Connect("127.0.0.1",port,"999999","build").Dispose();Assert(false);}catch(JoinRefusedException e){Assert(e.Code==Wire.RefuseCode);}
 }finally{Wire.LocalGuestKey=sk;Wire.LocalGuestName=sn;}});
Check("the mod list and settings go only to a player with the code or the host's approval", () => {
 var reserve = new TcpListener(IPAddress.Loopback, 0);
 reserve.Start();
 int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
 reserve.Stop();
 var mods = new ModListInfo { Game = "g" };
 var settings = new ModSettingsFile { Key = "a.b/AMod", Hash = "H", Content = "secret" };
 using var listener = new Listener("127.0.0.1", port, "room", "build") {
  ModList = ModListWire.Encode(mods),
  ModSettingsFrames = new System.Collections.Generic.List<byte[]> { ModListWire.EncodeSettingsFile(settings)! },
 };
 JoinRefusedException Try(string code) {
  try { Listener.Connect("127.0.0.1", port, code, "other").Dispose(); }
  catch (JoinRefusedException e) { return e; }
  throw new Exception("not refused");
 }
 void Nothing(JoinRefusedException e, string code) => Assert(e.Code == code && e.Extra.Length == 0 && e.Settings.Count == 0);
 Nothing(Try("wrong"), Wire.RefuseCode);
 Nothing(Try(""), Wire.RefuseCode);
 listener.AskNew = true;
 Nothing(Try("wrong"), Wire.RefuseCode);
 // Without a code the host is asked first; "no" gives nothing away, "yes" gives the list.
 foreach (bool yes in new[] { false, true }) {
  var knock = System.Threading.Tasks.Task.Run(() => Try(""));
  JoinRequest? request = null;
  Assert(SpinWait.SpinUntil(() => listener.Requests.TryDequeue(out request!), 3000));
  request!.Answer(yes);
  Assert(knock.Wait(3000));
  if (yes) Assert(knock.Result.Code == Wire.RefuseMods && knock.Result.Settings.Count == 1);
  else Nothing(knock.Result, Wire.RefuseDeclined);
 }
 // With the right code the mods are compared without a question.
 var withCode = Try("room");
 Assert(withCode.Code == Wire.RefuseMods && withCode.Settings.Count == 1 && listener.Requests.IsEmpty);
});
Check("a listener without TCP opens no port",()=>{var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 using var listener=new Listener("127.0.0.1",port,"123456","build",tcp:false);Assert(!listener.AcceptsTcp);
 try{Listener.Connect("127.0.0.1",port,"123456","build").Dispose();Assert(false);}catch(JoinRefusedException){Assert(false);}catch(Exception){}});
Check("network duplicate sequence disconnects sender",()=>{
 var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();using var raw=new TcpClient();raw.Connect(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);using var peer=new Peer(listener.AcceptTcpClient());listener.Stop();
 Wire.Write(raw.GetStream(),new Frame{Kind=Kind.Ping,Sequence=2});Wire.Write(raw.GetStream(),new Frame{Kind=Kind.Ping,Sequence=2});Assert(SpinWait.SpinUntil(()=>!peer.Connected,3000));Assert(peer.Error.Contains("duplicate"));
});
Check("cursor frames do not fill the queue of a busy game",()=>{var wire=new MemoryStream();int seq=1;for(int i=0;i<400;i++)Wire.Write(wire,new Frame{Kind=Kind.Cursor,Sequence=++seq,Payload=new byte[4]});Wire.Write(wire,new Frame{Kind=Kind.Command,Sequence=++seq,Payload=new byte[4]});var feed=new FeedStream(wire.ToArray());using var peer=new Peer(feed,()=>feed.Dispose());Assert(SpinWait.SpinUntil(()=>peer.BytesReceived>=401*25,3000));Thread.Sleep(50);int cursors=0;bool command=false;while(peer.Poll(out var f)){if(f.Kind==Kind.Cursor)cursors++;else if(f.Kind==Kind.Command)command=true;}Assert(peer.Connected&&command&&cursors==64);});
Check("a large dragged area is one command",()=>{var cells=new List<(int x,int z)>();for(int z=3;z<203;z++)for(int x=5;x<205;x++)cells.Add((x,z));var text=CellRuns.Encode(cells,250);Assert(Wire.TextBytes(text)<Wire.MaxTextBytes);var back=CellRuns.Decode(text);Assert(back.Count==40000&&back.SequenceEqual(cells));});
Check("host denies control without permission",()=>{bool called=false;Assert(!Commands.TrySpeed(Wire.Payload(w=>w.Write(0)),false,s=>called=true));Assert(!called);});
Check("host rejects invalid speed",()=>{bool called=false;Assert(!Commands.TrySpeed(Wire.Payload(w=>w.Write(99)),true,s=>called=true));Assert(!called);});
Check("host executes permitted pause",()=>{int speed=-1;Assert(Commands.TrySpeed(Wire.Payload(w=>w.Write(0)),true,s=>speed=s));Assert(speed==0);});

MapView Fixture(long revision=1,int width=100,int height=75){
 var m=new MapView{Revision=revision,Id="map-1",Width=width,Height=height,Tick=42,Terrain=new ushort[width*height],Flags=new byte[width*height]};
 m.Palette.Add(new TerrainView{Def="Soil",Color=0xffaabbcc});m.Flags[0]=1;m.Flags[1]=2;
 m.Entities.Add(new EntityView{Id=41,X=10,Z=12,Width=2,Height=3,Rotation=1,Category=0,Count=1,Def="Wall",Label="Стена",HitPoints=50,MaxHitPoints=100});return m;
}
void Feed(MapReceiver r,MapView m){foreach(var f in MapWire.Encode(m))r.Accept(f);}
Check("map terrain, fog, roof and rotated footprint roundtrip",()=>{var m=Fixture();var r=new MapReceiver();Feed(r,m);Assert(r.Current!.Flags[0]==1&&r.Current.Flags[1]==2&&r.Current.Entities[0].Height==3&&r.Current.Entities[0].Label=="Стена");});
Check("partial transfer never replaces visible map",()=>{var r=new MapReceiver();Feed(r,Fixture());var original=r.Current;var frames=MapWire.Encode(Fixture(2));foreach(var f in frames.Take(frames.Count-1))r.Accept(f);Assert(ReferenceEquals(original,r.Current));r.Accept(frames.Last());Assert(r.Current!.Revision==2);});
Check("missing tile chunk prevents commit",()=>{var r=new MapReceiver();var frames=MapWire.Encode(Fixture());foreach(var f in frames.Where((f,i)=>i!=1&&f.Kind!=Kind.MapEnd))r.Accept(f);Reject(()=>r.Accept(frames.Last()));Assert(r.Current==null);});
Check("duplicate tile chunk rejected",()=>{var r=new MapReceiver();var frames=MapWire.Encode(Fixture());r.Accept(frames[0]);r.Accept(frames[1]);Reject(()=>r.Accept(frames[1]));});
Check("stale map revision rejected",()=>{var r=new MapReceiver();Feed(r,Fixture());Reject(()=>r.Accept(MapWire.Encode(Fixture())[0]));});
Check("wrong revision chunk rejected",()=>{var r=new MapReceiver();r.Accept(MapWire.Encode(Fixture())[0]);Reject(()=>r.Accept(MapWire.Encode(Fixture(2))[1]));});
Check("entity removal and map switch replace prior state",()=>{var r=new MapReceiver();Feed(r,Fixture());var m=Fixture(2,40,30);m.Id="map-2";m.Entities.Clear();Feed(r,m);Assert(r.Current!.Id=="map-2"&&r.Current.Entities.Count==0&&r.Current.Terrain.Length==1200);});
Check("duplicate entity identities rejected",()=>{var m=Fixture();m.Entities.Add(m.Entities[0]);Reject(()=>MapWire.Encode(m));});
Check("entity outside map rejected",()=>{var m=Fixture();m.Entities[0].X=99;Reject(()=>MapWire.Encode(m));});
Check("terrain palette overflow rejected",()=>{var m=Fixture();m.Terrain[0]=1;Reject(()=>MapWire.Encode(m));});
Check("invalid chunk alignment rejected",()=>{var r=new MapReceiver();r.Accept(MapWire.Encode(Fixture())[0]);Reject(()=>r.Accept(new Frame{Kind=Kind.MapCells,Payload=Wire.Payload(w=>{w.Write(1L);w.Write(1);w.Write(4096);})}));});
Check("receiver reset permits reconnect from revision 1",()=>{var r=new MapReceiver();Feed(r,Fixture(99));r.Reset();Feed(r,Fixture());Assert(r.Current!.Revision==1);});
Check("maximum map fits individual bounded frames",()=>{var m=Fixture(1,512,512);foreach(var f in MapWire.Encode(m)){Assert(f.Payload.Length<Wire.MaxFrame-17);}var r=new MapReceiver();Feed(r,m);Assert(r.Current!.Terrain.Length==262144);});
Check("multi-batch entity snapshot",()=>{var m=Fixture();for(int i=1;i<300;i++)m.Entities.Add(new EntityView{Id=i+100,X=1,Z=1,Def="Steel",Count=i,Category=1});var r=new MapReceiver();Feed(r,m);Assert(r.Current!.Entities.Count==300&&r.Current.Entities[299].Count==299);});
Check("map snapshot over real TCP with backpressure",()=>{
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();using var listener=new Listener("127.0.0.1",port,"room","build");using var c=Listener.Connect("127.0.0.1",port,"room","build");Peer? host=null;Assert(SpinWait.SpinUntil(()=>listener.Poll(out host!),3000));using(host!){var frames=new Queue<Frame>(MapWire.Encode(Fixture(1,512,512)));var receiver=new MapReceiver();Assert(SpinWait.SpinUntil(()=>{while(frames.Count>0&&host!.OutgoingCount<8){var f=frames.Dequeue();host.Send(f.Kind,f.Payload);}while(c.Poll(out var f))receiver.Accept(f);return receiver.Current!=null;},10000));Assert(receiver.Current!.Width==512);}
});

string scope=new string('a',32);
Intent Order(long id=1)=>new Intent{Id=id,Scope=scope,Action=ActionKind.Move,Map="map",Pawn=15,X=12,Z=13};
Check("intent and result roundtrip",()=>{var c=IntentWire.Decode(IntentWire.Encode(Order()));Assert(c.Pawn==15&&c.X==12&&c.Scope==scope);var result=IntentWire.Result(IntentWire.Encode(new Outcome{Scope=scope,Id=1,Accepted=true,Replayed=true,Tick=99}));Assert(result.Accepted&&result.Replayed&&result.Tick==99);});
Check("queued order flag roundtrip",()=>{var c=Order();Assert(!IntentWire.Decode(IntentWire.Encode(c)).Queued);c.Queued=true;Assert(IntentWire.Decode(IntentWire.Encode(c)).Queued);});
Check("same command retry executes once",()=>{var ledger=new CommandLedger(scope);int n=0;var c=Order();var a=ledger.Execute(c,true,10,_=>{n++;return null;});var b=ledger.Execute(c,true,20,_=>{n++;return null;});Assert(n==1&&a.Accepted&&b.Accepted&&b.Replayed&&b.Tick==10);});
Check("command ID cannot be reused for another destination",()=>{var ledger=new CommandLedger(scope);int n=0;var c=Order();ledger.Execute(c,true,1,_=>{n++;return null;});c.X++;var r=ledger.Execute(c,true,2,_=>{n++;return null;});Assert(!r.Accepted&&n==1);});
Check("denied command stays denied on retry after permission changes",()=>{var ledger=new CommandLedger(scope);int n=0;ledger.Execute(Order(),false,1,_=>{n++;return null;});var r=ledger.Execute(Order(),true,2,_=>{n++;return null;});Assert(!r.Accepted&&r.Replayed&&n==0);});
Check("expired connection scope never executes",()=>{var ledger=new CommandLedger(new string('b',32));bool called=false;var r=ledger.Execute(Order(),true,1,_=>{called=true;return null;});Assert(!r.Accepted&&!called);});
Check("evicted ID never executes twice",()=>{var ledger=new CommandLedger(scope,2);int n=0;for(int i=1;i<=3;i++)ledger.Execute(Order(i),true,i,_=>{n++;return null;});var r=ledger.Execute(Order(1),true,4,_=>{n++;return null;});Assert(!r.Accepted&&n==3);});
Check("out of order command rejected",()=>{var ledger=new CommandLedger(scope);ledger.Execute(Order(5),true,1,_=>null);Assert(!ledger.Execute(Order(4),true,1,_=>throw new Exception()).Accepted);});
Check("new command ID executes after a denial",()=>{var ledger=new CommandLedger(scope);ledger.Execute(Order(),false,1,_=>null);Assert(ledger.Execute(Order(2),true,2,_=>null).Accepted);});
Check("separate connections have independent command IDs",()=>{var a=new CommandLedger(scope);var b=new CommandLedger(new string('b',32));var c=Order();Assert(a.Execute(c,true,1,_=>null).Accepted);c.Scope=b.Scope;Assert(b.Execute(c,true,1,_=>null).Accepted);});
Check("execution rejection is returned and cached",()=>{var l=new CommandLedger(scope);var c=Order();Assert(l.Execute(c,true,1,_=>"Unreachable").Reason=="Unreachable");Assert(l.Execute(c,true,2,_=>null).Reason=="Unreachable");});
Check("unknown order and invalid ID rejected by decoder",()=>{var c=Order();c.Action=(ActionKind)200;Reject(()=>IntentWire.Decode(IntentWire.Encode(c)));c.Action=ActionKind.Move;c.Id=0;Reject(()=>IntentWire.Decode(IntentWire.Encode(c)));});
Check("control permissions and draft state snapshot roundtrip",()=>{var v=new ColonyView{Map="map",Width=10,Height=10,Scope=scope,CanOrder=true};v.Pawns.Add(new PawnView{Id=1,X=1,Z=1,Drafted=true,Controllable=true});var c=Wire.Snapshot(Wire.Snapshot(v));Assert(c.CanOrder&&c.Scope==scope&&c.Pawns[0].Drafted&&c.Pawns[0].Controllable);});
Check("dense colony supports more than previous 32768 entity limit",()=>{var m=Fixture();m.Entities.Clear();for(int i=1;i<=40000;i++)m.Entities.Add(new EntityView{Id=i,X=i%100,Z=(i/100)%75,Category=2,Def="Grass",Count=1});var receiver=new MapReceiver();Feed(receiver,m);Assert(receiver.Current!.Entities.Count==40000);});

void ApplyDelta(MapReceiver receiver,MapView a,MapView b){var frames=DeltaWire.Encode(a,b)??throw new Exception("Expected delta");foreach(var f in frames)receiver.Accept(f);}
Check("delta atomically updates terrain flags and entities",()=>{var a=Fixture();var b=Fixture(2);b.Flags[70]=3;b.Entities[0].HitPoints=25;b.Entities.Add(new EntityView{Id=42,X=1,Z=1,Def="Steel",Count=23,Category=1});var r=new MapReceiver();Feed(r,a);var old=r.Current;var frames=DeltaWire.Encode(a,b)!;foreach(var f in frames.Take(frames.Count-1))r.Accept(f);Assert(ReferenceEquals(old,r.Current)&&r.Current!.Entities[0].HitPoints==50);r.Accept(frames.Last());Assert(r.Current!.Flags[70]==3&&r.Current.Entities.Count==2&&r.Current.Entities[0].HitPoints==25);});
Check("delta tombstone removes entity",()=>{var a=Fixture();var b=Fixture(2);b.Entities.Clear();var r=new MapReceiver();Feed(r,a);ApplyDelta(r,a,b);Assert(r.Current!.Entities.Count==0);});
Check("unchanged map delta contains only begin and end",()=>{var a=Fixture();var b=Fixture(2);var frames=DeltaWire.Encode(a,b)!;Assert(frames.Count==2);var r=new MapReceiver();Feed(r,a);foreach(var f in frames)r.Accept(f);Assert(r.Current!.Revision==2);});
Check("palette or topology change requires full snapshot",()=>{var a=Fixture();var b=Fixture(2);b.Palette[0].Def="Sand";Assert(DeltaWire.Encode(a,b)==null);Assert(DeltaWire.Encode(a,Fixture(2,101,75))==null);});
Check("baseline mismatch triggers explicit recovery",()=>{var r=new MapReceiver();Feed(r,Fixture());var delta=DeltaWire.Encode(Fixture(2),Fixture(3))!;bool rejected=false;try{r.Accept(delta[0]);}catch(BaselineMismatch){rejected=true;}Assert(rejected&&r.Current!.Revision==1);r.BeginRecovery();foreach(var f in delta.Skip(1))Assert(!r.Accept(f));Feed(r,Fixture(3));Assert(r.Current!.Revision==3);});
Check("duplicate delta chunk rejected without publishing",()=>{var a=Fixture();var b=Fixture(2);b.Flags[10]=3;var f=DeltaWire.Encode(a,b)!;var r=new MapReceiver();Feed(r,a);r.Accept(f[0]);r.Accept(f[1]);Reject(()=>r.Accept(f[1]));Assert(r.Current!.Revision==1);});
Check("missing delta chunk prevents commit",()=>{var a=Fixture();var b=Fixture(2);b.Flags[10]=3;var f=DeltaWire.Encode(a,b)!;var r=new MapReceiver();Feed(r,a);r.Accept(f[0]);Reject(()=>r.Accept(f.Last()));Assert(r.Current!.Revision==1);});
Check("unknown tombstone rejected",()=>{var a=Fixture();var b=Fixture(2);b.Entities.Clear();var f=DeltaWire.Encode(a,b)!;var r=new MapReceiver();Feed(r,a);r.Accept(f[0]);f[1].Payload=Wire.Payload(w=>{w.Write(2L);w.Write(0);w.Write(1);w.Write(999);});Reject(()=>r.Accept(f[1]));Assert(r.Current!.Entities.Count==1);});
Check("stale or wrong delta revision rejected",()=>{var a=Fixture();var b=Fixture(2);b.Flags[10]=3;var frames=DeltaWire.Encode(a,b)!;var r=new MapReceiver();Feed(r,a);r.Accept(frames[0]);var wrong=new Frame{Kind=frames[1].Kind,Payload=(byte[])frames[1].Payload.Clone()};BitConverter.GetBytes(3L).CopyTo(wrong.Payload,0);Reject(()=>r.Accept(wrong));Assert(r.Current!.Revision==1);});
Check("publisher sends delta only after exact ACK",()=>{var p=new MapPublisher();var a=Fixture();Assert(p.Prepare(a,1)![0].Kind==Kind.MapBegin);Assert(p.Prepare(Fixture(2),2)==null);Assert(!p.Acknowledge(DeltaWire.Ack(Fixture(99))));Assert(p.Acknowledge(DeltaWire.Ack(a)));var changed=Fixture(2);changed.Flags[10]=3;Assert(p.Prepare(changed,3)![0].Kind==Kind.DeltaBegin);});
Check("publisher recovery forces full snapshot",()=>{var p=new MapPublisher();var a=Fixture();p.Prepare(a,1);p.Acknowledge(DeltaWire.Ack(a));p.Prepare(Fixture(2),2);p.Recover();Assert(p.Prepare(Fixture(2),3)![0].Kind==Kind.MapBegin);});
Check("recovery replaces invalid high local revision",()=>{var r=new MapReceiver();Feed(r,Fixture(999));r.BeginRecovery();Feed(r,Fixture(2));Assert(r.Current!.Revision==2);});
Check("map switch uses full snapshot after acknowledged baseline",()=>{var p=new MapPublisher();var a=Fixture();p.Prepare(a,1);p.Acknowledge(DeltaWire.Ack(a));var b=Fixture(2);b.Id="other";Assert(p.Prepare(b,2)![0].Kind==Kind.MapBegin);});
Check("one-object delta greatly reduces payload",()=>{var a=Fixture();a.Entities.Clear();for(int i=1;i<=10000;i++)a.Entities.Add(new EntityView{Id=i,X=i%100,Z=(i/100)%75,Def="Steel",Count=1,Category=1});var r=new MapReceiver();Feed(r,a);var b=r.Current!;b.Revision=2;b.Entities[0].Count=2;long full=MapWire.Encode(b).Sum(f=>(long)f.Payload.Length),delta=DeltaWire.Encode(a,b)!.Sum(f=>(long)f.Payload.Length);Assert(delta<full/100);Console.WriteLine($"MEASURE one-object update: full={full} delta={delta} payload bytes");});
Check("ACK pipeline over TCP applies delta and confirms baseline",()=>{var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();using var listener=new Listener("127.0.0.1",port,"room","build");using var c=Listener.Connect("127.0.0.1",port,"room","build");Peer? host=null;Assert(SpinWait.SpinUntil(()=>listener.Poll(out host!),3000));using(host!){var p=new MapPublisher();var r=new MapReceiver();for(int round=1;round<=2;round++){var target=Fixture(round);target.Entities[0].Count=round;var queue=new Queue<Frame>(p.Prepare(target,round)!);Assert(SpinWait.SpinUntil(()=>{while(queue.Count>0&&host!.OutgoingCount<8){var f=queue.Dequeue();host.Send(f.Kind,f.Payload);}while(c.Poll(out var f))if(r.Accept(f))c.Send(Kind.MapAck,DeltaWire.Ack(r.Current!));while(host!.Poll(out var ack))Assert(p.Acknowledge(ack.Payload));return p.Baseline?.Revision==round;},5000));}Assert(p.DeltaCount==1&&r.Current!.Entities[0].Count==2);}});

Check("building catalogue roundtrip with material costs",()=>{var o=new BuildOption{Def="Wall",Label="Стена",Category="Structure",Width=1,Height=1};o.Materials.Add(new MaterialOption{Def="WoodLog",Label="Дерево",Cost="5 дерева"});var c=BuildMenuWire.Decode(BuildMenuWire.Encode(new List<BuildOption>{o}));Assert(c[0].Label=="Стена"&&c[0].Materials[0].Cost=="5 дерева");});
Check("duplicate building defs rejected",()=>{var o=new BuildOption{Def="Wall"};Reject(()=>BuildMenuWire.Decode(BuildMenuWire.Encode(new List<BuildOption>{o,o})));});
Check("duplicate building materials rejected",()=>{var o=new BuildOption{Def="Wall"};o.Materials.Add(new MaterialOption{Def="WoodLog"});o.Materials.Add(new MaterialOption{Def="WoodLog"});Reject(()=>BuildMenuWire.Decode(BuildMenuWire.Encode(new List<BuildOption>{o})));});
Check("build command definition and material roundtrip",()=>{var c=Order();c.Action=ActionKind.Build;c.Def="Wall";c.Stuff="WoodLog";c.Value=2;var b=IntentWire.Decode(IntentWire.Encode(c));Assert(b.Def=="Wall"&&b.Stuff=="WoodLog"&&b.Value==2);});
Check("retry cannot change building material",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Build;c.Def="Wall";c.Stuff="WoodLog";int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Stuff="Steel";Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("building permission is separate from command acceptance",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Build;bool executed=false;Assert(!l.Execute(c,false,1,_=>{executed=true;return null;}).Accepted&&!executed);});

Check("combat target and style roundtrip",()=>{var c=Order();c.Action=ActionKind.Attack;c.Target=42;c.Value=2;var decoded=IntentWire.Decode(IntentWire.Encode(c));Assert(decoded.Action==ActionKind.Attack&&decoded.Target==42&&decoded.Value==2);});
Check("retry cannot change attack target",()=>{var ledger=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Attack;c.Target=42;int hits=0;ledger.Execute(c,true,1,_=>{hits++;return null;});c.Target=43;Assert(!ledger.Execute(c,true,2,_=>{hits++;return null;}).Accepted&&hits==1);});
Check("relation and downed state roundtrip",()=>{var v=new ColonyView{Width=5,Height=5};v.Pawns.Add(new PawnView{Id=1,X=1,Z=1,Health=0.2f,Downed=true,Relation=2});var copy=Wire.Snapshot(Wire.Snapshot(v));Assert(copy.Pawns[0].Downed&&copy.Pawns[0].Relation==2);});
Check("invalid faction relation rejected",()=>{var v=new ColonyView{Width=5,Height=5};v.Pawns.Add(new PawnView{Id=1,X=1,Z=1,Relation=3});Reject(()=>Wire.Snapshot(Wire.Snapshot(v)));});
Check("corpse identity survives full and delta transfer",()=>{var a=Fixture();var b=Fixture(2);b.Entities[0].RelatedPawn=100;var r=new MapReceiver();Feed(r,a);ApplyDelta(r,a,b);Assert(r.Current!.Entities[0].RelatedPawn==100);var full=new MapReceiver();Feed(full,b);Assert(full.Current!.Entities[0].RelatedPawn==100);});
Check("invalid corpse self identity rejected",()=>{var m=Fixture();m.Entities[0].RelatedPawn=m.Entities[0].Id;Reject(()=>MapWire.Encode(m));});

Check("entity faction change is replicated in delta",()=>{var a=Fixture();var b=Fixture(2);b.Entities[0].Relation=2;var receiver=new MapReceiver();Feed(receiver,a);ApplyDelta(receiver,a,b);Assert(receiver.Current!.Entities[0].Relation==2);});
Check("invalid entity relation rejected",()=>{var m=Fixture();m.Entities[0].Relation=3;Reject(()=>MapWire.Encode(m));});

Check("colony task and target roundtrip",()=>{var c=Order();c.Action=ActionKind.Designate;c.Value=(int)ColonyTask.Chop;c.Target=42;var decoded=IntentWire.Decode(IntentWire.Encode(c));Assert(decoded.Action==ActionKind.Designate&&decoded.Value==9&&decoded.Target==42);});
Check("task marks survive full and delta transfer",()=>{var a=Fixture();var b=Fixture(2);b.Entities[0].Tasks=(ushort)(TaskMarks.Mine|TaskMarks.Forbidden);var receiver=new MapReceiver();Feed(receiver,a);ApplyDelta(receiver,a,b);Assert(receiver.Current!.Entities[0].Tasks==33);var full=new MapReceiver();Feed(full,b);Assert(full.Current!.Entities[0].Tasks==33);});
Check("mining cell marker survives delta without revealing terrain",()=>{var a=Fixture();var b=Fixture(2);b.Flags[0]=5;var r=new MapReceiver();Feed(r,a);ApplyDelta(r,a,b);Assert(r.Current!.Flags[0]==5&&r.Current.Terrain[0]==a.Terrain[0]);});
Check("unknown work flag rejected",()=>{var m=Fixture();m.Entities[0].Tasks=512;Reject(()=>MapWire.Encode(m));});
Check("pawn hunting mark roundtrip",()=>{var v=new ColonyView{Width=5,Height=5};v.Pawns.Add(new PawnView{Id=1,X=1,Z=1,Tasks=(ushort)TaskMarks.Hunt});Assert(Wire.Snapshot(Wire.Snapshot(v)).Pawns[0].Tasks==64);});
Check("task retry cannot change work type",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Designate;c.Value=(int)ColonyTask.Mine;int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Value=(int)ColonyTask.Deconstruct;Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("outdated rendered map is preserved in command envelope",()=>{var c=Order();c.Action=ActionKind.Designate;c.Map="old-map";Assert(IntentWire.Decode(IntentWire.Encode(c)).Map=="old-map");});
Check("busy consumer resumes bounded incoming queue without disconnect",()=>{
 var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();using var raw=new TcpClient();raw.Connect(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);using var peer=new Peer(listener.AcceptTcpClient());listener.Stop();
 for(int i=0;i<256;i++)Wire.Write(raw.GetStream(),new Frame{Kind=Kind.Ping,Sequence=i+2,Payload=Array.Empty<byte>()});
 Thread.Sleep(150);Assert(peer.Connected);int count=0;long sequence=1;
 Assert(SpinWait.SpinUntil(()=>{while(peer.Poll(out var f)){Assert(f.Sequence==++sequence);count++;}return count==256;},3000));Assert(peer.Connected);
});
MapView Zoned(long revision=1){var m=Fixture(revision);m.ZoneCells=new int[m.Terrain.Length];m.ZoneCells[0]=1;m.Zones.Add(new ZoneView{Id=1,Kind=0,Priority=4,Label="Storage",Allowed=new List<string>{"Steel"}});return m;}
Check("zone intent rectangle and target roundtrip",()=>{var c=Order();c.Action=ActionKind.Zone;c.Value=(int)ZoneAction.Expand;c.Target=7;c.X2=42;c.Z2=43;var d=IntentWire.Decode(IntentWire.Encode(c));Assert(d.Target==7&&d.X2==42&&d.Z2==43);});
Check("stockpile metadata and membership full roundtrip",()=>{var r=new MapReceiver();Feed(r,Zoned());Assert(r.Current!.ZoneCells[0]==1&&r.Current.Zones[0].Allowed.Single()=="Steel"&&r.Current.Zones[0].Priority==4);});
Check("growing toggles and crop roundtrip",()=>{var m=Zoned();m.Zones[0]=new ZoneView{Id=1,Kind=1,Plant="Plant_Rice",Sow=true,Harvest=false};var r=new MapReceiver();Feed(r,m);Assert(r.Current!.Zones[0].Sow&&!r.Current.Zones[0].Harvest&&r.Current.Zones[0].Plant=="Plant_Rice");});
Check("zone settings delta preserves old map until commit",()=>{var a=Zoned();var b=Zoned(2);b.Zones[0].Allowed.Clear();b.Zones[0].Priority=5;var r=new MapReceiver();Feed(r,a);var frames=DeltaWire.Encode(a,b)!;foreach(var f in frames.Take(frames.Count-1))r.Accept(f);Assert(r.Current!.Zones[0].Allowed.Count==1);r.Accept(frames.Last());Assert(r.Current.Zones[0].Allowed.Count==0&&r.Current.Zones[0].Priority==5);});
Check("zone creation and deletion through deltas",()=>{var a=Fixture();var b=Zoned(2);var r=new MapReceiver();Feed(r,a);ApplyDelta(r,a,b);Assert(r.Current!.Zones.Count==1&&r.Current.ZoneCells[0]==1);var c=Fixture(3);ApplyDelta(r,b,c);Assert(r.Current.Zones.Count==0&&r.Current.ZoneCells.All(id=>id==0));});
Check("zone expansion updates membership delta",()=>{var a=Zoned();var b=Zoned(2);b.ZoneCells[1]=1;var r=new MapReceiver();Feed(r,a);ApplyDelta(r,a,b);Assert(r.Current!.ZoneCells[1]==1);});
Check("missing full zone frame rejected",()=>{var r=new MapReceiver();var frames=MapWire.Encode(Zoned());Reject(()=>{foreach(var f in frames.Where(f=>f.Kind!=Kind.MapZones))r.Accept(f);});Assert(r.Current==null);});
Check("missing delta zone frame retains previous revision",()=>{var a=Zoned();var b=Zoned(2);var r=new MapReceiver();Feed(r,a);Reject(()=>{foreach(var f in DeltaWire.Encode(a,b)!.Where(f=>f.Kind!=Kind.DeltaZones))r.Accept(f);});Assert(r.Current!.Revision==1);});
Check("duplicate zone frame rejected",()=>{var r=new MapReceiver();var frames=MapWire.Encode(Zoned());foreach(var f in frames.TakeWhile(f=>f.Kind!=Kind.MapZones))r.Accept(f);var zone=frames.Single(f=>f.Kind==Kind.MapZones);r.Accept(zone);Reject(()=>r.Accept(zone));});
Check("unknown zone membership rejected",()=>{var m=Zoned();m.ZoneCells[0]=9;Reject(()=>MapWire.Encode(m));});
Check("invalid zone priority and duplicate filter rejected",()=>{var m=Zoned();m.Zones[0].Priority=6;Reject(()=>MapWire.Encode(m));m.Zones[0].Priority=4;m.Zones[0].Allowed.Add("Steel");Reject(()=>MapWire.Encode(m));});
Check("zone rectangle retry cannot change corner",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Zone;c.X2=4;int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.X2=5;Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("zone catalogue roundtrip",()=>{var list=new List<ZoneOption>{new ZoneOption{Def="Steel",Label="Steel"},new ZoneOption{Def="Plant_Rice",Label="Rice",Plant=true}};var d=ZoneMenuWire.Decode(ZoneMenuWire.Encode(list));Assert(d.Count==2&&d[1].Plant);});
Check("world busy/resume envelope roundtrip",()=>{var state=WorldStateWire.Decode(WorldStateWire.Encode(new WorldState{Scope=scope,Busy=true}));Assert(state.Scope==scope&&state.Busy);});
Check("invalid world scope rejected",()=>Reject(()=>WorldStateWire.Encode(new WorldState{Scope="old"})));
Check("result scope identifies retired command channel",()=>{var l=new CommandLedger(scope);var c=Order();var result=l.Execute(c,true,10,_=>null);Assert(IntentWire.Result(IntentWire.Encode(result)).Scope==scope);c.Scope=new string('b',32);var denied=l.Execute(c,true,11,_=>throw new Exception());Assert(!denied.Accepted&&denied.Scope==c.Scope);});
Check("retired ACK cannot establish old world baseline",()=>{var p=new MapPublisher();var old=Fixture();p.Prepare(old,1);p.Recover();Assert(p.Acknowledge(DeltaWire.Ack(old))&&p.Baseline==null);var next=Fixture(2);p.Prepare(next,2);Assert(p.Acknowledge(DeltaWire.Ack(old))&&p.Pending==next&&p.Baseline==null);Assert(p.Acknowledge(DeltaWire.Ack(next))&&p.Baseline==next);});
Check("retired ACK must match known map and revision",()=>{var p=new MapPublisher();var old=Fixture();p.Prepare(old,1);p.Recover();var wrong=Fixture();wrong.Id="other";Assert(!p.Acknowledge(DeltaWire.Ack(wrong)));wrong=Fixture(99);Assert(!p.Acknowledge(DeltaWire.Ack(wrong)));});
Check("rotated scope denies old ID and allows fresh order",()=>{var old=new CommandLedger(scope);var c=Order();old.Execute(c,true,1,_=>null);var current=new CommandLedger(new string('c',32));int n=0;Assert(!current.Execute(c,true,2,_=>{n++;return null;}).Accepted);c.Scope=current.Scope;Assert(current.Execute(c,true,3,_=>{n++;return null;}).Accepted&&n==1);});
Check("world reset abandons partial map and allows reused entity ID",()=>{var r=new MapReceiver();var old=Fixture();Feed(r,old);var partial=MapWire.Encode(Fixture(2));r.Accept(partial[0]);r.Reset();var loaded=Fixture(3);loaded.Entities[0].Def="Limestone";Feed(r,loaded);Assert(r.Current!.Entities[0].Id==old.Entities[0].Id&&r.Current.Entities[0].Def=="Limestone");});
WorkState WorkFixture(){var state=new WorkState{Scope=scope,Map="0",Tick=42,Manual=true};state.Work.Add(new AssignmentDefView{Def="Mining",Label="Mining"});state.Times.Add(new AssignmentDefView{Def="Work",Label="Work"});state.Pawns.Add(new WorkerView{Id=15,Name="Worker",Priorities=new byte[]{1},Disabled=new bool[]{false},Hours=Enumerable.Repeat("Work",24).ToArray()});return state;}
Check("work priority and schedule state roundtrip",()=>{var d=WorkWire.Decode(WorkWire.Encode(WorkFixture()));Assert(d.Manual&&d.Pawns.Single().Priorities[0]==1&&d.Pawns[0].Hours.Length==24&&d.Scope==scope);});
Check("disabled work remains disabled after roundtrip",()=>{var state=WorkFixture();state.Pawns[0].Disabled[0]=true;state.Pawns[0].Priorities[0]=0;Assert(WorkWire.Decode(WorkWire.Encode(state)).Pawns[0].Disabled[0]);});
Check("disabled work with active priority rejected",()=>{var state=WorkFixture();state.Pawns[0].Disabled[0]=true;Reject(()=>WorkWire.Encode(state));});
Check("out of range priority rejected",()=>{var state=WorkFixture();state.Pawns[0].Priorities[0]=5;Reject(()=>WorkWire.Encode(state));});
Check("unknown timetable assignment rejected",()=>{var state=WorkFixture();state.Pawns[0].Hours[4]="Wall";Reject(()=>WorkWire.Encode(state));});
Check("incomplete timetable rejected",()=>{var state=WorkFixture();state.Pawns[0].Hours=new[]{"Work"};Reject(()=>WorkWire.Encode(state));});
Check("duplicate worker identity rejected",()=>{var state=WorkFixture();state.Pawns.Add(state.Pawns[0]);Reject(()=>WorkWire.Encode(state));});
Check("duplicate work definition rejected",()=>{var state=WorkFixture();state.Work.Add(state.Work[0]);Reject(()=>WorkWire.Encode(state));});
Check("work column length mismatch rejected",()=>{var state=WorkFixture();state.Pawns[0].Priorities=Array.Empty<byte>();Reject(()=>WorkWire.Encode(state));});
Check("work state scope and map required",()=>{var state=WorkFixture();state.Scope="";Reject(()=>WorkWire.Encode(state));state.Scope=scope;state.Map="";Reject(()=>WorkWire.Encode(state));});
Check("work and schedule intent roundtrip",()=>{var c=Order();c.Action=ActionKind.Work;c.Def="Mining";c.Value=4;Assert(IntentWire.Decode(IntentWire.Encode(c)).Value==4);c.Action=ActionKind.Schedule;c.Value=-1;c.Def="Sleep";Assert(IntentWire.Decode(IntentWire.Encode(c)).Def=="Sleep");});
Check("schedule retry cannot change assigned hour",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.Schedule;c.Value=0;c.Def="Work";int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Value=23;Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("work mode is permission guarded and deduplicated",()=>{var l=new CommandLedger(scope);var c=Order();c.Action=ActionKind.WorkMode;c.Value=1;int n=0;Assert(!l.Execute(c,false,1,_=>{n++;return null;}).Accepted);Assert(l.Execute(c,true,2,_=>{n++;return null;}).Replayed&&n==0);});
Check("null native assignment label is rejected cleanly",()=>{var state=WorkFixture();state.Work[0].Label=null!;Reject(()=>WorkWire.Encode(state));});
Check("work decoder bounds worker count before allocation",()=>{var data=Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,"0");w.Write(1);w.Write(true);w.Write(0);w.Write(1);Wire.Text(w,"Work");Wire.Text(w,"Work");w.Write(257);});Reject(()=>WorkWire.Decode(data));});
ResearchState ResearchFixture(){var s=new ResearchState{Scope=scope,Current="Battery",Tick=10};s.Projects.Add(new ResearchProjectView{Def="Battery",Label="Battery",Cost=400,Progress=12,Available=true});return s;}
Check("research catalogue and fractional progress roundtrip",()=>{var s=ResearchFixture();s.Projects[0].Progress=12.25f;var d=ResearchWire.Decode(ResearchWire.Encode(s));Assert(d.Current=="Battery"&&d.Projects[0].Progress==12.25f&&d.Scope==scope);});
Check("unknown current research rejected",()=>{var s=ResearchFixture();s.Current="Wall";Reject(()=>ResearchWire.Encode(s));});
Check("duplicate research definitions rejected",()=>{var s=ResearchFixture();s.Projects.Add(s.Projects[0]);Reject(()=>ResearchWire.Encode(s));});
Check("research nonfinite progress rejected",()=>{foreach(var value in new[]{float.NaN,float.PositiveInfinity,-1f}){var s=ResearchFixture();s.Projects[0].Progress=value;Reject(()=>ResearchWire.Encode(s));}});
Check("research invalid cost rejected",()=>{foreach(var value in new[]{float.NaN,float.PositiveInfinity,0f,-1f}){var s=ResearchFixture();s.Projects[0].Cost=value;Reject(()=>ResearchWire.Encode(s));}});
Check("finished research cannot remain active",()=>{var s=ResearchFixture();s.Projects[0].Finished=true;s.Projects[0].Available=false;Reject(()=>ResearchWire.Encode(s));});
Check("finished research cannot be available",()=>{var s=ResearchFixture();s.Current="";s.Projects[0].Finished=true;Reject(()=>ResearchWire.Encode(s));});
Check("research count bounded before decoding",()=>Reject(()=>ResearchWire.Decode(Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,"");w.Write(0);w.Write(2049);})))) ;
Check("research trailing bytes rejected",()=>Reject(()=>ResearchWire.Decode(ResearchWire.Encode(ResearchFixture()).Concat(new byte[]{0}).ToArray())));
Check("research state requires valid scope",()=>{var s=ResearchFixture();s.Scope="old";Reject(()=>ResearchWire.Encode(s));});
Check("research intent roundtrip and conflicting retry",()=>{var c=Order();c.Action=ActionKind.Research;c.Def="Battery";c.Value=1;Assert(IntentWire.Decode(IntentWire.Encode(c)).Def=="Battery");var l=new CommandLedger(scope);int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Value=0;Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("research permission rejection is cached",()=>{var c=Order();c.Action=ActionKind.Research;c.Def="Battery";var l=new CommandLedger(scope);Assert(!l.Execute(c,false,1,_=>throw new Exception()).Accepted);Assert(l.Execute(c,true,2,_=>throw new Exception()).Replayed);});
ProductionState ProductionFixture(){var s=new ProductionState{Scope=scope,Map="0",Tick=42};var t=new ProductionTableView{Id=40,Label="Stove",Usable=true};t.Recipes.Add(new ProductionRecipeView{Def="CookMealSimple",Label="Simple meal"});t.Bills.Add(new ProductionBillView{Id="Bill_CookMealSimple_1",Recipe="CookMealSimple",Label="Cook",Mode=0,Count=3,Target=10,Radius=999,MaxSkill=20});s.Tables.Add(t);return s;}
Check("production queue and native bill identity roundtrip",()=>{var d=ProductionWire.Decode(ProductionWire.Encode(ProductionFixture()));Assert(d.Tables[0].Bills[0].Count==3&&d.Tables[0].Recipes[0].Def=="CookMealSimple"&&d.Scope==scope&&d.Tables[0].Usable);});
Check("production queue order preserved",()=>{var s=ProductionFixture();var b=new ProductionBillView{Id="Bill_second_2",Recipe="Other",Label="Other",MaxSkill=20};s.Tables[0].Bills.Insert(0,b);Assert(ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Bills[0].Id==b.Id);});
Check("duplicate native bill identity rejected across tables",()=>{var s=ProductionFixture();s.Tables.Add(new ProductionTableView{Id=41,Label="Other",Bills=new(){s.Tables[0].Bills[0]}});Reject(()=>ProductionWire.Encode(s));});
Check("duplicate table identity rejected",()=>{var s=ProductionFixture();s.Tables.Add(s.Tables[0]);Reject(()=>ProductionWire.Encode(s));});
Check("duplicate recipe rejected",()=>{var s=ProductionFixture();s.Tables[0].Recipes.Add(s.Tables[0].Recipes[0]);Reject(()=>ProductionWire.Encode(s));});
Check("production scopes cannot be empty",()=>{var s=ProductionFixture();s.Scope="";Reject(()=>ProductionWire.Encode(s));});
Check("production map cannot be empty",()=>{var s=ProductionFixture();s.Map="";Reject(()=>ProductionWire.Encode(s));});
Check("production mode bounds rejected",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].Mode=3;Reject(()=>ProductionWire.Encode(s));});
Check("production store bounds rejected",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].Store=3;Reject(()=>ProductionWire.Encode(s));});
Check("negative native repeat count rejected",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].Count=-1;Reject(()=>ProductionWire.Encode(s));});
Check("production invalid skill ranges rejected",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].MinSkill=21;Reject(()=>ProductionWire.Encode(s));s.Tables[0].Bills[0].MinSkill=-1;Reject(()=>ProductionWire.Encode(s));});
Check("nonfinite ingredient search radius rejected",()=>{foreach(var v in new[]{float.NaN,float.PositiveInfinity,-1f,1000f}){var s=ProductionFixture();s.Tables[0].Bills[0].Radius=v;Reject(()=>ProductionWire.Encode(s));}});
Check("native bill limit enforced",()=>{var s=ProductionFixture();for(int i=1;i<=15;i++)s.Tables[0].Bills.Add(new ProductionBillView{Id="Bill_"+i,Recipe="Cook",Label="Cook",MaxSkill=20});Reject(()=>ProductionWire.Encode(s));});
Check("production table count bounded before allocation",()=>Reject(()=>ProductionWire.Decode(Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,"0");w.Write(1);w.Write(0);w.Write(257);})))) ;
Check("production trailing bytes rejected",()=>Reject(()=>ProductionWire.Decode(ProductionWire.Encode(ProductionFixture()).Concat(new byte[]{0}).ToArray())));
Check("production bill survives unavailable recipe catalogue",()=>{var s=ProductionFixture();s.Tables[0].Recipes.Clear();Assert(ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Bills.Count==1);});
Check("production Unicode table labels preserved",()=>{var s=ProductionFixture();s.Tables[0].Label="Плита 🐈";Assert(ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Label==s.Tables[0].Label);});
Check("bill identity and table target in intent roundtrip",()=>{var c=Order();c.Action=ActionKind.Bill;c.Value=(int)BillAction.Delete;c.Target=40;c.Stuff="Bill_CookMealSimple_1";var d=IntentWire.Decode(IntentWire.Encode(c));Assert(d.Target==40&&d.Stuff==c.Stuff&&d.Value==2);});
Check("bill retry cannot select a different native bill",()=>{var c=Order();c.Action=ActionKind.Bill;c.Stuff="Bill_one";var l=new CommandLedger(scope);int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Stuff="Bill_two";Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("bill permission denial cannot execute on retry",()=>{var c=Order();c.Action=ActionKind.Bill;var l=new CommandLedger(scope);Assert(!l.Execute(c,false,1,_=>throw new Exception()).Accepted);Assert(l.Execute(c,true,2,_=>throw new Exception()).Replayed);});
Check("storage quality and hit points survive full snapshot",()=>{var m=Fixture();m.Zones.Add(new ZoneView{Id=1,Label="Quality",QualityMin=2,QualityMax=4,HpMin=0.35f,HpMax=0.85f});var r=new MapReceiver();Feed(r,m);var z=r.Current!.Zones[0];Assert(z.QualityMin==2&&z.QualityMax==4&&z.HpMin==0.35f&&z.HpMax==0.85f);});
Check("storage filter ranges update atomically through delta",()=>{var a=Fixture();a.Zones.Add(new ZoneView{Id=1,Label="Quality"});var b=Fixture(2);b.Zones.Add(new ZoneView{Id=1,Label="Quality",QualityMin=3,HpMin=0.5f});var r=new MapReceiver();Feed(r,a);var frames=DeltaWire.Encode(a,b);foreach(var frame in frames.Take(frames.Count-1))r.Accept(frame);Assert(r.Current!.Zones[0].QualityMin==0);r.Accept(frames.Last());Assert(r.Current!.Zones[0].QualityMin==3&&r.Current.Zones[0].HpMin==0.5f);});
Check("reversed storage quality rejected",()=>Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,QualityMin=5,QualityMax=2})));
Check("unknown storage quality rejected",()=>Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,QualityMax=7})));
Check("reversed storage hit points rejected",()=>Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,HpMin=0.9f,HpMax=0.1f})));
Check("nonfinite storage hit points rejected",()=>{foreach(var v in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity}){Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,HpMin=v}));Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,HpMax=v}));}});
Check("storage hit points outside normalized range rejected",()=>{Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,HpMin=-0.01f}));Reject(()=>ZoneWire.Validate(new ZoneView{Id=1,HpMax=1.01f}));});
Check("storage range intent carries both endpoints",()=>{var c=Order();c.Action=ActionKind.Zone;c.Value=(int)ZoneAction.Hitpoints;c.X=35;c.Z=85;c.Target=9;var d=IntentWire.Decode(IntentWire.Encode(c));Assert(d.X==35&&d.Z==85&&d.Target==9);});
Check("bill ingredient filter roundtrip",()=>{var s=ProductionFixture();var b=s.Tables[0].Bills[0];b.Ingredients.Add(new ProductionRecipeView{Def="Meat_Muffalo",Label="Мясо"});b.Allowed.Add("Meat_Muffalo");var d=ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Bills[0];Assert(d.Allowed.Single()=="Meat_Muffalo"&&d.Ingredients.Single().Label=="Мясо");});
Check("unknown bill ingredient selection rejected",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].Allowed.Add("Wall");Reject(()=>ProductionWire.Encode(s));});
Check("duplicate bill ingredient definition rejected",()=>{var s=ProductionFixture();var b=s.Tables[0].Bills[0];var d=new ProductionRecipeView{Def="Meat",Label="Meat"};b.Ingredients.Add(d);b.Ingredients.Add(d);Reject(()=>ProductionWire.Encode(s));});
Check("duplicate allowed bill ingredient rejected",()=>{var s=ProductionFixture();var b=s.Tables[0].Bills[0];b.Ingredients.Add(new ProductionRecipeView{Def="Meat",Label="Meat"});b.Allowed.Add("Meat");b.Allowed.Add("Meat");Reject(()=>ProductionWire.Encode(s));});
void HashCase(Action<string> test){string root=Path.Combine(Path.GetTempPath(),"rimcoop-hash-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try{File.WriteAllText(Path.Combine(root,"game.dll"),"game");foreach(string name in new[]{"a","b","settings"})Directory.CreateDirectory(Path.Combine(root,name));File.WriteAllText(Path.Combine(root,"a","Defs.xml"),"<Defs/>");File.WriteAllText(Path.Combine(root,"b","Mod.dll"),"assembly");test(root);}finally{Directory.Delete(root,true);}}
string Hash(string root,bool reverse=false)=>CompatibilityHash.Compute(Path.Combine(root,"game.dll"),(reverse?new[]{"b","a"}:new[]{"a","b"}).Select(n=>new ContentPack{Id=n,Root=Path.Combine(root,n)}),Path.Combine(root,"settings"));
Check("content fingerprints preserve active load order",()=>HashCase(r=>Assert(Hash(r)!=Hash(r,true))));
Check("content fingerprint changes for mod XML",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"a","Defs.xml"),"<Defs><Thing/></Defs>");Assert(before!=Hash(r));}));
Check("content fingerprint changes for mod DLL",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"b","Mod.dll"),"changed assembly");Assert(before!=Hash(r));}));
Check("content fingerprint changes for game assembly",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"game.dll"),"changed game");Assert(before!=Hash(r));}));
Check("content fingerprint includes saved mod settings",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"settings","Mod_Other_Settings.xml"),"<setting>1</setting>");Assert(before!=Hash(r));}));
Check("content fingerprint excludes RimCoop's own settings (player name, last address)",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"settings","Mod_RimCoop_CoopMod.xml"),"<playerName>Ivan</playerName>");Assert(before==Hash(r));}));
Check("content fingerprint excludes ModsConfig (version and DLC list per computer)",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"settings","ModsConfig.xml"),"<knownExpansions/>");Assert(before==Hash(r));}));
Check("content fingerprint excludes Finder and Explorer files",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"a",".DS_Store"),"x");File.WriteAllText(Path.Combine(r,"b","Thumbs.db"),"x");File.WriteAllText(Path.Combine(r,"b","desktop.ini"),"x");Assert(before==Hash(r));}));
Check("a mod installed twice (id_steam) matches the same mod with the plain id",()=>HashCase(r=>{string H(string id)=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new[]{new ContentPack{Id=id,Root=Path.Combine(r,"a")}},Path.Combine(r,"settings"),"v");Assert(H("stickeers.rimcoop_steam")==H("stickeers.rimcoop"));Assert(H("stickeers.rimcoop")!=H("other.mod"));}));
Check("official content identified by id only",()=>HashCase(r=>{string H()=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new[]{new ContentPack{Id="a",Root=Path.Combine(r,"a"),Official=true}},Path.Combine(r,"settings"));var before=H();File.WriteAllText(Path.Combine(r,"a","Defs.xml"),"<Defs><Platform/></Defs>");Assert(before==H());}));
Check("explicit settings list ignores other files and folder names",()=>HashCase(r=>{string H(string folder)=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new ContentPack[0],Path.Combine(r,"settings"),"v",null,new[]{new KeyValuePair<string,string>("other.mod/Settings",Path.Combine(r,"settings","Mod_"+folder+"_Settings.xml"))});File.WriteAllText(Path.Combine(r,"settings","Mod_Folder1_Settings.xml"),"<x/>");File.WriteAllText(Path.Combine(r,"settings","Mod_Folder2_Settings.xml"),"<x/>");File.WriteAllText(Path.Combine(r,"settings","Mod_Removed_Old.xml"),"<y/>");Assert(H("Folder1")==H("Folder2"));}));
Check("game version text replaces the assembly digest",()=>HashCase(r=>{string H()=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new ContentPack[0],Path.Combine(r,"settings"),"1.6.4871 rev597");var before=H();File.WriteAllText(Path.Combine(r,"game.dll"),"mac build");Assert(before==H());}));
Check("content fingerprint excludes personal preferences",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"settings","Prefs.xml"),"<volume>0</volume>");Assert(before==Hash(r));}));
Check("content fingerprint excludes mod documentation",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"a","README.md"),"notes");Assert(before==Hash(r));}));
Check("content fingerprint independent of installation path",()=>HashCase(r=>HashCase(other=>Assert(Hash(r)==Hash(other)))));
Check("content fingerprint detects added definition files",()=>HashCase(r=>{var before=Hash(r);File.WriteAllText(Path.Combine(r,"a","Extra.XML"),"<Defs/>");Assert(before!=Hash(r));}));
Check("player list carries the host's cheat access for guests",()=>{var players=new[]{new RosterEntry{Name="Хост",Host=true},new RosterEntry{Name="Гость"}};var list=RosterWire.Decode(RosterWire.Encode(players,1,2),out var cheats);Assert(list.Count==2&&list[1].You&&cheats==2);RosterWire.Decode(RosterWire.Encode(players,1),out cheats);Assert(cheats==0);var bad=RosterWire.Encode(players,1,2);bad[bad.Length-1]=7;Reject(()=>RosterWire.Decode(bad));});
Check("cursor frames round-trip and reject broken numbers",()=>{var own=CursorWire.Own(CursorWire.Own(new CursorInfo{Map=3,X=1.5f,Z=2.5f,CamX=10,CamZ=20}));Assert(own.Map==3&&own.X==1.5f&&own.CamZ==20);var list=CursorWire.Decode(CursorWire.Encode(new[]{new CursorInfo{Name="Ваня",Map=1,X=4,Z=5,Color=2}}));Assert(list.Count==1&&list[0].Name=="Ваня"&&list[0].Color==2);Reject(()=>CursorWire.Own(CursorWire.Own(new CursorInfo{X=float.NaN})));});
Check("cursor frames carry the building being placed and reject a broken one",()=>{
 var c=new CursorInfo{Name="Ваня",Map=2,X=1,Z=1,PlacingDef="Wall",PlacingStuff="WoodLog",PlacingRot=3};c.DragCells.Add((10,20));c.DragCells.Add((11,20));
 foreach(var copy in new[]{CursorWire.Own(CursorWire.Own(c)),CursorWire.Decode(CursorWire.Encode(new[]{c}))[0]})
  Assert(copy.PlacingDef=="Wall"&&copy.PlacingStuff=="WoodLog"&&copy.PlacingRot==3&&copy.DragCells.Count==2&&copy.DragCells[1]==(11,20));
 var long_=new CursorInfo{PlacingDef="Wall"};for(int i=0;i<300;i++)long_.DragCells.Add((i,i));Assert(CursorWire.Own(CursorWire.Own(long_)).DragCells.Count==CursorWire.MaxDragCells);
 Assert(CursorWire.Own(CursorWire.Own(new CursorInfo())).PlacingDef=="");
 var zone=new CursorInfo{UsingTool=true,DragRect=true};zone.DragCells.Add((1,2));zone.DragCells.Add((200,90));
 var back=CursorWire.Own(CursorWire.Own(zone));Assert(back.UsingTool&&back.DragRect&&back.DragCells[1]==(200,90));
 Reject(()=>CursorWire.Own(CursorWire.Own(new CursorInfo{DragRect=true})));
 Reject(()=>CursorWire.Own(CursorWire.Own(new CursorInfo{PlacingDef="Wall",PlacingRot=7})));
});
Check("cursor frames carry the host's music",()=>{
 var c=new CursorInfo{ReportsMusic=true,Song="Song_A",SongTime=42.5f,PlacingDef="Wall"};
 foreach(var copy in new[]{CursorWire.Own(CursorWire.Own(c)),CursorWire.Decode(CursorWire.Encode(new[]{c}))[0]})Assert(copy.ReportsMusic&&copy.Song=="Song_A"&&copy.SongTime==42.5f&&copy.PlacingDef=="Wall");
 Assert(!CursorWire.Own(CursorWire.Own(new CursorInfo())).ReportsMusic);
 Reject(()=>CursorWire.Own(CursorWire.Own(new CursorInfo{ReportsMusic=true,SongTime=float.NaN})));
});
Check("cursor frames carry the world map and the selection",()=>{var c=new CursorInfo{World=true,Tile=1234,Layer=1,PlacingGravship=true};c.Things.AddRange(new[]{5,6,7});c.WorldObjects.Add(42);var own=CursorWire.Own(CursorWire.Own(c));Assert(own.World&&own.PlacingGravship&&own.Tile==1234&&own.Layer==1&&own.Things.Count==3&&own.Things[2]==7&&own.WorldObjects[0]==42);var list=CursorWire.Decode(CursorWire.Encode(new[]{c}));Assert(list[0].World&&list[0].Things.Count==3);var big=new CursorInfo();for(int i=0;i<200;i++)big.Things.Add(i);Assert(CursorWire.Own(CursorWire.Own(big)).Things.Count==CursorWire.MaxSelected);});
Check("desync report carries a packed breakdown and stays readable without one",()=>{var d=new string('A',64);var packed=DesyncDetail.Pack("map0.pawn.5=1,2 Goto\ncolony.research=X:3");LockstepWire.Desync(LockstepWire.Desync(60,d,packed),out int t,out string g,out byte[] det);Assert(t==60&&g==d&&DesyncDetail.Unpack(det).Contains("pawn.5"));LockstepWire.Desync(LockstepWire.Desync(120,d),out t,out g,out det);Assert(t==120&&det.Length==0);});
Check("desync breakdown names only the differing entries",()=>{var diff=DesyncDetail.Diff("a=1\nb=2\nc=3","a=1\nb=5\nd=4");Assert(diff.Count==3&&diff[0]=="b: host 2 | guest 5"&&diff.Any(x=>x.StartsWith("c: host 3 | guest (none)"))&&diff.Any(x=>x.StartsWith("d: host (none)")));});
static string CmdTrace(int tick,int idx,long id,string action,string before,string def,string after,int draws)=>"operation."+tick.ToString("D10")+"."+idx.ToString("D2")+"=b1/c1 command #"+id+" "+action+" map=0 p7 rng="+before+"\noperation."+tick.ToString("D10")+"."+(idx+1).ToString("D2")+"=b1/c1 command-done #"+id+" def="+def+" rng="+after+" draws="+draws;
Check("command RNG report: equal streams give no culprit",()=>{var t=CmdTrace(10,0,1,"Move","5:3","-","5:3",0)+"\n"+CmdTrace(10,2,2,"Build","5:3","Wall","5:9",6);var v=CommandRngReport.Analyze(t,t);Assert(!v.Found&&v.Summary.Contains("agrees across all 2"));});
Check("command RNG report: a different number of draws names that command and its def",()=>{var h=CmdTrace(10,0,1,"Move","5:3","-","5:3",0)+"\n"+CmdTrace(10,2,2,"Build","5:3","Wall","5:9",6);var g=CmdTrace(10,0,1,"Move","5:3","-","5:3",0)+"\n"+CmdTrace(10,2,2,"Build","5:3","Wall","5:10",7);var v=CommandRngReport.Analyze(h,g);Assert(v.Found&&!v.DifferedBefore&&v.Id==2&&v.Def=="Wall"&&v.Tick==10&&v.Summary.Contains("host drew 6")&&v.Summary.Contains("guest drew 7"));});
Check("command RNG report: a stream that already differed blames the earlier ticks, not the command",()=>{var h=CmdTrace(10,0,1,"Move","5:3","-","5:3",0);var g=CmdTrace(10,0,1,"Move","5:4","-","5:4",0);var v=CommandRngReport.Analyze(h,g);Assert(v.Found&&v.DifferedBefore&&v.Id==1&&v.Summary.Contains("already differed"));});
Check("command RNG report: only commands both traces hold are compared, oldest first",()=>{var h=CmdTrace(8,0,1,"Move","5:1","-","5:1",0)+"\n"+CmdTrace(12,0,3,"Move","5:5","-","5:6",1);var g=CmdTrace(12,0,3,"Move","5:5","-","5:7",2)+"\n"+CmdTrace(14,0,4,"Move","5:7","-","5:7",0);var v=CommandRngReport.Analyze(h,g);Assert(v.Found&&v.Id==3);var none=CommandRngReport.Analyze("","");Assert(!none.Found&&none.Summary.Contains("No command"));});
Check("desync cause names the first journal event that differs",()=>{
 string common="colony.ids=X\noperation.window=450\noperation.0000000100.00=b1/c1 +Filth_Blood#5 m0@5,6 x1\n";
 var c=DesyncCause.Find(common+"operation.0000000110.00=b2/c1 +Filth_Blood#7 m0@7,8 x1",common);
 Assert(c!=null&&c.Op=='+'&&c.Def=="Filth_Blood"&&c.X==7&&c.Z==8&&c.Tick==110&&c.Side=="host"&&!c.OutsideSim);
 c=DesyncCause.Find(common,common+"operation.0000000105.00=b2/c1 -Fire#9 m1@1,2 Vanish OUTSIDE-SIM");
 Assert(c!=null&&c.Side=="guest"&&c.OutsideSim&&c.Map=="1"&&c.Op=='-');
 c=DesyncCause.Find(common+"operation.0000000120.00=b3/c1 > Pawn.Tick rng=1:2",common+"operation.0000000120.00=b3/c1 > Pawn.Tick rng=1:3");
 Assert(c!=null&&c.Op=='*'&&c.Side=="both"&&c.Via=="> Pawn.Tick rng=1:2");
 // the same events under another batch or checkpoint number are the same
 Assert(DesyncCause.Find(common,common.Replace("b1/c1","b4/c2"))==null);
 // an extra event on one side shifts the rest of its tick
 string two="operation.0000000130.00=b1/c1 command a\noperation.0000000130.01=b1/c1 command b";
 c=DesyncCause.Find(common+two,common+"operation.0000000130.00=b1/c1 command b");
 Assert(c!=null&&c.Side=="host"&&c.Via=="command a");
 Assert(DesyncCause.Find("colony.ids=X",common)==null);
});
Check("xml line endings and byte-order mark do not change the fingerprint",()=>HashCase(r=>{var x=Path.Combine(r,"a","Defs.xml");File.WriteAllText(x,"<Defs>\n<A/>\n</Defs>");var before=Hash(r);File.WriteAllBytes(x,new byte[]{0xEF,0xBB,0xBF}.Concat(System.Text.Encoding.UTF8.GetBytes("<Defs>\r\n<A/>\r\n</Defs>")).ToArray());Assert(before==Hash(r));File.WriteAllText(x,"<Defs>\n<B/>\n</Defs>");Assert(before!=Hash(r));}));
Check("source code, build leftovers and Workshop page files do not change the fingerprint",()=>HashCase(r=>{var before=Hash(r);var a=Path.Combine(r,"a");Directory.CreateDirectory(Path.Combine(a,"Source","obj"));File.WriteAllText(Path.Combine(a,"Source","Thing.cs"),"class A{}\r\n");File.WriteAllText(Path.Combine(a,"Source","obj","x.csproj.user"),"C:\\Users\\someone");File.WriteAllText(Path.Combine(a,"Assemblies.csproj"),"x");Directory.CreateDirectory(Path.Combine(a,"About"));File.WriteAllText(Path.Combine(a,"About","Manifest.xml"),"<m/>");File.WriteAllText(Path.Combine(a,"About","Preview.png"),"p");Assert(before==Hash(r));}));
Check("other text files (json, shaders) ignore line endings and byte-order mark",()=>HashCase(r=>{var x=Path.Combine(r,"a","Data.json");File.WriteAllText(x,"{\n\"a\":1\n}");var before=Hash(r);File.WriteAllText(x,"{\r\n\"a\":1\r\n}");Assert(before==Hash(r));File.WriteAllText(x,"{\n\"a\":2\n}");Assert(before!=Hash(r));}));
Check("a loaded mod file still changes the fingerprint",()=>HashCase(r=>{var before=Hash(r);Directory.CreateDirectory(Path.Combine(r,"a","Assemblies"));File.WriteAllBytes(Path.Combine(r,"a","Assemblies","A.dll"),new byte[]{1,2,3});Assert(before!=Hash(r));}));
Check("saved settings ignore line endings and byte-order mark",()=>HashCase(r=>{var f=Path.Combine(r,"s.xml");string H()=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new ContentPack[0],Path.Combine(r,"none"),"v",null,new[]{new KeyValuePair<string,string>("m/S",f)});File.WriteAllText(f,"<S>\n<a>1</a>\n</S>");var before=H();File.WriteAllBytes(f,new byte[]{0xEF,0xBB,0xBF}.Concat(System.Text.Encoding.UTF8.GetBytes("<S>\r\n<a>1</a>\r\n</S>")).ToArray());Assert(before==H());File.WriteAllText(f,"<S>\n<a>2</a>\n</S>");Assert(before!=H());}));
Check("Camera+ and other interface-only mods have personal settings and not compared",()=>{Assert(ModListDiff.HasPersonalSettings("DawnsGlow.qualcolor")&&ModListDiff.HasPersonalSettings("Jaxe.RimHUD")&&ModListDiff.HasPersonalSettings("brrainz.cameraplus")&&ModListDiff.HasPersonalSettings("Brrainz.CameraPlus_steam")&&!ModListDiff.HasPersonalSettings("brrainz.harmony"));});
Check("report names each file of a small mod",()=>HashCase(r=>{var report=new List<string>();CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new[]{new ContentPack{Id="a",Root=Path.Combine(r,"a")}},Path.Combine(r,"settings"),"v",report);Assert(report.Any(l=>l.StartsWith("file a/",StringComparison.Ordinal)));}));
Check("content fingerprint rejects missing content pack",()=>HashCase(r=>Reject(()=>CompatibilityHash.Compute(Path.Combine(r,"game.dll"),new[]{new ContentPack{Id="missing",Root=Path.Combine(r,"missing")}},Path.Combine(r,"settings")))));
Check("forced native pause is distinct from requested speed",()=>{var v=new ColonyView{Speed=3,ForcedPause=true,PauseReason="Host dialog pauses simulation"};var d=Wire.Snapshot(Wire.Snapshot(v));Assert(d.Speed==3&&d.ForcedPause&&d.PauseReason==v.PauseReason);});
Check("pause reason length bounded",()=>Reject(()=>Wire.Snapshot(new ColonyView{PauseReason=new string('x',257)})));
AreaState AreaFixture(){var s=new AreaState{Scope=scope,Map="0",Tick=42,Width=5,Height=3};s.Areas.Add(new AllowedAreaView{Id=2,Label="Safe",Cells=new byte[]{1,0}});s.Pawns.Add(new AreaPawnView{Id=11,Name="Worker",Area=2,Respects=true});return s;}
Check("allowed area bitset and assignment roundtrip",()=>{var s=AreaFixture();var d=AreaWire.Decode(AreaWire.Encode(s));Assert(d.Areas[0].At(0)&&!d.Areas[0].At(1)&&d.Pawns[0].Area==2&&d.Pawns[0].Respects);});
Check("home area is explicitly read only",()=>{var s=AreaFixture();s.Areas[0].Editable=false;Assert(!AreaWire.Decode(AreaWire.Encode(s)).Areas[0].Editable);});
Check("unrestricted pawn assignment survives roundtrip",()=>{var s=AreaFixture();s.Pawns[0].Area=0;Assert(AreaWire.Decode(AreaWire.Encode(s)).Pawns[0].Area==0);});
Check("temporarily ignored area remains assigned",()=>{var s=AreaFixture();s.Pawns[0].Respects=false;var d=AreaWire.Decode(AreaWire.Encode(s)).Pawns[0];Assert(!d.Respects&&d.Area==2);});
Check("unknown assigned area rejected",()=>{var s=AreaFixture();s.Pawns[0].Area=99;Reject(()=>AreaWire.Encode(s));});
Check("duplicate allowed area identity rejected",()=>{var s=AreaFixture();s.Areas.Add(s.Areas[0]);Reject(()=>AreaWire.Encode(s));});
Check("duplicate area pawn identity rejected",()=>{var s=AreaFixture();s.Pawns.Add(s.Pawns[0]);Reject(()=>AreaWire.Encode(s));});
Check("area cell payload length checked",()=>{var s=AreaFixture();s.Areas[0].Cells=new byte[1];Reject(()=>AreaWire.Encode(s));});
Check("area padding bits cannot contain phantom cells",()=>{var s=AreaFixture();s.Areas[0].Cells[1]=128;Reject(()=>AreaWire.Encode(s));});
Check("area dimensions bounded before allocation",()=>Reject(()=>AreaWire.Decode(Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,"0");w.Write(42);w.Write(int.MaxValue);w.Write(int.MaxValue);})))) ;
Check("area scope required",()=>{var s=AreaFixture();s.Scope="old";Reject(()=>AreaWire.Encode(s));});
Check("allowed area maximum map fits network budget",()=>{var s=AreaFixture();s.Width=s.Height=512;s.Areas.Clear();for(int i=1;i<=16;i++)s.Areas.Add(new AllowedAreaView{Id=i,Label="Area",Cells=new byte[32768]});Assert(AreaWire.Encode(s).Length<Wire.MaxFrame-17);});
Check("area truncated bitset rejected",()=>{var b=AreaWire.Encode(AreaFixture());Reject(()=>AreaWire.Decode(b.Take(b.Length-8).ToArray()));});
Check("area trailing bytes rejected",()=>Reject(()=>AreaWire.Decode(AreaWire.Encode(AreaFixture()).Concat(new byte[]{0}).ToArray())));
Check("area rectangle endpoints preserved in command",()=>{var c=Order();c.Action=ActionKind.Area;c.Value=(int)AreaAction.Add;c.Target=2;c.X=10;c.Z=11;c.X2=20;c.Z2=21;var d=IntentWire.Decode(IntentWire.Encode(c));Assert(d.Target==2&&d.X2==20&&d.Z2==21);});
Check("area retry cannot replace its target",()=>{var c=Order();c.Action=ActionKind.Area;c.Target=2;var l=new CommandLedger(scope);int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Target=3;Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("area assignment needs pawn permission",()=>{var c=Order();c.Action=ActionKind.Area;c.Value=(int)AreaAction.Assign;Assert(!AuthorityPolicy.Allows(c,false,false,true)&&AuthorityPolicy.Allows(c,false,true,false));});
Check("area painting needs colony permission",()=>{var c=Order();c.Action=ActionKind.Area;foreach(var op in new[]{AreaAction.Create,AreaAction.Rename,AreaAction.Delete,AreaAction.Add,AreaAction.Remove,AreaAction.Invert,AreaAction.Clear}){c.Value=(int)op;Assert(!AuthorityPolicy.Allows(c,false,true,false)&&AuthorityPolicy.Allows(c,false,false,true));}});
Check("time permissions cannot edit colony or pawns",()=>{var c=Order();foreach(var kind in Enum.GetValues<ActionKind>()){c.Action=kind;Assert(AuthorityPolicy.Allows(c,true,false,false)==(kind==ActionKind.Speed));}});
Check("unknown future command is denied by default",()=>{var c=Order();c.Action=(ActionKind)255;Assert(!AuthorityPolicy.Allows(c,true,true,true));});
PawnPolicyState PolicyFixture(){var s=new PawnPolicyState{Scope=scope,Map="0",Tick=42};s.Choices.Add(new PolicyChoiceView{Key=new string('f',32),Label="Lavish",Kind=0});s.Choices.Add(new PolicyChoiceView{Key=new string('a',32),Label="Anything",Kind=1});s.Choices.Add(new PolicyChoiceView{Key=new string('d',32),Label="No drugs",Kind=2});s.Pawns.Add(new PawnPolicyView{Id=12,Name="Worker",Food=s.Choices[0].Key,Apparel=s.Choices[1].Key,Drug=s.Choices[2].Key,Medical=4,CanMedical=true,CanSelfTend=true,SelfTend=true,Hostility=2,CanHostility=true});return s;}
Check("pawn policy state roundtrip preserves all settings",()=>{var d=PawnPolicyWire.Decode(PawnPolicyWire.Encode(PolicyFixture()));var p=d.Pawns.Single();Assert(p.Medical==4&&p.Hostility==2&&p.SelfTend&&p.CanMedical&&p.CanHostility&&p.CanSelfTend&&p.Food==d.Choices[0].Key&&p.Apparel==d.Choices[1].Key&&p.Drug==d.Choices[2].Key);});
Check("unavailable policy tracker encoded explicitly",()=>{var s=PolicyFixture();s.Pawns[0].Apparel="";Assert(PawnPolicyWire.Decode(PawnPolicyWire.Encode(s)).Pawns[0].Apparel=="");});
Check("unknown assigned policy rejected",()=>{var s=PolicyFixture();s.Pawns[0].Food=new string('b',32);Reject(()=>PawnPolicyWire.Encode(s));});
Check("food cannot reference an apparel policy",()=>{var s=PolicyFixture();s.Pawns[0].Food=s.Choices[1].Key;Reject(()=>PawnPolicyWire.Encode(s));});
Check("drug cannot reference a food policy",()=>{var s=PolicyFixture();s.Pawns[0].Drug=s.Choices[0].Key;Reject(()=>PawnPolicyWire.Encode(s));});
Check("duplicate opaque policy key rejected",()=>{var s=PolicyFixture();s.Choices[1].Key=s.Choices[0].Key;Reject(()=>PawnPolicyWire.Encode(s));});
Check("unknown policy kind rejected",()=>{var s=PolicyFixture();s.Choices[0].Kind=3;Reject(()=>PawnPolicyWire.Encode(s));});
Check("invalid medical care category rejected",()=>{var s=PolicyFixture();s.Pawns[0].Medical=5;Reject(()=>PawnPolicyWire.Encode(s));});
Check("invalid hostility response rejected",()=>{var s=PolicyFixture();s.Pawns[0].Hostility=3;Reject(()=>PawnPolicyWire.Encode(s));});
Check("duplicate pawn policy row rejected",()=>{var s=PolicyFixture();s.Pawns.Add(s.Pawns[0]);Reject(()=>PawnPolicyWire.Encode(s));});
Check("pawn policy catalogue bounded before allocation",()=>Reject(()=>PawnPolicyWire.Decode(Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,"0");w.Write(1);w.Write(385);})))) ;
Check("pawn policy scope is required",()=>{var s=PolicyFixture();s.Scope="old";Reject(()=>PawnPolicyWire.Encode(s));});
Check("pawn policy trailing bytes rejected",()=>Reject(()=>PawnPolicyWire.Decode(PawnPolicyWire.Encode(PolicyFixture()).Concat(new byte[]{0}).ToArray())));
Check("policy assignment intent preserves opaque identity",()=>{var c=Order();c.Action=ActionKind.PawnPolicy;c.Value=(int)PawnPolicyAction.Food;c.Def=new string('f',32);Assert(IntentWire.Decode(IntentWire.Encode(c)).Def==c.Def);});
Check("pawn policies require pawn permission",()=>{var c=Order();c.Action=ActionKind.PawnPolicy;Assert(!AuthorityPolicy.Allows(c,true,false,true)&&AuthorityPolicy.Allows(c,false,true,false));});
Check("opaque identity is stable for live object",()=>{var keys=new ObjectKeys<object>();var p=new object();var key=keys.Get(p);Assert(key.Length==32&&keys.Get(p)==key&&ReferenceEquals(keys.Resolve(key),p));});
Check("opaque identity does not alias equal native values",()=>{var keys=new ObjectKeys<string>();string a=new string('x',5),b=new string('x',5);Assert(a==b&&!ReferenceEquals(a,b)&&keys.Get(a)!=keys.Get(b));});
Check("deleted policy key cannot resolve recreated policy",()=>{var keys=new ObjectKeys<object>();var p=new object();var key=keys.Get(p);keys.Retain(Array.Empty<object>());var fresh=new object();Assert(keys.Resolve(key)==null&&keys.Get(fresh)!=key);});
Check("world reset retires all opaque policy references",()=>{var keys=new ObjectKeys<object>();var p=new object();var key=keys.Get(p);keys.Clear();Assert(keys.Resolve(key)==null&&keys.Get(p)!=key);});
Check("catalogue refresh preserves only live reference keys",()=>{var keys=new ObjectKeys<object>();var a=new object();var b=new object();var first=keys.Get(a);var second=keys.Get(b);keys.Retain(new[]{a});Assert(keys.Get(a)==first&&keys.Resolve(second)==null);});
Check("forced apparel count preserved in policy snapshot",()=>{var s=PolicyFixture();s.Pawns[0].ForcedApparel=3;Assert(PawnPolicyWire.Decode(PawnPolicyWire.Encode(s)).Pawns[0].ForcedApparel==3);});
Check("forced apparel count bounds rejected",()=>{var s=PolicyFixture();s.Pawns[0].ForcedApparel=-1;Reject(()=>PawnPolicyWire.Encode(s));s.Pawns[0].ForcedApparel=4097;Reject(()=>PawnPolicyWire.Encode(s));});
Check("release forced apparel uses pawn permission",()=>{var c=Order();c.Action=ActionKind.PawnPolicy;c.Value=(int)PawnPolicyAction.ReleaseApparel;Assert(!AuthorityPolicy.Allows(c,false,false,true)&&AuthorityPolicy.Allows(c,false,true,false));});
Check("research categories can have simultaneous active projects",()=>{var s=ResearchFixture();s.Projects[0].Active=true;s.Projects.Add(new ResearchProjectView{Def="EntityStudy",Label="Study",Category="Basic",CategoryLabel="Basic knowledge",Cost=2,Progress=0.25f,Active=true});var d=ResearchWire.Decode(ResearchWire.Encode(s));Assert(d.Projects.Count(p=>p.Active)==2&&d.Projects[1].Category=="Basic"&&d.Projects[1].Progress==0.25f);});
Check("same research category cannot have two active projects",()=>{var s=ResearchFixture();s.Projects[0].Active=true;s.Projects.Add(new ResearchProjectView{Def="Other",Label="Other",Cost=2,Active=true});Reject(()=>ResearchWire.Encode(s));});
Check("completed project cannot remain active in any category",()=>{var s=ResearchFixture();s.Current="";s.Projects[0].Available=false;s.Projects[0].Finished=true;s.Projects[0].Active=true;Reject(()=>ResearchWire.Encode(s));});
Check("bill advanced options survive full snapshot",()=>{var s=ProductionFixture();var b=s.Tables[0].Bills[0];b.Options=new BillOptionsView{PauseWhenSatisfied=true,ResumeAt=3,ProductCount=8,ProductHpMin=0.4f,IngredientHpMin=0.5f,WorkerMode=2,IncludeEquipped=true,IncludeTainted=true,LimitToAllowedStuff=true,State="Forming",FormingProgress=0.2f};b.Options.Special.Add(new SpecialFilterView{Def="AllowFresh",Label="Fresh",Allowed=true});var d=ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Bills[0].Options;Assert(d.ResumeAt==3&&d.PauseWhenSatisfied&&d.IncludeEquipped&&d.IngredientHpMin==0.5f&&d.Special[0].Allowed&&d.State=="Forming");});
Check("bill cannot refer to deleted storage token",()=>{var s=ProductionFixture();s.Tables[0].Bills[0].Options.StoreKey=new string('s',32);Reject(()=>ProductionWire.Encode(s));});
Check("bill storage and counting groups preserved independently",()=>{var s=ProductionFixture();s.Storage.Add(new StorageChoiceView{Key=new string('s',32),Label="Meals"});s.Storage.Add(new StorageChoiceView{Key=new string('c',32),Label="Count"});s.Tables[0].Bills[0].Options.StoreKey=s.Storage[0].Key;s.Tables[0].Bills[0].Options.IncludeKey=s.Storage[1].Key;var d=ProductionWire.Decode(ProductionWire.Encode(s)).Tables[0].Bills[0].Options;Assert(d.StoreKey!=d.IncludeKey&&d.StoreKey==s.Storage[0].Key);});
Check("recipe style variants retain distinct keys",()=>{var s=ProductionFixture();s.Tables[0].Recipes.Add(new ProductionRecipeView{Def="CookMealSimple",Label="Style",Style=new string('i',32)});var d=ProductionWire.Decode(ProductionWire.Encode(s));Assert(d.Tables[0].Recipes.Count==2&&d.Tables[0].Recipes[1].Style.Length==32);});
Check("bill invalid advanced ranges rejected",()=>{var o=new BillOptionsView{ProductQualityMin=5,ProductQualityMax=2};Reject(()=>BillOptionsWire.Validate(o));o=new BillOptionsView{IngredientHpMin=float.NaN};Reject(()=>BillOptionsWire.Validate(o));o=new BillOptionsView{FormingProgress=float.PositiveInfinity};Reject(()=>BillOptionsWire.Validate(o));});
Check("bill invalid worker group rejected",()=>Reject(()=>BillOptionsWire.Validate(new BillOptionsView{WorkerMode=5})));
Check("duplicate special ingredient filters rejected",()=>{var o=new BillOptionsView();var f=new SpecialFilterView{Def="Fresh",Label="Fresh"};o.Special.Add(f);o.Special.Add(f);Reject(()=>BillOptionsWire.Validate(o));});
Check("command option participates in retry identity",()=>{var c=Order();c.Action=ActionKind.Bill;c.Option=new string('s',32);var l=new CommandLedger(scope);int n=0;l.Execute(c,true,1,_=>{n++;return null;});c.Option=new string('c',32);Assert(!l.Execute(c,true,2,_=>{n++;return null;}).Accepted&&n==1);});
Check("transport RTT works while neither game polls frames", () => {
 var listener = new TcpListener(IPAddress.Loopback, 0);
 listener.Start();
 try {
  using var clientSocket = new TcpClient();
  clientSocket.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
  using var clientPeer = new Peer(clientSocket);
  using var hostPeer = new Peer(listener.AcceptTcpClient());
  Assert(SpinWait.SpinUntil(() => clientPeer.TransportRttMs > 0 && hostPeer.TransportRttMs > 0, 8000));
  while (clientPeer.Poll(out var fromHost)) Assert(fromHost.Kind == Kind.Ping && fromHost.Payload.Length == 0);
  while (hostPeer.Poll(out var fromClient)) Assert(fromClient.Kind == Kind.Ping && fromClient.Payload.Length == 0);
 } finally { listener.Stop(); }
});
Check("burst of 600 commands does not disconnect the sender",()=>{var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();using var listener=new Listener("127.0.0.1",port,"room","build");using var c=Listener.Connect("127.0.0.1",port,"room","build");Peer? host=null;Assert(SpinWait.SpinUntil(()=>listener.Poll(out host!),3000));using(host!){var payload=IntentWire.Encode(Order());for(int i=0;i<600;i++)c.Send(Kind.Command,payload);int got=0;Assert(SpinWait.SpinUntil(()=>{while(host!.Poll(out _))got++;return got==600;},10000));Assert(c.Connected&&host!.Connected);}});
Check("grouped designation targets fit one command envelope",()=>{var c=Order();c.Action=ActionKind.DesignateMany;var list=new List<BatchTarget>();for(int i=0;i<TargetList.MaxEntries;i++)list.Add(new BatchTarget{X=i%250,Z=i/250});c.Option=TargetList.Encode(list);var copy=IntentWire.Decode(IntentWire.Encode(c));Assert(TargetList.Decode(copy.Option).Count==TargetList.MaxEntries);Assert(AuthorityPolicy.Allows(copy,false,false,true)&&!AuthorityPolicy.Allows(copy,true,true,false));});
// ---- mod compatibility list (RimCoopConnector/Mod/Compat/ModCompat.xml, shown in the game's mod list) ----
const string CompatSample="<ModCompat><mod packageId=\"Author.Mod\" steamId=\"123\" status=\"NeedsWork\"><name>Mod</name><note lang=\"Russian\">Строка\n   продолжение\n\n  абзац</note><note lang=\"English\">Line</note></mod><mod packageId=\"xml.only\" status=\"Native\"/></ModCompat>";
Check("mod compatibility list parses entries, notes and paragraphs",()=>{var t=ModCompatTable.Parse(CompatSample);Assert(t.Entries.Count==2);var e=t.Find("Author.Mod",null)!;Assert(e.Status==ModCompatStatus.NeedsWork&&e.Name=="Mod"&&e.Note("Russian")=="Строка продолжение\nабзац"&&e.Note("German")=="Line");});
Check("mod compatibility lookup ignores case, duplicate suffixes and falls back to the Workshop id",()=>{var t=ModCompatTable.Parse(CompatSample);Assert(t.Find("author.mod_steam","")!=null&&t.Find("AUTHOR.MOD_copy",null)!=null&&t.Find("renamed.id","123")!.PackageId=="Author.Mod"&&t.Find("other",null)==null&&t.Find("other","0")==null);});
Check("mod compatibility list rejects unknown status, automatic status, duplicates and wrong root",()=>{Reject(()=>ModCompatTable.Parse("<ModCompat><mod packageId=\"a\" status=\"Maybe\"/></ModCompat>"));Reject(()=>ModCompatTable.Parse("<ModCompat><mod packageId=\"a\" status=\"XmlOnly\"/></ModCompat>"));Reject(()=>ModCompatTable.Parse("<ModCompat><mod packageId=\"a\" status=\"Native\"/><mod packageId=\"A\" status=\"Native\"/></ModCompat>"));Reject(()=>ModCompatTable.Parse("<Mods/>"));Reject(()=>ModCompatTable.Parse("<ModCompat><mod status=\"Native\"/></ModCompat>"));Reject(()=>ModCompatTable.Parse("not xml"));});
Check("only translation packages get automatic OK", ()=>{
 var localization = new[] { "About/About.xml", "About/Preview.png", "LoadFolders.xml", "1.6/Languages/Russian/Keyed/Text.xml",
  "Common/Languages/Russian/DefInjected/ThingDef/Labels.xml", "Languages/Russian/Strings/Names/Names.txt" };
 Assert(ModCompatRules.IsTranslationOnly(localization));
 Assert(!ModCompatRules.IsTranslationOnly(new[] { "About/About.xml" }));
 foreach (var gameplayFile in new[] { "1.6/Patches/Balance.xml", "Defs/Game.xml", "Assemblies/Mod.dll", "Textures/Things/Thing.png" })
  Assert(!ModCompatRules.IsTranslationOnly(localization.Append(gameplayFile)));
});
Check("mod compatibility list knows mods that duplicate co-op",()=>{var t=ModCompatTable.Parse("<ModCompat><mod packageId=\"A.B\" status=\"Duplicate\"><name>B</name></mod></ModCompat>");Assert(t.Find("A.B",null)!.Status==ModCompatStatus.Duplicate);});
Check("mod compatibility verdict: official, listed, no code, scanned",()=>{var listed=new ModCompatEntry{Status=ModCompatStatus.Limited};var risky=new ModScanResult();risky.Risky.Add("A.B -> UnityEngine.Random");
 Assert(ModCompatRules.Evaluate(null,true,true,risky)==ModCompatStatus.Native&&ModCompatRules.Evaluate(listed,false,true,risky)==ModCompatStatus.Limited&&ModCompatRules.Evaluate(null,false,false,null)==ModCompatStatus.XmlOnly
  &&ModCompatRules.Evaluate(null,false,true,null)==ModCompatStatus.Unchecked&&ModCompatRules.Evaluate(null,false,true,new ModScanResult())==ModCompatStatus.ScanOk&&ModCompatRules.Evaluate(null,false,true,new ModScanResult{Complete=false})==ModCompatStatus.Unchecked&&ModCompatRules.Evaluate(null,false,true,risky)==ModCompatStatus.Suspicious);
 var mp=new ModScanResult{UsesMpApi=true};mp.Fixed.Add("A.B -> System.Random");Assert(ModCompatRules.Evaluate(null,false,true,mp)==ModCompatStatus.MpApi);mp.Risky.Add("A.C -> Thread");Assert(ModCompatRules.Evaluate(null,false,true,mp)==ModCompatStatus.Suspicious);
 Assert(ModCompatRules.AutoFixed("UnityEngine.Random")&&ModCompatRules.AutoFixed("UnityEngine.Time.realtimeSinceStartup")&&ModCompatRules.AutoFixed("DateTime.Now")&&!ModCompatRules.AutoFixed("Thread")&&!ModCompatRules.AutoFixed("Task.Run")&&!ModCompatRules.AutoFixed("UnityEngine.Time.fixedTime"));
 Assert(ModCompatRules.RiskOf("UnityEngine.Random","Range")=="UnityEngine.Random"&&ModCompatRules.RiskOf("UnityEngine.Random","get_rotation")=="UnityEngine.Random.rotation"&&!ModCompatRules.AutoFixed("UnityEngine.Random.rotation"));});
Check("mod lists roundtrip and their differences are named",()=>{
 ModListInfo L(params (string id,string files,ulong ws)[] mods){var m=new ModListInfo{Game="1.6.4871",RimCoop="0.23.0"};foreach(var x in mods)m.Mods.Add(new ModEntry{Id=x.id,Name=x.id.ToUpperInvariant(),Files=x.files,Workshop=x.ws,Official=x.id.StartsWith("ludeon.")});return m;}
 var host=L(("ludeon.rimworld","",0),("brrainz.harmony","1 files A",2009463077),("stickeers.rimcoop","9 files R",0),("a.b","3 files X",11),("c.d","2 files Y",0));
 host.Settings.Add(new ModSettingsFile{Key="a.b/AMod",Hash="H1",Content="<x/>"});host.Values.Add(new KeyValuePair<string,string>("haul","on"));
 var back=ModListWire.Decode(ModListWire.Encode(host));Assert(back.Mods.Count==5&&back.Mods[3].Workshop==11&&back.Settings[0].Content==""&&back.Settings[0].Hash=="H1"&&ModListWire.DecodeSettingsFile(ModListWire.EncodeSettingsFile(host.Settings[0])!).Content=="<x/>"&&ModListWire.EncodeSettingsFile(new ModSettingsFile{Key="k",Hash="h",Content=new string((char)65,1)})!=null&&back.Values[0].Value=="on"&&back.Game=="1.6.4871");
 var same=ModListDiff.Compare(host,ModListWire.Decode(ModListWire.Encode(host)));Assert(same.Same);
 var mine=L(("ludeon.rimworld","",0),("brrainz.harmony_steam","1 files A",2009463077),("c.d","2 files Z",0),("stickeers.rimcoop","9 files Q",0),("e.f","1 files E",0));
 mine.Settings.Add(new ModSettingsFile{Key="e.f/EMod",Hash="H9"});
 var d=ModListDiff.Compare(host,mine);
 Assert(d.Missing.Count==1&&d.Missing[0].Id=="a.b"&&d.Extra.Count==1&&d.Extra[0].Id=="e.f"&&d.Different.Count==1&&d.Different[0].host.Id=="c.d"&&d.RimCoopDiffers&&d.OrderDiffers&&!d.GameDiffers);
 Assert(d.Settings.SequenceEqual(new[]{"a.b/AMod"})&&d.Values.Count==1&&!d.Same);
 mine.Game="1.6.1";Assert(ModListDiff.Compare(host,mine).GameDiffers);
 Assert(ModListDiff.Normalize(" Brrainz.Harmony_steam ")=="brrainz.harmony");
});
Check("a settings file without values counts as no file", () => {
 byte[] B(string xml) => System.Text.Encoding.UTF8.GetBytes(xml);
 Assert(SecretSettings.Digest(B("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<SettingsBlock>\r\n\t<ModSettings Class=\"PickUpAndHaul.Settings\" />\r\n</SettingsBlock>")) == null);
 Assert(SecretSettings.Digest(B("<SettingsBlock><ModSettings Class=\"A\"></ModSettings></SettingsBlock>")) == null);
 Assert(SecretSettings.Digest(B("<SettingsBlock><ModSettings Class=\"A\"><allowCorpses>True</allowCorpses></ModSettings></SettingsBlock>")) != null);
 // An emptied list is a choice of the player, not a default.
 Assert(SecretSettings.Digest(B("<SettingsBlock><ModSettings Class=\"A\"><disabled /></ModSettings></SettingsBlock>")) != null);
});

Check("sync backs up guest-only settings and the next join is accepted", () => {
 var root = Directory.CreateTempSubdirectory("rimcoop-settings-");
 try {
  const string key = "a.b/Settings";
  string path = Path.Combine(root.FullName, "Mod_ab_Settings.xml");
  File.WriteAllText(path, "<guest/>");
  var files = new[] { new KeyValuePair<string, string>(key, path) };
  var packs = new[] { new ContentPack { Id = "a.b", Root = root.FullName, Official = true } };
  string Fingerprint(IEnumerable<KeyValuePair<string, string>> settings) =>
   CompatibilityHash.Compute("", packs, root.FullName, "1.7", settingsFiles: settings);

  var host = new ModListInfo();
  host.Mods.Add(new ModEntry { Id = "a.b" });
  var guest = ModListWire.Decode(ModListWire.Encode(host));
  guest.Settings.Add(new ModSettingsFile { Key = key, Hash = "123456789012" });
  Assert(ModListDiff.Compare(host, guest).Settings.SequenceEqual(new[] { key }));

  var reserve = new TcpListener(IPAddress.Loopback, 0);
  reserve.Start();
  int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
  reserve.Stop();
  using var listener = new Listener("127.0.0.1", port, "room", Fingerprint(Array.Empty<KeyValuePair<string, string>>())) {
   ModList = ModListWire.Encode(host)
  };
  try {
   using var refused = Listener.Connect("127.0.0.1", port, "room", Fingerprint(files));
   Assert(false);
  } catch (JoinRefusedException e) {
   Assert(e.Code == Wire.RefuseMods);
   host = ModListWire.Decode(e.Extra);
  }

  var unavailable = new ModSettingsFile { Key = key, Hash = "123456789012" };
  Assert(!ModSettingsSync.CanApply(unavailable));
  Assert(ModSettingsSync.Apply(path, unavailable) == null && File.ReadAllText(path) == "<guest/>");

  var hostFile = host.Settings.SingleOrDefault(settings => settings.Key == key);
  Assert(ModSettingsSync.CanApply(hostFile));
  string? backup = ModSettingsSync.Apply(path, hostFile);
  Assert(!File.Exists(path) && backup != null && File.ReadAllText(backup) == "<guest/>");
  Assert(ModSettingsSync.Apply(path, hostFile) == null);
  using var joined = Listener.Connect("127.0.0.1", port, "room", Fingerprint(files));
  Assert(joined.Connected);
 } finally {
  root.Delete(recursive: true);
 }
});
Check("taking the host's settings keeps a backup of the player's file", () => {
 var root = Directory.CreateTempSubdirectory("rimcoop-settings-");
 try {
  string path = Path.Combine(root.FullName, "Mod_ab_Settings.xml");
  File.WriteAllText(path, "<guest/>");
  var bytes = Encoding.UTF8.GetBytes("<host/>");
  var host = new ModSettingsFile { Key = "a.b/Settings", Hash = SecretSettings.Digest(bytes)!.Substring(0, 12), Content = Convert.ToBase64String(bytes) };
  string? backup = ModSettingsSync.Apply(path, host);
  Assert(File.ReadAllText(path) == "<host/>" && backup != null && File.ReadAllText(backup) == "<guest/>");
  File.Delete(path);
  Assert(ModSettingsSync.Apply(path, host) == null && File.ReadAllText(path) == "<host/>");
 } finally {
  root.Delete(recursive: true);
 }
});
Check("word lists of a translation change the fingerprint, documentation does not", () => {
 var root = Directory.CreateTempSubdirectory("rimcoop-words-");
 try {
  void Put(string relative, string text) {
   var path = Path.Combine(root.FullName, relative);
   Directory.CreateDirectory(Path.GetDirectoryName(path)!);
   File.WriteAllText(path, text);
  }
  string Print() => CompatibilityHash.Compute("", new[] { new ContentPack { Id = "a.b", Root = root.FullName } }, root.FullName, "1.7");
  Put("About/About.xml", "<ModMetaData/>");
  string empty = Print();
  Put("readme.txt", "docs");
  Put("Languages/notes.txt", "docs");
  Assert(Print() == empty);
  foreach (var list in new[] { "Languages/English/Strings/Names/First.txt", "1.7/Languages/Russian/Strings/Words.txt" }) {
   string before = Print();
   Put(list, "one\ntwo");
   string added = Print();
   Assert(added != before);
   Put(list, "one\r\ntwo");
   Assert(Print() == added);
   Put(list, "one\nthree");
   Assert(Print() != added);
  }
 } finally {
  root.Delete(recursive: true);
 }
});
Check("players with the same name get different names", () => {
 Assert(RosterWire.UniqueName("Ann", new[] { "Bob" }) == "Ann");
 Assert(RosterWire.UniqueName("Ann", new[] { "ann" }) == "Ann (2)");
 Assert(RosterWire.UniqueName("Ann", new[] { "Ann", "Ann (2)" }) == "Ann (3)");
 Assert(RosterWire.UniqueName("", new[] { "" }) == "");
 var longName = new string('x', RosterWire.MaxName);
 var other = RosterWire.UniqueName(longName, new[] { longName });
 Assert(other != longName && other.Length == RosterWire.MaxName);
});
Check("a full or stopped host says so, after checking the code", () => {
 var reserve = new TcpListener(IPAddress.Loopback, 0);
 reserve.Start();
 int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
 reserve.Stop();
 using var listener = new Listener("127.0.0.1", port, "room", "build");
 string Try(string code) {
  try { Listener.Connect("127.0.0.1", port, code, "build").Dispose(); return ""; }
  catch (JoinRefusedException e) { return e.Code; }
 }
 foreach (var reason in new[] { Wire.RefuseFull, Wire.RefuseStopped }) {
  listener.Unavailable = reason;
  Assert(Try("room") == reason && Try("wrong") == Wire.RefuseCode);
 }
 listener.Unavailable = "";
 Assert(Try("room") == "");
});
Check("the size of a command's text is counted in bytes", () => {
 var command = new Intent { Scope = new string('s', 32), Id = 1, Action = ActionKind.Edit, Option = new string('ж', Wire.MaxTextBytes / 2) };
 Assert(IntentWire.Fits(command) && IntentWire.Decode(IntentWire.Encode(command)).Option == command.Option);
 command.Option += "ж";
 Assert(!IntentWire.Fits(command));
 Reject(() => IntentWire.Encode(command));
});
Check("a pawn draft travels and only its changes are read", () => {
 var patch = new PawnPatch { PawnId = 7, Label = "Иван", Before = "a*Kind*x|1:y|2*", After = "a*Kind*x|1:y|3:z|1*" };
 var copy = PawnPatch.Decode(patch.Encode());
 Assert(copy.PawnId == 7 && copy.Label == "Иван" && copy.Before == patch.Before && copy.After == patch.After);
 Assert(PawnPatch.Changed(patch.Before, patch.After).SequenceEqual(new[] { 2 }));
 Assert(PawnPatch.Changed("a*b", "a*b").Count == 0 && PawnPatch.Changed("a", "a*b").SequenceEqual(new[] { 1 }));
 var d = PawnPatch.Diff("x|1:y|2:q|1", "x|1:y|3:z|1", f => f[0]);
 Assert(d.Removed.SequenceEqual(new[] { "q|1" }) && d.Added.SequenceEqual(new[] { "z|1" }) && d.Altered.Count == 1 && d.Altered[0] == ("y|2", "y|3"));
 var twice = PawnPatch.Diff("s|1:s|1", "s|1", f => f[0]);
 Assert(twice.Removed.SequenceEqual(new[] { "s|1" }) && twice.Added.Count == 0 && twice.Altered.Count == 0);
 patch.After = new string('ж', PawnPatch.MaxTextBytes);
 Reject(() => patch.Encode());
});
Check("draft operations are cut to the size of a command and read back", () => {
 var ops = Enumerable.Range(0, 400).Select(i => new[] { "item+", "Thing" + i, new string('ж', 20), "" }).ToList();
 var pieces = DraftOps.Pieces(ops);
 Assert(pieces.Count > 1 && pieces.All(p => Wire.TextBytes(p) <= DraftOps.PieceBytes));
 var back = pieces.SelectMany(DraftOps.Read).ToList();
 Assert(back.Count == ops.Count && back.Zip(ops, (a, b) => a.SequenceEqual(b)).All(x => x));
 Assert(DraftOps.Read(DraftOps.Pieces(new[] { new[] { "name1", "a\tb\nc" } })[0])[0].SequenceEqual(new[] { "name1", "a b c" }));
 Assert(DraftOps.Digest("a") == DraftOps.Digest("a") && DraftOps.Digest("a") != DraftOps.Digest("b"));
 Assert(!AuthorityPolicy.Allows(new Intent { Action = ActionKind.PawnDraft }, true, true, true));
});
Check("a command cannot name library types with side effects", () => {
 foreach (var type in new[] { typeof(int), typeof(string), typeof(int?), typeof(List<string>), typeof(Dictionary<int, (string, bool)>), typeof(Intent[]) })
  Assert(CommandTypes.MayBeNamed(type));
 foreach (var type in new[] { typeof(FileStream), typeof(System.Diagnostics.Process), typeof(List<FileInfo>), typeof(FileInfo[]), typeof(object) })
  Assert(!CommandTypes.MayBeNamed(type));
});
Check("refusals name their reason and carry the host's mod list",()=>{
 var r=Wire.ReadRefusal(Wire.Refusal(Wire.RefuseMods,"",new byte[]{1,2,3}));Assert(r.Code==Wire.RefuseMods&&r.Extra.Length==3);
 var old=Wire.ReadRefusal(Wire.Payload(w=>Wire.Text(w,"Wrong room code")));Assert(old.Code==""&&old.Detail=="Wrong room code");
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 var mods=new ModListInfo{Game="g"};mods.Mods.Add(new ModEntry{Id="x.y",Files="1 files A"});
 using var listener=new Listener("127.0.0.1",port,"room","build"){ModList=ModListWire.Encode(mods),RimCoopVersion="0.23.0"};
 JoinRefusedException? Try(string code,string build){try{using var c=Listener.Connect("127.0.0.1",port,code,build);return null;}catch(JoinRefusedException e){return e;}}
 var wrongCode=Try("other","build");Assert(wrongCode!=null&&wrongCode.Code==Wire.RefuseCode&&wrongCode.Extra.Length==0);
 var wrongMods=Try("room","other");Assert(wrongMods!=null&&wrongMods.Code==Wire.RefuseMods&&ModListWire.Decode(wrongMods.Extra).Mods[0].Id=="x.y");
 // A guest with another protocol: its hello cannot be read, the answer says which version the host runs.
 using(var raw=new TcpClient()){raw.Connect(IPAddress.Loopback,port);var s=raw.GetStream();
  var body=Wire.Payload(w=>{w.Write(0x52434F50);w.Write(Wire.Version+1);w.Write((byte)Kind.Hello);w.Write(1L);w.Write(Wire.Hello("room","build"));});
  using(var bw=new BinaryWriter(s,System.Text.Encoding.UTF8,true)){bw.Write(body.Length);bw.Write(body);bw.Flush();}
  var reply=Wire.Read(s);Assert(reply.Kind==Kind.Error);var pr=Wire.ReadRefusal(reply.Payload);Assert(pr.Code==Wire.RefuseProtocol&&pr.Detail==Wire.Version+"|0.23.0|"+(Wire.Version+1));}
 // Frames of another protocol are not read, except a refusal.
 var foreign=Wire.Payload(w=>{w.Write(0x52434F50);w.Write(Wire.Version+5);w.Write((byte)Kind.Command);w.Write(1L);});
 bool mismatch=false;try{Wire.Read(new MemoryStream(Wire.Payload(w=>{w.Write(foreign.Length);w.Write(foreign);})));}catch(ProtocolMismatchException e){mismatch=e.Remote==Wire.Version+5;}Assert(mismatch);
 Assert(SpinWait.SpinUntil(()=>listener.Refused.Count>=3,2000));
});
Check("a connection by address is encrypted and an altered record ends it",()=>{
 var server=new TcpListener(IPAddress.Loopback,0);server.Start();
 using var guest=new TcpClient();guest.Connect(IPAddress.Loopback,((IPEndPoint)server.LocalEndpoint).Port);
 using var host=server.AcceptTcpClient();server.Stop();
 var wire=new MemoryStream();
 var accept=System.Threading.Tasks.Task.Run(()=>SecureStream.Accept(host.GetStream(),out _)!);
 var tap=new TapStream(guest.GetStream(),wire);
 var toHost=SecureStream.Connect(tap)!;var atHost=accept.Result;
 var secret=Encoding.UTF8.GetBytes("room-code-123456-SECRET");
 var big=new byte[200000];new Random(1).NextBytes(big);
 var send=System.Threading.Tasks.Task.Run(()=>{Wire.Write(toHost,new Frame{Kind=Kind.Command,Sequence=1,Payload=secret});Wire.Write(toHost,new Frame{Kind=Kind.Command,Sequence=2,Payload=big});});
 Assert(Wire.Read(atHost).Payload.SequenceEqual(secret));Assert(Wire.Read(atHost).Payload.SequenceEqual(big));send.Wait();
 Assert(Encoding.Latin1.GetString(wire.ToArray()).IndexOf("SECRET",StringComparison.Ordinal)<0);
 tap.Corrupt=true;Wire.Write(toHost,new Frame{Kind=Kind.Command,Sequence=3,Payload=secret});
 Reject(()=>Wire.Read(atHost));
});
Check("a host of this version answers an unencrypted older guest with its version",()=>{
 var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
 using var listener=new Listener("127.0.0.1",port,"room","build");
 // Even with the right version a plain hello is not let in.
 using var raw=new TcpClient();raw.Connect(IPAddress.Loopback,port);var s=raw.GetStream();
 Wire.Write(s,new Frame{Kind=Kind.Hello,Sequence=1,Payload=Wire.Hello("room","build")});
 var reply=Wire.Read(s);Assert(reply.Kind==Kind.Error&&Wire.ReadRefusal(reply.Payload).Code==Wire.RefuseHandshake);
 Assert(!listener.Poll(out _));
});
Check("lobby busy state and overlay fields roundtrip and are bounded",()=>{var st=new LobbyState{Players=2,Busy="load|Колония 1"};st.OverlayFields.Add(new LobbyUiField{Name="studyEfficiencyFactor",Type="System.Single",Value="2"});var rt=LobbyWire.Decode(LobbyWire.Encode(st));st.Saves="Колония\t01.01.2026";st.Marks="Хост\t0\t1234";st.Peek="menu\nОчень сложно";rt=LobbyWire.Decode(LobbyWire.Encode(st));Assert(rt.Busy=="load|Колония 1"&&rt.OverlayFields.Count==1&&rt.OverlayFields[0].Value=="2"&&rt.Saves==st.Saves&&rt.Marks==st.Marks&&rt.Peek==st.Peek);Assert(LobbyWire.Decode(LobbyWire.Encode(new LobbyState{Players=1})).Busy=="");bool bad=false;try{LobbyWire.Decode(LobbyWire.Encode(new LobbyState{Players=1,Busy=new string('x',301)}));}catch(InvalidDataException){bad=true;}Assert(bad);});
Check("lobby setup state and setup pieces roundtrip and are bounded",()=>{var st=new LobbyState{Players=2,Overlay="RimWorld.Dialog_AdvancedGameConfig",SelectedTile=1234,WorldSignature="abc",FactionIds="PlayerColony:10;Pirate:11"};st.InitFields.Add(new LobbyUiField{Name="mapSize",Type="System.Int32",Value="250"});var d=LobbyWire.Decode(LobbyWire.Encode(st));Assert(d.Overlay==st.Overlay&&d.SelectedTile==1234&&d.WorldSignature=="abc"&&d.FactionIds==st.FactionIds&&d.InitFields.Count==1&&d.InitFields[0].Value=="250");
 var b=LobbyBlobWire.Decode(LobbyBlobWire.Encode(new LobbyBlob{Key="pawns",Hash="h1",Data=new byte[]{9,8,7}}));Assert(b.Key=="pawns"&&b.Hash=="h1"&&b.Data.Length==3);
 bool bad=false;try{LobbyBlobWire.Encode(new LobbyBlob{Key="x",Data=new byte[LobbyBlobWire.MaxData+1]});}catch(InvalidDataException){bad=true;}Assert(bad);
 bad=false;try{LobbyBlobWire.Decode(LobbyBlobWire.Encode(new LobbyBlob{Key="",Data=new byte[1]}));}catch(InvalidDataException){bad=true;}Assert(bad);
 bad=false;try{var x=new LobbyState{Players=1,SelectedTile=-5};LobbyWire.Decode(LobbyWire.Encode(x));}catch(InvalidDataException){bad=true;}Assert(bad);
 Assert((byte)Kind.LobbyBlob==61);});
Check("lobby screen frames, acknowledgements and pointers roundtrip and are bounded",()=>{var f=new LobbyScreen{Message=3,Width=1280,Height=720,CursorX=0.5f,CursorY=0.25f,Jpeg=new byte[]{1,2,3}};var d=LobbyScreenWire.Decode(LobbyScreenWire.Encode(f));Assert(d.Message==3&&d.Width==1280&&d.Height==720&&d.CursorX==0.5f&&d.CursorY==0.25f&&d.Jpeg.Length==3);
 var cur=LobbyScreenWire.Decode(LobbyScreenWire.Encode(new LobbyScreen{Message=1}));Assert(cur.Jpeg.Length==0&&cur.CursorX==-1f);
 Assert(LobbyScreenWire.Ack(LobbyScreenWire.Ack(7))==7);LobbyScreenWire.Point(LobbyScreenWire.Point(0.1f,0.9f),out float px,out float py);Assert(px==0.1f&&py==0.9f);
 bool bad=false;try{LobbyScreenWire.Point(LobbyScreenWire.Point(1.5f,0f),out _,out _);}catch(InvalidDataException){bad=true;}Assert(bad);
 bad=false;try{LobbyScreenWire.Decode(LobbyScreenWire.Encode(new LobbyScreen{Message=0}));}catch(InvalidDataException){bad=true;}Assert(bad);
 bad=false;try{LobbyScreenWire.Encode(new LobbyScreen{Message=1,Jpeg=new byte[LobbyScreenWire.MaxImage+1]});}catch(InvalidDataException){bad=true;}Assert(bad);
 Assert(Enum.IsDefined(typeof(Kind),(byte)43)&&Kind.LobbyScreen==(Kind)43&&(byte)Kind.LobbyScreenAck==59&&(byte)Kind.LobbyPoint==60);});
Check("mod scan finds player-local state and knows interface code by name",()=>{
 Assert(ModCompatRules.LocalStateOf("Verse.Find","get_CurrentMap")=="Find.CurrentMap"&&ModCompatRules.LocalStateOf("Verse.Find","get_Selector")=="Find.Selector"
  &&ModCompatRules.LocalStateOf("Verse.Find","get_Maps")==null&&ModCompatRules.LocalStateOf("Verse.Find","get_TickManager")==null
  &&ModCompatRules.LocalStateOf("Verse.Prefs","get_DevMode")==null&&ModCompatRules.LocalStateOf("Verse.Prefs","get_PauseOnLoad")=="Prefs.PauseOnLoad"
  &&ModCompatRules.LocalStateOf("UnityEngine.Time","get_frameCount")=="UnityEngine.Time.frameCount"&&ModCompatRules.LocalStateOf("UnityEngine.Event","get_current")=="Event.current"
  &&ModCompatRules.LocalStateOf("System.IO.File","ReadAllText")=="File system"&&ModCompatRules.LocalStateOf("System.IO.File","WriteAllText")==null
  &&ModCompatRules.LocalStateOf("Verse.LongEventHandler","QueueLongEvent")=="LongEventHandler.QueueLongEvent"&&ModCompatRules.LocalStateOf("Verse.Rand","Range")==null);
 Assert(ModCompatRules.IsInterfaceName("DrawAt")&&ModCompatRules.IsInterfaceName("CompGetGizmosExtra")&&ModCompatRules.IsInterfaceName("GetInspectString")&&ModCompatRules.IsInterfaceName("MapComponentUpdate")
  &&!ModCompatRules.IsInterfaceName("CompTick")&&!ModCompatRules.IsInterfaceName("TryExecuteWorker")&&!ModCompatRules.IsInterfaceName("MakeNewToils")&&!ModCompatRules.IsInterfaceName("TryGiveJob"));
 Assert(ModCompatRules.IsActionLambda("<CompGetGizmosExtra>b__3_0")&&ModCompatRules.IsActionLambda("<GetFloatMenuOptions>b__0")&&!ModCompatRules.IsActionLambda("<CompTick>b__1")&&!ModCompatRules.IsActionLambda("MoveNext")&&!ModCompatRules.IsActionLambda("<DrawFloatMenu>b__0"));
 Assert(ModCompatRules.LocalStateOf("Verse.Find","get_WindowStack")==null&&ModCompatRules.LocalStateOf("Verse.Find","get_CameraDriver")==null&&ModCompatRules.LocalStateOf("Verse.LongEventHandler","ExecuteWhenFinished")==null
  &&ModCompatRules.SetDuringReplay("Find.CurrentMap")&&ModCompatRules.SetDuringReplay("Find.Selector")&&!ModCompatRules.SetDuringReplay("Prefs.PauseOnLoad")&&ModCompatRules.IsInterfaceName("FinalizeInit"));});
Check("mod scan flags randomness outside Rand, wall-clock time and threads only",()=>{Assert(ModCompatRules.RiskOf("UnityEngine.Random","Range")=="UnityEngine.Random"&&ModCompatRules.RiskOf("System.Random",".ctor")=="System.Random"&&ModCompatRules.RiskOf("System.Random","NextDouble")=="System.Random"
 &&ModCompatRules.RiskOf("UnityEngine.Time","get_realtimeSinceStartup")=="UnityEngine.Time.realtimeSinceStartup"&&ModCompatRules.RiskOf("System.DateTime","get_Now")=="DateTime.Now"&&ModCompatRules.RiskOf("System.Threading.Tasks.Task","Run")=="Task.Run"
 &&ModCompatRules.RiskOf("Verse.Rand","Range")==null&&ModCompatRules.RiskOf("UnityEngine.Time","get_frameCount")==null&&ModCompatRules.RiskOf("System.Random","Equals")==null&&ModCompatRules.RiskOf("System.DateTime","get_Ticks")==null);});
string RepoFile(string relative){var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir!=null){var path=Path.Combine(dir.FullName,relative);if(File.Exists(path))return path;dir=dir.Parent;}throw new FileNotFoundException(relative);}
Check("shipped mod compatibility list is valid and has Russian and English notes for every mod",()=>{var t=ModCompatTable.Parse(File.ReadAllText(RepoFile("RimCoopConnector/Mod/Compat/ModCompat.xml")));Assert(t.Entries.Count>=30);foreach(var e in t.Entries)Assert(e.Name.Length>0&&e.Notes.ContainsKey("Russian")&&e.Notes.ContainsKey("English")&&e.SteamId.All(char.IsDigit));});
Check("minimap view stays on the map and maps points both ways",()=>{var whole=MiniMapView.At(250,200,0,10,10);Assert(whole.X==0&&whole.Z==0&&whole.Width==250&&whole.Height==200);var corner=MiniMapView.At(250,200,1,249,199);Assert(corner.X==125&&corner.Z==100&&corner.Width==125);var (u,v)=corner.ToPicture(125,200);Assert(u==0&&v==0);var (x,z)=corner.ToMap(0.5f,0.5f);Assert(x==187.5f&&z==150);var (ex,ez)=corner.ToMap(5,-5);Assert(ex<250&&ez<200);Assert(MiniMapView.At(250,250,99,0,0).Width==250f/6);Assert(MiniMapView.Zoomed(250,250,2.5f,125,125).Width==100&&MiniMapView.Zoomed(250,250,0.5f,0,0).Width==250);});
Check("RimCoop Connector has RimCoop's version and its texts in both languages",()=>{
 string Version(string about)=>System.Xml.Linq.XDocument.Load(RepoFile(about)).Root!.Element("modVersion")!.Value.Trim();
 var core=Version("Mod/About/About.xml");var connector=Version("RimCoopConnector/Mod/About/About.xml");
 if(core!=connector)throw new Exception("RimCoopConnector/Mod/About/About.xml has version "+connector+", Mod/About/About.xml has "+core+": raise both together");
 var keys=new[]{"Russian","English"}.Select(l=>System.Xml.Linq.XDocument.Load(RepoFile("RimCoopConnector/Mod/Languages/"+l+"/Keyed/Connector.xml")).Root!.Elements().Select(x=>x.Name.LocalName).ToHashSet()).ToArray();
 Assert(keys[0].SetEquals(keys[1])&&keys[0].Contains("RimCoop.Connector.NoRimCoop")&&keys[0].Contains("RimCoop.Connector.Version")&&keys[0].Contains("RimCoop.Connector.Order"));});
Check("mod compatibility texts exist in both languages",()=>{var keys=new[]{"Russian","English"}.Select(l=>System.Xml.Linq.XDocument.Load(RepoFile("RimCoopConnector/Mod/Languages/"+l+"/Keyed/RimCoopMods.xml")).Root!.Elements().Select(x=>x.Name.LocalName).Where(n=>n.StartsWith("RimCoop.ModCompat.")).ToHashSet()).ToArray();Assert(keys[0].SetEquals(keys[1]));
 foreach(ModCompatStatus s in Enum.GetValues(typeof(ModCompatStatus)))Assert(keys[0].Contains("RimCoop.ModCompat.Tag."+s)&&keys[0].Contains("RimCoop.ModCompat.Status."+s));});
Check("settings values without a file of their own change the compatibility fingerprint, independent of order",()=>{
 string H(params (string k,string v)[] values)=>CompatibilityHash.Compute("",new ContentPack[0],"/nonexistent","1.6.0",null,new KeyValuePair<string,string>[0],values.Select(e=>new KeyValuePair<string,string>(e.k,e.v)));
 var a=H(("UnlimitedHugs.AllowTool/HugsLib","partyhunt=true"),("x/y","1"));var b=H(("x/y","1"),("UnlimitedHugs.AllowTool/HugsLib","partyhunt=true"));var c=H(("UnlimitedHugs.AllowTool/HugsLib","partyhunt=false"),("x/y","1"));
 Assert(a==b&&a!=c&&H()!=a);var report=new List<string>();CompatibilityHash.Compute("",new ContentPack[0],"/nonexistent","1.6.0",report,new KeyValuePair<string,string>[0],new[]{new KeyValuePair<string,string>("m/HugsLib","k=v")});Assert(report.Any(l=>l.StartsWith("settings m/HugsLib ")&&l.EndsWith("(k=v)")));});
Check("shared math agrees with the system math, is exact on whole powers and gives the recorded bits",()=>{
 void Near(string what,double mine,double system){
  if(double.IsNaN(system)){if(!double.IsNaN(mine))throw new Exception(what+": "+mine+" instead of NaN");return;}
  if(double.IsInfinity(system)||system==0){if(mine!=system&&Math.Abs(mine-system)>1e-12)throw new Exception(what+": "+mine+" instead of "+system);return;}
  if(!(Math.Abs(mine-system)<=Math.Max(Math.Abs(system)*1e-11,1e-12)))throw new Exception(what+": "+mine+" instead of "+system);
 }
 var random=new Random(12345);ulong hash=14695981039346656037UL;
 void Mix(double v){unchecked{hash=(hash^(ulong)BitConverter.DoubleToInt64Bits(v))*1099511628211UL;}}
 for(int i=0;i<200000;i++){
  double x=(random.NextDouble()-0.5)*(i%4==0?2e5:i%4==1?2:i%4==2?40:1e-3),y=(random.NextDouble()-0.5)*12,positive=Math.Abs(x)+1e-9,unit=Math.IEEERemainder(x,2);
  var pairs=new (string,double,double)[]{
   ("sin "+x,DeterministicMath.Sin(x),Math.Sin(x)),("cos "+x,DeterministicMath.Cos(x),Math.Cos(x)),("tan "+x,DeterministicMath.Tan(x),Math.Tan(x)),
   ("atan "+x,DeterministicMath.Atan(x),Math.Atan(x)),("atan2 "+y+" "+x,DeterministicMath.Atan2(y,x),Math.Atan2(y,x)),
   ("asin "+unit,DeterministicMath.Asin(unit),Math.Asin(unit)),("acos "+unit,DeterministicMath.Acos(unit),Math.Acos(unit)),
   ("log "+positive,DeterministicMath.Log(positive),Math.Log(positive)),("log10 "+positive,DeterministicMath.Log10(positive),Math.Log10(positive)),
   ("exp "+y*50,DeterministicMath.Exp(y*50),Math.Exp(y*50)),("pow "+positive+" "+y,DeterministicMath.Pow(positive,y),Math.Pow(positive,y)),
   ("cbrt "+x,DeterministicMath.Cbrt(x),Math.Cbrt(x))};
  foreach(var (what,mine,system) in pairs){Near(what,mine,system);Mix(mine);}
 }
 foreach(var x in new[]{-8.0,-2,-1,-0.5,-0.0,0,0.5,1,2,3,10,1e300,double.PositiveInfinity,double.NegativeInfinity,double.NaN})
  foreach(var y in new[]{-3.0,-2,-0.5,0,0.5,1,2,3,200,double.PositiveInfinity,double.NegativeInfinity,double.NaN}){
   Near("pow "+x+" "+y,DeterministicMath.Pow(x,y),Math.Pow(x,y));Near("atan2 "+x+" "+y,DeterministicMath.Atan2(x,y),Math.Atan2(x,y));
  }
 Assert(DeterministicMath.Pow(2,10)==1024&&DeterministicMath.Pow(3,4)==81&&DeterministicMath.Pow(10,-2)==0.01&&DeterministicMath.Log2(8)==3&&DeterministicMath.Cbrt(27)==3&&DeterministicMath.Exp(0)==1&&DeterministicMath.Log(1)==0);
 Console.WriteLine("shared math fingerprint "+hash.ToString("X16"));
 if(hash!=SharedMathFingerprint)throw new Exception("Shared math gives other bits than recorded: "+hash.ToString("X16"));
});
Check("Linux battery is read from sysfs and device batteries are skipped",()=>{
 var root=Directory.CreateTempSubdirectory("rimcoop-power").FullName;
 try{
  void Supply(string name,string type,string? capacity,string? scope=null){var d=Directory.CreateDirectory(Path.Combine(root,name)).FullName;File.WriteAllText(Path.Combine(d,"type"),type+"\n");if(capacity!=null)File.WriteAllText(Path.Combine(d,"capacity"),capacity+"\n");if(scope!=null)File.WriteAllText(Path.Combine(d,"scope"),scope+"\n");}
  Assert(LinuxBattery.ReadPercent(Path.Combine(root,"missing"))==-1);
  Supply("ACAD","Mains",null);Supply("AAA_gamepad","Battery","12","Device");
  Assert(LinuxBattery.ReadPercent(root)==-1);
  Supply("BAT1","Battery","73");Assert(LinuxBattery.ReadPercent(root)==73);
  Supply("BAT1","Battery","101");Assert(LinuxBattery.ReadPercent(root)==100);
 }finally{Directory.Delete(root,true);}
});
Check("a failed shared step is repaired a few times, then the session stops",()=>{
 var budget=new StepFailureBudget();
 for(int i=0;i<StepFailureBudget.Max;i++)if(!budget.Take(10+i))throw new Exception("repair refused too early");
 if(budget.Take(20))throw new Exception("repairs never stop");
 if(!budget.Take(10+StepFailureBudget.WindowSeconds))throw new Exception("old failures are never forgotten");
 budget.Clear();
 if(!budget.Take(0))throw new Exception("a new session starts with old failures");
});
Check("battery state is read from pmset, Windows and sysfs",()=>{
 PowerReading Mac(string source,string line)=>PowerReading.FromPmset("Now drawing from '"+source+"'\n -InternalBattery-0 (id=1)\t"+line+" present: true\n");
 var r=Mac("Battery Power","55%; discharging; 3:20 remaining");Assert(r.Percent==55&&r.Source==PowerSource.Battery&&r.Minutes==200);
 r=Mac("AC Power","47%; charging; 1:12 remaining");Assert(r.Source==PowerSource.Charging&&r.Minutes==72);
 r=Mac("AC Power","100%; charged; 0:00 remaining");Assert(r.Percent==100&&r.Source==PowerSource.Full&&r.Minutes==-1);
 r=Mac("AC Power","80%; AC attached; not charging");Assert(r.Source==PowerSource.Plugged);
 r=Mac("Battery Power","90%; discharging; (no estimate)");Assert(r.Source==PowerSource.Battery&&r.Minutes==-1);
 Assert(PowerReading.FromPmset("Now drawing from 'AC Power'\n").Percent==-1);
 r=PowerReading.FromWindows(0,0,40,5400);Assert(r.Percent==40&&r.Source==PowerSource.Battery&&r.Minutes==90);
 r=PowerReading.FromWindows(1,8,40,uint.MaxValue);Assert(r.Source==PowerSource.Charging&&r.Minutes==-1);
 Assert(PowerReading.FromWindows(1,128,255,uint.MaxValue).Percent==-1);
 Assert(PowerReading.FromWindows(0,0,255,uint.MaxValue).Percent==-1);
 var root=Directory.CreateTempSubdirectory("rimcoop-power-state").FullName;
 try{
  var d=Directory.CreateDirectory(Path.Combine(root,"BAT1")).FullName;
  void Value(string name,string value)=>File.WriteAllText(Path.Combine(d,name),value+"\n");
  Value("type","Battery");Value("capacity","50");Value("status","Discharging");Value("charge_now","3000000");Value("charge_full","6000000");Value("current_now","1500000");
  r=LinuxBattery.Read(root);Assert(r.Source==PowerSource.Battery&&r.Minutes==120);
  Value("status","Charging");Value("current_now","3000000");r=LinuxBattery.Read(root);Assert(r.Source==PowerSource.Charging&&r.Minutes==60);
  Value("status","Full");Assert(LinuxBattery.Read(root).Minutes==-1);
 }finally{Directory.Delete(root,true);}
});
Console.WriteLine($"{passed} checks passed");
sealed class Fragmented(byte[] data):MemoryStream(data){public override int Read(byte[] buffer,int offset,int count)=>base.Read(buffer,offset,Math.Min(1,count));}

// Records what goes over the wire and can damage it.
sealed class TapStream : Stream {
 readonly Stream inner; readonly MemoryStream copy; public bool Corrupt;
 public TapStream(Stream inner,MemoryStream copy){this.inner=inner;this.copy=copy;}
 public override int Read(byte[] b,int o,int c)=>inner.Read(b,o,c);
 public override void Write(byte[] b,int o,int c){var d=b.Skip(o).Take(c).ToArray();if(Corrupt&&d.Length>40)d[30]^=1;copy.Write(d,0,d.Length);inner.Write(d,0,d.Length);}
 public override void Flush()=>inner.Flush();
 public override bool CanRead=>true; public override bool CanWrite=>true; public override bool CanSeek=>false;
 public override long Length=>throw new NotSupportedException();
 public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
 public override long Seek(long o,SeekOrigin w)=>throw new NotSupportedException();
 public override void SetLength(long v)=>throw new NotSupportedException();
}

// Keeps what is written; reading waits until the connection is closed.
sealed class SinkStream : Stream {
 readonly MemoryStream written=new MemoryStream();readonly ManualResetEventSlim closed=new ManualResetEventSlim();
 public byte[] Written{get{lock(written)return written.ToArray();}}
 public void Unblock()=>closed.Set();
 public override int Read(byte[] buffer,int offset,int count){closed.Wait();return 0;}
 public override void Write(byte[] buffer,int offset,int count){lock(written)written.Write(buffer,offset,count);}
 public override void Flush(){}
 public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;
 public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
 public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long value)=>throw new NotSupportedException();
}
sealed class FeedStream : Stream {
 readonly byte[] data;int at;readonly ManualResetEventSlim closed=new ManualResetEventSlim();
 public FeedStream(byte[] data){this.data=data;}
 public override int Read(byte[] buffer,int offset,int count){if(at>=data.Length){closed.Wait();return 0;}int n=Math.Min(count,data.Length-at);Buffer.BlockCopy(data,at,buffer,offset,n);at+=n;return n;}
 public override void Write(byte[] buffer,int offset,int count){}
 public override void Flush(){}
 protected override void Dispose(bool disposing){closed.Set();base.Dispose(disposing);}
 public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;
 public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
 public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long value)=>throw new NotSupportedException();
}
