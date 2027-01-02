using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RimCoop.Core {
public enum Kind : byte { Hello=1, Welcome=2, Snapshot=3, Speed=4, Result=5, Error=6, Ping=7, MapBegin=8, MapCells=9, MapEntities=10, MapEnd=11, Command=12, CommandResult=13, DeltaBegin=14, DeltaCells=15, DeltaEntities=16, DeltaRemoves=17, DeltaEnd=18, MapAck=19, MapRequest=20, BuildMenu=21, MapZones=22, DeltaZones=23, ZoneMenu=24, WorldState=25, WorkState=26, ResearchState=27,ProductionState=28,AreaState=29,PawnPolicyState=30,PawnCareState=31,PolicyEditorState=32,BuildingState=33,ColonyInfo=34,ObjectInfo=35,VisualState=36,VisualAsset=37,VisualRequest=38,PlanetState=39,NativePanel=40,LobbyState=41,LobbyChat=42,LobbyScreen=43,GameStateBegin=44,GameStateChunk=45,GameStateEnd=46,Step=47,StepReady=48,RandSync=49,Desync=50,LockState=51,FilthSync=52,PatherSync=53,ResyncRequest=54, Profile=55, Roster=56, Cursor=57, Cursors=58, LobbyScreenAck=59, LobbyPoint=60, LobbyBlob=61, LobbyStatus=62, Pending=63, GravshipReceipt=64, Kick=65, ModSettings=66, StepProgress=67, CheckpointAccepted=68, EditPatch=69, EditAnswer=70, EditCheck=71, Repair=72 }
/// <summary>The other side runs another RimCoop protocol: its frames cannot be read, except the handshake refusal.</summary>
public sealed class ProtocolMismatchException : IOException { public readonly int Remote; public ProtocolMismatchException(int remote) : base("Protocol mismatch") { Remote = remote; } }
/// <summary>The host refused the join; <see cref="Code"/> says why (see <see cref="Wire.RefuseCode"/>), <see cref="Extra"/> carries details (the host's mod list).</summary>
public sealed class JoinRefusedException : IOException { public readonly string Code, Detail; public readonly byte[] Extra; public readonly List<byte[]> Settings = new List<byte[]>(); public JoinRefusedException(string code, string detail, byte[] extra) : base(code + (detail.Length > 0 ? ": " + detail : "")) { Code = code; Detail = detail; Extra = extra; } }
public sealed class Frame {
 public Kind Kind; public long Sequence; public byte[] Payload = Array.Empty<byte>();
}
public sealed class PawnView {
 public int Id, X, Z; public string Name="", Def="", Job=""; public float Health,DrawX,DrawZ; public bool Dead,Controllable,Drafted,Downed; public byte Relation;public ushort Tasks;
}
public sealed class ColonyView {
 public int Tick, Speed, Width, Height; public string Map=""; public bool ForcedPause;public string PauseReason="";public bool CanControl,CanOrder,CanBuild; public string Scope="";
 public string PawnDigest="";
 public List<PawnView> Pawns = new List<PawnView>();
}
public static class Wire {
 public const int Version=89, MaxFrame=1024*1024, MaxPawns=4096;
 const int Magic=0x52434F50;
 public static byte[] Payload(Action<BinaryWriter> write) {
  using(var s=new MemoryStream()) { using(var w=new BinaryWriter(s,Encoding.UTF8,true)) write(w); return s.ToArray(); }
 }
 public static T Decode<T>(byte[] bytes, Func<BinaryReader,T> read) {
  using(var s=new MemoryStream(bytes,false)) using(var r=new BinaryReader(s,Encoding.UTF8)) {
   var result=read(r); if(s.Position!=s.Length) throw new InvalidDataException("Trailing payload"); return result;
  }
 }
 /// <summary>The longest text one field of a message carries, in UTF-8 bytes (a Cyrillic letter takes two).</summary>
 public const int MaxTextBytes=8192;
 public static int TextBytes(string text)=>Encoding.UTF8.GetByteCount(text??"");
 public static void Text(BinaryWriter w,string text) {
  var bytes=Encoding.UTF8.GetBytes(text??""); if(bytes.Length>MaxTextBytes) throw new InvalidDataException("Text too long"); w.Write(bytes.Length); w.Write(bytes);
 }
 public static string Text(BinaryReader r) {
  int n=r.ReadInt32(); if(n<0||n>MaxTextBytes) throw new InvalidDataException("Invalid text size"); var b=r.ReadBytes(n); if(b.Length!=n) throw new EndOfStreamException(); return new UTF8Encoding(false,true).GetString(b);
 }
 static byte[] Exact(Stream s,int n) {
  var bytes=new byte[n]; int p=0; while(p<n) { int got=s.Read(bytes,p,n-p); if(got==0) throw new EndOfStreamException(); p+=got; } return bytes;
 }
 public static void Write(Stream s,Frame frame) {
  if(frame.Payload.Length>MaxFrame-17) throw new InvalidDataException("Frame too large");
  var body=Payload(w=>{w.Write(Magic);w.Write(Version);w.Write((byte)frame.Kind);w.Write(frame.Sequence);w.Write(frame.Payload);});
  if(body.Length>MaxFrame) throw new InvalidDataException("Frame too large");
  using(var w=new BinaryWriter(s,Encoding.UTF8,true)){w.Write(body.Length);w.Write(body);w.Flush();}
 }
 public static Frame Read(Stream s) {
  var header=Exact(s,4); int n=BitConverter.ToInt32(header,0); if(n<17||n>MaxFrame) throw new InvalidDataException("Invalid frame size");
  return Decode(Exact(s,n),r=>{
   if(r.ReadInt32()!=Magic) throw new InvalidDataException("Not a RimCoop connection");
   int version=r.ReadInt32();
   var k=(Kind)r.ReadByte();
   // Another protocol: only its handshake refusal is read (it says which version the other side runs).
   if(version!=Version&&!(k==Kind.Error&&n>=17)) throw new ProtocolMismatchException(version);
   if(!Enum.IsDefined(typeof(Kind),k)) throw new InvalidDataException("Unknown message");
   long seq=r.ReadInt64(); if(seq<1) throw new InvalidDataException("Invalid sequence");
   return new Frame{Kind=k,Sequence=seq,Payload=r.ReadBytes(n-17)};
  });
 }
 /// <summary>This player's mod list (ModListWire), sent with the handshake so a host that refuses can say what differs.</summary>
 public static byte[] LocalModList=Array.Empty<byte>();
 /// <summary>This player's permanent key (a random secret made once per installation): a host that let it in before knows it.</summary>
 public static string LocalGuestKey="";
 /// <summary>This player's name as set in RimCoop (or the Steam name), shown to the host when it asks whether to let the player in.</summary>
 public static string LocalGuestName="";
 public static byte[] Hello(string token,string fingerprint)=>Payload(w=>{Text(w,token);Text(w,fingerprint);var m=LocalModList.Length<=MaxFrame/2?LocalModList:Array.Empty<byte>();w.Write(m.Length);w.Write(m);Text(w,Clip(LocalGuestKey,64));Text(w,Clip(LocalGuestName,40));});
 static string Clip(string s,int n)=>(s??"").Length<=n?(s??""):s.Substring(0,n);
 /// <summary>What a guest's handshake says: room code, build fingerprint, mod list, permanent key and name (the last two empty from older guests).</summary>
 public sealed class HelloInfo { public string Token="", Fingerprint="", Key="", Name=""; public byte[] Mods=Array.Empty<byte>(); }
 public static HelloInfo ParseHello(Frame f) {
  if(f.Kind!=Kind.Hello||f.Sequence!=1) throw new JoinRefusedException(RefuseHandshake,"",Array.Empty<byte>());
  return Decode(f.Payload,r=>{var h=new HelloInfo{Token=Text(r),Fingerprint=Text(r)};
   if(r.BaseStream.Position+4<=r.BaseStream.Length){int n=r.ReadInt32();if(n<0||n>MaxFrame)throw new InvalidDataException("Invalid mod list");h.Mods=r.ReadBytes(n);if(h.Mods.Length!=n)throw new InvalidDataException("Truncated mod list");}
   if(r.BaseStream.Position<r.BaseStream.Length){h.Key=Clip(Text(r),64);h.Name=Clip(Text(r),40);}
   return h;});
 }
 /// <summary>Checks a guest's handshake; a "mods" refusal carries the guest's mod list as its Extra.</summary>
 public static void CheckHello(Frame f,string token,string fingerprint) {
  var h=ParseHello(f);
  if(h.Token!=token) throw new JoinRefusedException(RefuseCode,"",Array.Empty<byte>()); if(h.Fingerprint!=fingerprint) throw new JoinRefusedException(RefuseMods,"",h.Mods);
 }
 /// <summary>What the host does with a guest whose mods match.</summary>
 public enum Admission { Accept, Ask, Refuse }
 /// <summary>
 /// A known player (the host let it in before) enters without the code when the host allows that; with the
 /// right code a player enters, a new one only after the host says yes when the host wants to be asked;
 /// without a code a new player can only be let in by the host's answer; a wrong code is refused.
 /// </summary>
 public static Admission Decide(bool codeOk,bool codeGiven,bool known,bool autoAdmitKnown,bool askNew) {
  if(known&&autoAdmitKnown) return Admission.Accept;
  if(codeOk) return askNew&&!known?Admission.Ask:Admission.Accept;
  if(!codeGiven&&askNew) return Admission.Ask;
  return Admission.Refuse;
 }
 /// <summary>Why a host refuses a join. The guest shows each in its own words (and language).</summary>
 public const string RefuseCode="room-code", RefuseMods="mods", RefuseProtocol="protocol", RefuseHandshake="handshake", RefuseFull="full", RefuseDeclined="declined", RefuseKicked="kicked", RefuseStopped="stopped";
 /// <summary>Decided by the guest: another host key than this address had before.</summary>
 public const string RefuseHostKey="host-key";
 const string RefusalMark="RIMCOOP-REFUSED";
 /// <summary>A refusal: a code, a detail (for "protocol": the host's protocol and RimCoop version) and extra data (for "mods": the host's mod list).</summary>
 public static byte[] Refusal(string code,string detail,byte[]? extra=null)=>Payload(w=>{Text(w,RefusalMark+"\t"+code+"\t"+detail);var x=extra??Array.Empty<byte>();w.Write(x.Length);w.Write(x);});
 /// <summary>Reads a host's refusal (also one in the older plain-text form, which becomes code "" with the text as detail).</summary>
 public static JoinRefusedException ReadRefusal(byte[] payload){
  using(var s=new MemoryStream(payload,false))using(var r=new BinaryReader(s,Encoding.UTF8)){
   string text=Text(r);byte[] extra=Array.Empty<byte>();
   if(s.Position+4<=s.Length){int n=r.ReadInt32();if(n<0||n>MaxFrame)throw new InvalidDataException("Invalid refusal");extra=r.ReadBytes(n);if(extra.Length!=n)throw new InvalidDataException("Truncated refusal");}
   var parts=text.Split('\t');
   if(parts.Length>=3&&parts[0]==RefusalMark)return new JoinRefusedException(parts[1],parts[2],extra);
   return new JoinRefusedException("",text,extra);
  }
 }
 /// <summary>
 /// After a "mods" refusal the host sends its saved settings, one frame per mod (the list itself carries hashes only),
 /// then an empty frame. A frame that does not fit, or a host that sends none, leaves that mod's file to be copied by hand.
 /// </summary>
 public static void WriteSettingsFrames(Stream s,IReadOnlyList<byte[]> frames){
  long seq=2,total=0;
  foreach(var f in frames){total+=f.Length;if(total>16L*1024*1024)break;Write(s,new Frame{Kind=Kind.ModSettings,Sequence=seq++,Payload=f});}
  Write(s,new Frame{Kind=Kind.ModSettings,Sequence=seq,Payload=Array.Empty<byte>()});
 }
 public static void ReadSettingsFrames(Stream s,JoinRefusedException into){
  try{
   long total=0;
   for(int i=0;i<ModListWire.MaxMods*4;i++){
    var f=Read(s);
    // The sender stops at the same size: more than this is not from RimCoop.
    if(f.Kind!=Kind.ModSettings||f.Payload.Length==0||(total+=f.Payload.Length)>16L*1024*1024)break;
    into.Settings.Add(f.Payload);
   }
  }catch(Exception){}
 }
 public static byte[] Snapshot(ColonyView v)=>Payload(w=>{
  if(v.PauseReason==null||v.PauseReason.Length>256)throw new InvalidDataException("Invalid pause reason");
  if(v.Pawns.Count>MaxPawns) throw new InvalidDataException("Too many pawns");
  string digest=SyncDigest.Pawns(v.Pawns);if(v.PawnDigest.Length>0&&v.PawnDigest!=digest)throw new InvalidDataException("Pawn digest mismatch");
  w.Write(v.Tick);w.Write(v.Speed);w.Write(v.Width);w.Write(v.Height);Text(w,v.Map);w.Write(v.CanControl);w.Write(v.CanOrder);w.Write(v.CanBuild);Text(w,v.Scope);w.Write(v.ForcedPause);Text(w,v.PauseReason);Text(w,digest);w.Write(v.Pawns.Count);
  foreach(var p in v.Pawns){w.Write(p.Id);w.Write(p.X);w.Write(p.Z);Text(w,p.Name);Text(w,p.Def);Text(w,p.Job);w.Write(p.Health);w.Write(p.Dead);w.Write(p.Controllable);w.Write(p.Drafted);w.Write(p.Downed);w.Write(p.Relation);w.Write(p.Tasks);w.Write(p.DrawX);w.Write(p.DrawZ);}
 });
 public static ColonyView Snapshot(byte[] bytes)=>Decode(bytes,r=>{
  var v=new ColonyView{Tick=r.ReadInt32(),Speed=r.ReadInt32(),Width=r.ReadInt32(),Height=r.ReadInt32(),Map=Text(r),CanControl=r.ReadBoolean(),CanOrder=r.ReadBoolean(),CanBuild=r.ReadBoolean(),Scope=Text(r),ForcedPause=r.ReadBoolean(),PauseReason=Text(r),PawnDigest=Text(r)};
  int count=r.ReadInt32(); if(count<0||count>MaxPawns||v.PauseReason.Length>256||!SyncDigest.Valid(v.PawnDigest)||v.Width<0||v.Height<0||v.Width>10000||v.Height>10000||v.Speed<0||v.Speed>3) throw new InvalidDataException("Invalid colony snapshot");
  var ids=new HashSet<int>();
  for(int i=0;i<count;i++) {
   var p=new PawnView{Id=r.ReadInt32(),X=r.ReadInt32(),Z=r.ReadInt32(),Name=Text(r),Def=Text(r),Job=Text(r),Health=r.ReadSingle(),Dead=r.ReadBoolean(),Controllable=r.ReadBoolean(),Drafted=r.ReadBoolean(),Downed=r.ReadBoolean(),Relation=r.ReadByte(),Tasks=r.ReadUInt16(),DrawX=r.ReadSingle(),DrawZ=r.ReadSingle()};
   if(float.IsNaN(p.DrawX)||float.IsNaN(p.DrawZ)||float.IsInfinity(p.DrawX)||float.IsInfinity(p.DrawZ)||p.DrawX<0||p.DrawZ<0||p.DrawX>v.Width||p.DrawZ>v.Height||(p.Tasks&~511)!=0||p.Relation>2||!ids.Add(p.Id)||p.X<0||p.Z<0||p.X>=v.Width||p.Z>=v.Height||float.IsNaN(p.Health)||p.Health<0||p.Health>1) throw new InvalidDataException("Invalid pawn");v.Pawns.Add(p);
  } if(v.PawnDigest!=SyncDigest.Pawns(v.Pawns))throw new InvalidDataException("Pawn digest mismatch");return v;
 });
}
}
