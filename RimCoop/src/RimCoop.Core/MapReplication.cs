using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RimCoop.Core {
public sealed class TerrainView { public string Def=""; public uint Color; }
public sealed class EntityView {
 public int Id,X,Z,Width=1,Height=1,Rotation,Count,HitPoints,MaxHitPoints,RelatedPawn;
 public string Def="",Label=""; public byte Category,Relation;public ushort Tasks; public uint Color;
}
public sealed class MapView {
 public long Revision; public string Id=""; public int Tick,Width,Height;
 public List<TerrainView> Palette=new List<TerrainView>();
 public ushort[] Terrain=Array.Empty<ushort>(); public byte[] Flags=Array.Empty<byte>();
 public int[] ZoneCells=Array.Empty<int>();public List<ZoneView> Zones=new List<ZoneView>();
 public List<EntityView> Entities=new List<EntityView>();
}
public static class MapWire {
 public const int MaxCells=512*512, MaxEntities=131072, CellBatch=4096, EntityBatch=128;
 public static bool IsMessage(Kind k)=>(k>=Kind.MapBegin&&k<=Kind.MapEnd)||(k>=Kind.DeltaBegin&&k<=Kind.DeltaEnd)||k==Kind.MapZones||k==Kind.DeltaZones;
 public static List<Frame> Encode(MapView map) {
  Validate(map);
  var frames=new List<Frame>();
  frames.Add(new Frame{Kind=Kind.MapBegin,Payload=Wire.Payload(w=>{
   w.Write(map.Revision);Wire.Text(w,map.Id);w.Write(map.Tick);w.Write(map.Width);w.Write(map.Height);w.Write(map.Entities.Count);w.Write(map.Palette.Count);w.Write(map.Zones.Count);
   foreach(var t in map.Palette){Wire.Text(w,t.Def);w.Write(t.Color);}
  })});
  for(int start=0;start<map.Terrain.Length;start+=CellBatch){int offset=start;
   frames.Add(new Frame{Kind=Kind.MapCells,Payload=Wire.Payload(w=>{
    w.Write(map.Revision);w.Write(offset);int count=Math.Min(CellBatch,map.Terrain.Length-offset);w.Write(count);
    for(int i=offset;i<offset+count;i++){w.Write(map.Terrain[i]);w.Write(map.Flags[i]);w.Write(ZoneWire.At(map,i));}
   })});
  }
  for(int start=0;start<map.Entities.Count;start+=EntityBatch){int offset=start;
   frames.Add(new Frame{Kind=Kind.MapEntities,Payload=Wire.Payload(w=>{
    w.Write(map.Revision);w.Write(offset);int count=Math.Min(EntityBatch,map.Entities.Count-offset);w.Write(count);
    for(int i=offset;i<offset+count;i++)WriteEntity(w,map.Entities[i]);
   })});
  }
  frames.AddRange(ZoneWire.Frames(map,Kind.MapZones));
  frames.Add(new Frame{Kind=Kind.MapEnd,Payload=Wire.Payload(w=>w.Write(map.Revision))});foreach(var frame in frames)if(frame.Payload.Length>Wire.MaxFrame-17)throw new InvalidDataException("Map frame too large");return frames;
 }
 internal static void Header(MapView m,int count){
  if(m.Revision<1||string.IsNullOrEmpty(m.Id)||m.Width<1||m.Height<1||m.Width>512||m.Height>512||count<0||count>MaxEntities||m.Palette.Count<1||m.Palette.Count>4096)throw new InvalidDataException("Invalid map header");
 }
 public static void Validate(MapView m){
  Header(m,m.Entities.Count);int cells=checked(m.Width*m.Height);
  if(m.Terrain.Length!=cells||m.Flags.Length!=cells)throw new InvalidDataException("Wrong cell count");
  for(int i=0;i<cells;i++)if(m.Terrain[i]>=m.Palette.Count||(m.Flags[i]&~7)!=0)throw new InvalidDataException("Invalid tile");
  if(m.Zones.Count>ZoneWire.MaxZones||m.ZoneCells.Length!=0&&m.ZoneCells.Length!=cells)throw new InvalidDataException("Invalid zone cells");
  var zoneIds=new HashSet<int>{0};foreach(var z in m.Zones){ZoneWire.Validate(z);if(!zoneIds.Add(z.Id))throw new InvalidDataException("Duplicate zone ID");}foreach(int id in m.ZoneCells)if(!zoneIds.Contains(id))throw new InvalidDataException("Unknown zone cell");
  var ids=new HashSet<int>();foreach(var e in m.Entities){ValidateEntity(m,e);if(!ids.Add(e.Id))throw new InvalidDataException("Duplicate entity ID");}
 }
 internal static void ValidateEntity(MapView m,EntityView e){
  if(e.Id<1||e.X<0||e.Z<0||e.Width<1||e.Height<1||(long)e.X+e.Width>m.Width||(long)e.Z+e.Height>m.Height||e.Rotation<0||e.Rotation>3||(e.Tasks&~511)!=0||e.Category>4||e.Relation>2||e.Count<0||e.HitPoints<0||e.MaxHitPoints<e.HitPoints||e.RelatedPawn<0||e.RelatedPawn==e.Id)throw new InvalidDataException("Invalid entity");
 }
 internal static void WriteEntity(BinaryWriter w,EntityView e){w.Write(e.Id);w.Write(e.X);w.Write(e.Z);w.Write(e.Width);w.Write(e.Height);w.Write(e.Rotation);w.Write(e.Count);w.Write(e.HitPoints);w.Write(e.MaxHitPoints);w.Write(e.RelatedPawn);Wire.Text(w,e.Def);Wire.Text(w,e.Label);w.Write(e.Category);w.Write(e.Relation);w.Write(e.Tasks);w.Write(e.Color);}
 internal static EntityView ReadEntity(BinaryReader r)=>new EntityView{Id=r.ReadInt32(),X=r.ReadInt32(),Z=r.ReadInt32(),Width=r.ReadInt32(),Height=r.ReadInt32(),Rotation=r.ReadInt32(),Count=r.ReadInt32(),HitPoints=r.ReadInt32(),MaxHitPoints=r.ReadInt32(),RelatedPawn=r.ReadInt32(),Def=Wire.Text(r),Label=Wire.Text(r),Category=r.ReadByte(),Relation=r.ReadByte(),Tasks=r.ReadUInt16(),Color=r.ReadUInt32()};
}
// Publishes only complete revisions. A partial transfer never replaces the visible map.
public sealed class MapReceiver {
 DeltaTransaction? delta;bool recovering;long transferBytes;
 ZoneView[] zones=Array.Empty<ZoneView>();bool[] zonesSeen=Array.Empty<bool>();
 MapView? pending; EntityView[] entities=Array.Empty<EntityView>();
 bool[] cellsSeen=Array.Empty<bool>(),entitiesSeen=Array.Empty<bool>();
 public MapView? Current{get;private set;}
 public void BeginRecovery(){pending=null;delta=null;recovering=true;entities=Array.Empty<EntityView>();cellsSeen=entitiesSeen=Array.Empty<bool>();}
 public void Reset(){recovering=false;delta=null;pending=null;Current=null;entities=Array.Empty<EntityView>();cellsSeen=entitiesSeen=Array.Empty<bool>();}
 public bool Accept(Frame f){
  if(f.Payload.Length>Wire.MaxFrame-17)throw new InvalidDataException("Map frame too large");
  if(recovering&&f.Kind!=Kind.MapBegin)return false;
  if(f.Kind==Kind.DeltaBegin){if(pending!=null||delta!=null)throw new InvalidDataException("Previous transfer incomplete");delta=new DeltaTransaction(Current,f);return false;}
  if((f.Kind>=Kind.DeltaCells&&f.Kind<=Kind.DeltaEnd)||f.Kind==Kind.DeltaZones){if(delta==null)throw new InvalidDataException("Delta without begin");var complete=delta.Accept(f);if(complete==null)return false;Current=complete;delta=null;return true;}
  if(f.Kind==Kind.MapBegin){
   if(pending!=null||delta!=null)throw new InvalidDataException("Previous map incomplete");
   var header=Wire.Decode(f.Payload,r=>{
    var m=new MapView{Revision=r.ReadInt64(),Id=Wire.Text(r),Tick=r.ReadInt32(),Width=r.ReadInt32(),Height=r.ReadInt32()};
    int n=r.ReadInt32(),palette=r.ReadInt32(),zoneCount=r.ReadInt32();if(zoneCount<0||zoneCount>ZoneWire.MaxZones)throw new InvalidDataException("Invalid zone count");zones=new ZoneView[zoneCount];zonesSeen=new bool[zoneCount];if(palette<1||palette>4096)throw new InvalidDataException("Invalid palette");
    for(int i=0;i<palette;i++)m.Palette.Add(new TerrainView{Def=Wire.Text(r),Color=r.ReadUInt32()});MapWire.Header(m,n);return Tuple.Create(m,n);
   });
   if(!recovering&&Current!=null&&header.Item1.Revision<=Current.Revision)throw new InvalidDataException("Stale map revision");
   recovering=false;transferBytes=f.Payload.Length;pending=header.Item1;int cellCount=pending.Width*pending.Height;
   pending.Terrain=new ushort[cellCount];pending.Flags=new byte[cellCount];pending.ZoneCells=new int[cellCount];entities=new EntityView[header.Item2];cellsSeen=new bool[(cellCount+MapWire.CellBatch-1)/MapWire.CellBatch];entitiesSeen=new bool[(entities.Length+MapWire.EntityBatch-1)/MapWire.EntityBatch];return false;
  }
  transferBytes+=f.Payload.Length;if(transferBytes>DeltaWire.MaxBytes)throw new InvalidDataException("Map exceeds transfer budget");
  var p=pending??throw new InvalidDataException("Map chunk without begin");
  if(f.Kind==Kind.MapCells){Wire.Decode(f.Payload,r=>{
   if(r.ReadInt64()!=p.Revision)throw new InvalidDataException("Wrong revision");int offset=r.ReadInt32(),n=r.ReadInt32();
   int index=Batch(offset,n,p.Terrain.Length,MapWire.CellBatch,cellsSeen);
   for(int i=offset;i<offset+n;i++){ushort t=r.ReadUInt16();byte flags=r.ReadByte();if(t>=p.Palette.Count||(flags&~7)!=0)throw new InvalidDataException("Invalid cell");p.Terrain[i]=t;p.Flags[i]=flags;p.ZoneCells[i]=r.ReadInt32();}
   cellsSeen[index]=true;return true;
  });return false;}
  if(f.Kind==Kind.MapZones){ZoneWire.ReadFrame(f,p.Revision,zones,zonesSeen);return false;}
  if(f.Kind==Kind.MapEntities){Wire.Decode(f.Payload,r=>{
   if(r.ReadInt64()!=p.Revision)throw new InvalidDataException("Wrong revision");int offset=r.ReadInt32(),n=r.ReadInt32();int index=Batch(offset,n,entities.Length,MapWire.EntityBatch,entitiesSeen);
   for(int i=offset;i<offset+n;i++){var e=MapWire.ReadEntity(r);MapWire.ValidateEntity(p,e);entities[i]=e;}entitiesSeen[index]=true;return true;
  });return false;}
  if(f.Kind!=Kind.MapEnd)throw new InvalidDataException("Unexpected map message");
  long revision=Wire.Decode(f.Payload,r=>r.ReadInt64());
  if(revision!=p.Revision||cellsSeen.Any(x=>!x)||entitiesSeen.Any(x=>!x)||zonesSeen.Any(x=>!x))throw new InvalidDataException("Incomplete map revision");
  p.Zones.AddRange(zones);p.Entities.AddRange(entities);MapWire.Validate(p);Current=p;pending=null;entities=Array.Empty<EntityView>();cellsSeen=entitiesSeen=Array.Empty<bool>();return true;
 }
 static int Batch(int offset,int n,int total,int size,bool[] seen){
  if(offset<0||offset>=total||offset%size!=0||n!=Math.Min(size,total-offset))throw new InvalidDataException("Invalid chunk bounds");int i=offset/size;if(seen[i])throw new InvalidDataException("Duplicate chunk");return i;
 }
}
}
