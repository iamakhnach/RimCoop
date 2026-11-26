using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RimCoop.Core {
public enum ZoneAction { Stockpile=1,Growing=2,Expand=3,Shrink=4,Delete=5,Plant=6,Sow=7,Harvest=8,Priority=9,ClearFilter=10,Allow=11,Disallow=12,AllFilter=13,Rename=14,Quality=15,Hitpoints=16 }
public sealed class ZoneView {
 public int Id;public byte QualityMin,QualityMax=6;public float HpMin,HpMax=1;public byte Kind,Priority;public string Label="",Plant="";public bool Sow,Harvest;public List<string> Allowed=new List<string>();
}
public static class ZoneWire {
 public const int MaxZones=1024,MaxDefs=4096;
 public static int At(MapView m,int i)=>m.ZoneCells.Length==0?0:m.ZoneCells[i];
 public static void Validate(ZoneView z){if(z.QualityMin>z.QualityMax||z.QualityMax>6||float.IsNaN(z.HpMin)||float.IsNaN(z.HpMax)||z.HpMin<0||z.HpMax>1||z.HpMin>z.HpMax||z.Id<1||z.Kind>1||z.Priority>5||z.Allowed.Count>MaxDefs||z.Allowed.Any(d=>string.IsNullOrEmpty(d))||z.Allowed.Distinct().Count()!=z.Allowed.Count)throw new InvalidDataException("Invalid zone");}
 public static void Write(BinaryWriter w,ZoneView z){Validate(z);w.Write(z.Id);w.Write(z.Kind);w.Write(z.Priority);Wire.Text(w,z.Label);Wire.Text(w,z.Plant);w.Write(z.Sow);w.Write(z.Harvest);w.Write(z.Allowed.Count);foreach(var def in z.Allowed)Wire.Text(w,def);w.Write(z.QualityMin);w.Write(z.QualityMax);w.Write(z.HpMin);w.Write(z.HpMax);}
 public static ZoneView Read(BinaryReader r){var z=new ZoneView{Id=r.ReadInt32(),Kind=r.ReadByte(),Priority=r.ReadByte(),Label=Wire.Text(r),Plant=Wire.Text(r),Sow=r.ReadBoolean(),Harvest=r.ReadBoolean()};int n=r.ReadInt32();if(n<0||n>MaxDefs)throw new InvalidDataException("Invalid zone filter");for(int i=0;i<n;i++)z.Allowed.Add(Wire.Text(r));z.QualityMin=r.ReadByte();z.QualityMax=r.ReadByte();z.HpMin=r.ReadSingle();z.HpMax=r.ReadSingle();Validate(z);return z;}
 public static List<Frame> Frames(MapView m,Kind kind){var result=new List<Frame>();for(int i=0;i<m.Zones.Count;i++){int offset=i;result.Add(new Frame{Kind=kind,Payload=Wire.Payload(w=>{w.Write(m.Revision);w.Write(offset);Write(w,m.Zones[offset]);})});}return result;}
 public static ZoneView ReadFrame(Frame f,long revision,ZoneView[] zones,bool[] seen)=>Wire.Decode(f.Payload,r=>{if(r.ReadInt64()!=revision)throw new InvalidDataException("Wrong zone revision");int i=r.ReadInt32();if(i<0||i>=zones.Length||seen[i])throw new InvalidDataException("Invalid zone batch");var z=Read(r);zones[i]=z;seen[i]=true;return z;});
}
public sealed class ZoneOption{public string Def="",Label="";public bool Plant;}
public static class ZoneMenuWire {
 public static byte[] Encode(List<ZoneOption> options)=>Wire.Payload(w=>{if(options.Count>ZoneWire.MaxDefs)throw new InvalidDataException("Zone catalogue too large");w.Write(options.Count);foreach(var o in options){Wire.Text(w,o.Def);Wire.Text(w,o.Label);w.Write(o.Plant);}});
 public static List<ZoneOption> Decode(byte[] data)=>Wire.Decode(data,r=>{int n=r.ReadInt32();if(n<0||n>ZoneWire.MaxDefs)throw new InvalidDataException("Invalid zone catalogue");var list=new List<ZoneOption>();for(int i=0;i<n;i++)list.Add(new ZoneOption{Def=Wire.Text(r),Label=Wire.Text(r),Plant=r.ReadBoolean()});return list;});
}
}
