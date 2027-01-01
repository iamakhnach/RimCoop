using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RimCoop.Core {
public sealed class BaselineMismatch:IOException{public BaselineMismatch():base("Map baseline mismatch"){} }
public static class DeltaWire {
 public const int MaxBytes=32*1024*1024;
 public static bool Compatible(MapView a,MapView b)=>a.Id==b.Id&&a.Width==b.Width&&a.Height==b.Height&&a.Palette.Count==b.Palette.Count&&a.Palette.Zip(b.Palette,(x,y)=>x.Def==y.Def&&x.Color==y.Color).All(x=>x);
 static bool Same(EntityView a,EntityView b)=>a.Id==b.Id&&a.X==b.X&&a.Z==b.Z&&a.Width==b.Width&&a.Height==b.Height&&a.Rotation==b.Rotation&&a.Count==b.Count&&a.HitPoints==b.HitPoints&&a.MaxHitPoints==b.MaxHitPoints&&a.RelatedPawn==b.RelatedPawn&&a.Def==b.Def&&a.Label==b.Label&&a.Category==b.Category&&a.Relation==b.Relation&&a.Tasks==b.Tasks&&a.Color==b.Color;
 static bool Same(ZoneView a,ZoneView b)=>a.Id==b.Id&&a.QualityMin==b.QualityMin&&a.QualityMax==b.QualityMax&&a.HpMin==b.HpMin&&a.HpMax==b.HpMax&&a.Kind==b.Kind&&a.Priority==b.Priority&&a.Label==b.Label&&a.Plant==b.Plant&&a.Sow==b.Sow&&a.Harvest==b.Harvest&&a.Allowed.SequenceEqual(b.Allowed);
 public static bool Equivalent(MapView a,MapView b){
  if(!Compatible(a,b)||a.Zones.Count!=b.Zones.Count||a.Entities.Count!=b.Entities.Count||!a.Terrain.SequenceEqual(b.Terrain)||!a.Flags.SequenceEqual(b.Flags))return false;
  for(int i=0;i<a.Terrain.Length;i++)if(ZoneWire.At(a,i)!=ZoneWire.At(b,i))return false;
  for(int i=0;i<a.Zones.Count;i++)if(!Same(a.Zones[i],b.Zones[i]))return false;
  for(int i=0;i<a.Entities.Count;i++)if(!Same(a.Entities[i],b.Entities[i]))return false;
  return true;
 }
 public static List<Frame>? Encode(MapView a,MapView b){
  if(!Compatible(a,b)||b.Revision<=a.Revision)return null;MapWire.Validate(b);
  var cells=new List<int>();for(int offset=0;offset<b.Terrain.Length;offset+=MapWire.CellBatch){int end=Math.Min(offset+MapWire.CellBatch,b.Terrain.Length);for(int i=offset;i<end;i++)if(a.Terrain[i]!=b.Terrain[i]||a.Flags[i]!=b.Flags[i]||ZoneWire.At(a,i)!=ZoneWire.At(b,i)){cells.Add(offset);break;}}
  var old=a.Entities.ToDictionary(e=>e.Id);var next=b.Entities.ToDictionary(e=>e.Id);
  var upserts=b.Entities.Where(e=>!old.TryGetValue(e.Id,out var prior)||!Same(prior,e)).ToList();var removes=a.Entities.Where(e=>!next.ContainsKey(e.Id)).Select(e=>e.Id).ToList();
  if(cells.Count>(b.Terrain.Length+MapWire.CellBatch-1)/MapWire.CellBatch*0.7||upserts.Count+removes.Count>Math.Max(256,b.Entities.Count*0.7))return null;
  var result=new List<Frame>{new Frame{Kind=Kind.DeltaBegin,Payload=Wire.Payload(w=>{w.Write(a.Revision);w.Write(b.Revision);Wire.Text(w,b.Id);w.Write(b.Tick);w.Write(cells.Count);w.Write(upserts.Count);w.Write(removes.Count);w.Write(b.Entities.Count);w.Write(b.Zones.Count);})}};
  foreach(int offset in cells)result.Add(new Frame{Kind=Kind.DeltaCells,Payload=Wire.Payload(w=>{w.Write(b.Revision);w.Write(offset);int count=Math.Min(MapWire.CellBatch,b.Terrain.Length-offset);w.Write(count);for(int i=offset;i<offset+count;i++){w.Write(b.Terrain[i]);w.Write(b.Flags[i]);w.Write(ZoneWire.At(b,i));}})});
  for(int start=0;start<upserts.Count;start+=MapWire.EntityBatch){int offset=start;result.Add(new Frame{Kind=Kind.DeltaEntities,Payload=Wire.Payload(w=>{w.Write(b.Revision);w.Write(offset);int count=Math.Min(MapWire.EntityBatch,upserts.Count-offset);w.Write(count);for(int i=offset;i<offset+count;i++)MapWire.WriteEntity(w,upserts[i]);})});}
  for(int start=0;start<removes.Count;start+=4096){int offset=start;result.Add(new Frame{Kind=Kind.DeltaRemoves,Payload=Wire.Payload(w=>{w.Write(b.Revision);w.Write(offset);int count=Math.Min(4096,removes.Count-offset);w.Write(count);for(int i=offset;i<offset+count;i++)w.Write(removes[i]);})});}
  result.AddRange(ZoneWire.Frames(b,Kind.DeltaZones));
  result.Add(new Frame{Kind=Kind.DeltaEnd,Payload=Wire.Payload(w=>w.Write(b.Revision))});
  if(result.Any(f=>f.Payload.Length>Wire.MaxFrame-17)||result.Sum(f=>(long)f.Payload.Length)>MaxBytes)return null;return result;
 }
 public static byte[] Ack(MapView map)=>Wire.Payload(w=>{w.Write(map.Revision);Wire.Text(w,map.Id);});
}
internal sealed class DeltaTransaction {
 readonly ZoneView[] zones;readonly bool[] zonesSeen;
 readonly MapView map;readonly Dictionary<int,EntityView> entities;readonly HashSet<int> touched=new HashSet<int>(),cellOffsets=new HashSet<int>();readonly bool[] upsertBatches,removeBatches;readonly int expectedCells,expectedUpserts,expectedRemoves,expectedTotal;long bytes;
 public DeltaTransaction(MapView? baseline,Frame begin){
  int zoneCount=0;var header=Wire.Decode(begin.Payload,r=>{var h=Tuple.Create(r.ReadInt64(),r.ReadInt64(),Wire.Text(r),r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32());zoneCount=r.ReadInt32();return h;});
  if(zoneCount<0||zoneCount>ZoneWire.MaxZones)throw new InvalidDataException("Invalid delta zones");zones=new ZoneView[zoneCount];zonesSeen=new bool[zoneCount];
  if(baseline==null||baseline.Revision!=header.Item1||baseline.Id!=header.Item3)throw new BaselineMismatch();
  expectedCells=header.Item5;expectedUpserts=header.Item6;expectedRemoves=header.Item7;expectedTotal=header.Rest.Item1;
  if(header.Item2<=baseline.Revision||expectedCells<0||expectedCells>(baseline.Terrain.Length+MapWire.CellBatch-1)/MapWire.CellBatch||expectedUpserts<0||expectedUpserts>MapWire.MaxEntities||expectedRemoves<0||expectedRemoves>MapWire.MaxEntities||expectedTotal<0||expectedTotal>MapWire.MaxEntities)throw new InvalidDataException("Invalid delta header");
  map=new MapView{Revision=header.Item2,Id=baseline.Id,Tick=header.Item4,Width=baseline.Width,Height=baseline.Height,Terrain=(ushort[])baseline.Terrain.Clone(),Flags=(byte[])baseline.Flags.Clone(),ZoneCells=baseline.ZoneCells.Length==0?new int[baseline.Terrain.Length]:(int[])baseline.ZoneCells.Clone(),Palette=new List<TerrainView>(baseline.Palette)};
  entities=baseline.Entities.ToDictionary(e=>e.Id);upsertBatches=new bool[(expectedUpserts+MapWire.EntityBatch-1)/MapWire.EntityBatch];removeBatches=new bool[(expectedRemoves+4095)/4096];bytes=begin.Payload.Length;
 }
 public MapView? Accept(Frame f){
  bytes+=f.Payload.Length;if(bytes>DeltaWire.MaxBytes)throw new InvalidDataException("Delta exceeds transfer budget");
  if(f.Kind==Kind.DeltaZones){ZoneWire.ReadFrame(f,map.Revision,zones,zonesSeen);return null;}
  Wire.Decode(f.Payload,r=>{
   if(r.ReadInt64()!=map.Revision)throw new InvalidDataException("Wrong delta revision");
   if(f.Kind==Kind.DeltaEnd)return true;
   int offset=r.ReadInt32(),n=r.ReadInt32();
   if(f.Kind==Kind.DeltaCells){
    if(offset<0||offset>=map.Terrain.Length||offset%MapWire.CellBatch!=0||n!=Math.Min(MapWire.CellBatch,map.Terrain.Length-offset)||!cellOffsets.Add(offset)||cellOffsets.Count>expectedCells)throw new InvalidDataException("Invalid delta cells");
    for(int i=offset;i<offset+n;i++){ushort t=r.ReadUInt16();byte flags=r.ReadByte();if(t>=map.Palette.Count||(flags&~7)!=0)throw new InvalidDataException("Invalid delta tile");map.Terrain[i]=t;map.Flags[i]=flags;map.ZoneCells[i]=r.ReadInt32();}
   }else if(f.Kind==Kind.DeltaEntities){
    Batch(offset,n,expectedUpserts,MapWire.EntityBatch,upsertBatches);for(int i=0;i<n;i++){var e=MapWire.ReadEntity(r);MapWire.ValidateEntity(map,e);if(!touched.Add(e.Id))throw new InvalidDataException("Duplicate delta entity");entities[e.Id]=e;}
   }else if(f.Kind==Kind.DeltaRemoves){
    Batch(offset,n,expectedRemoves,4096,removeBatches);for(int i=0;i<n;i++){int id=r.ReadInt32();if(!touched.Add(id)||!entities.Remove(id))throw new InvalidDataException("Unknown or duplicate tombstone");}
   }else throw new InvalidDataException("Unexpected delta message");return true;
  });
  if(f.Kind!=Kind.DeltaEnd)return null;
  if(cellOffsets.Count!=expectedCells||upsertBatches.Any(x=>!x)||removeBatches.Any(x=>!x)||entities.Count!=expectedTotal||zonesSeen.Any(x=>!x))throw new InvalidDataException("Incomplete delta");
  map.Zones.AddRange(zones);map.Entities=entities.Values.OrderBy(e=>e.Id).ToList();MapWire.Validate(map);return map;
 }
 static void Batch(int offset,int n,int total,int size,bool[] seen){if(offset<0||offset>=total||offset%size!=0||n!=Math.Min(size,total-offset)||seen[offset/size])throw new InvalidDataException("Invalid delta batch");seen[offset/size]=true;}
}
public sealed class MapPublisher {
 readonly Queue<Tuple<long,string>> retired=new Queue<Tuple<long,string>>();
 public MapView? Baseline{get;private set;}public MapView? Pending{get;private set;}public double PendingSince{get;private set;}
 public long FullBytes{get;private set;}public long DeltaBytes{get;private set;}public int FullCount{get;private set;}public int DeltaCount{get;private set;}
 public List<Frame>? Prepare(MapView target,double now){
  if(Pending!=null||Baseline!=null&&Baseline.Revision>=target.Revision)return null;
  if(Baseline!=null&&DeltaWire.Equivalent(Baseline,target))return null;
  var frames=Baseline==null?null:DeltaWire.Encode(Baseline,target);bool full=frames==null;frames=frames??MapWire.Encode(target);
  long size=frames.Sum(f=>(long)f.Payload.Length);if(size>DeltaWire.MaxBytes)throw new InvalidDataException("Map exceeds transfer budget");
  if(full){FullCount++;FullBytes+=size;}else{DeltaCount++;DeltaBytes+=size;}Pending=target;PendingSince=now;return frames;
 }
 public bool Acknowledge(byte[] data){var ack=Wire.Decode(data,r=>Tuple.Create(r.ReadInt64(),Wire.Text(r)));if(Pending!=null&&Pending.Revision==ack.Item1&&Pending.Id==ack.Item2){Baseline=Pending;Pending=null;return true;}return Baseline!=null&&Baseline.Revision==ack.Item1&&Baseline.Id==ack.Item2||retired.Any(a=>a.Item1==ack.Item1&&a.Item2==ack.Item2);}
 public void Recover(){if(Baseline!=null)retired.Enqueue(Tuple.Create(Baseline.Revision,Baseline.Id));if(Pending!=null)retired.Enqueue(Tuple.Create(Pending.Revision,Pending.Id));while(retired.Count>8)retired.Dequeue();Baseline=null;Pending=null;}
}
}
