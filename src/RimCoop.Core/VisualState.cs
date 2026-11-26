using System;
using System.IO;
using System.Collections.Generic;
namespace RimCoop.Core {
public sealed class VisualRecord {public int Target;public string Key="";public float Width=1,Height=1,OffsetX,OffsetZ,Angle;public bool Flip;}
public sealed class VisualState {public string Scope="",Map="";public int Tick;public bool Truncated;public List<VisualRecord> Records=new List<VisualRecord>();}
public sealed class VisualAsset {public string Scope="",Map="",Key="";public int Width,Height;public byte[] Png=Array.Empty<byte>();}
public static class VisualWire {
 public static byte[] Encode(VisualState s)=>Wire.Payload(w=>{Wire.Text(w,s.Scope);Wire.Text(w,s.Map);w.Write(s.Tick);w.Write(s.Truncated);if(s.Records.Count>8192)throw new InvalidDataException("Too many visuals");w.Write(s.Records.Count);foreach(var v in s.Records){Wire.Text(w,v.Key);w.Write(v.Target);w.Write(v.Width);w.Write(v.Height);w.Write(v.OffsetX);w.Write(v.OffsetZ);w.Write(v.Angle);w.Write(v.Flip);}});
 public static VisualState State(byte[] b)=>Wire.Decode(b,r=>{var s=new VisualState{Scope=Wire.Text(r),Map=Wire.Text(r),Tick=r.ReadInt32(),Truncated=r.ReadBoolean()};if(s.Scope.Length!=32||s.Map.Length==0)throw new InvalidDataException("Invalid visual scope");int n=r.ReadInt32();if(n<0||n>8192)throw new InvalidDataException("Too many visuals");var ids=new HashSet<int>();for(int i=0;i<n;i++){var v=new VisualRecord{Key=Wire.Text(r),Target=r.ReadInt32(),Width=r.ReadSingle(),Height=r.ReadSingle(),OffsetX=r.ReadSingle(),OffsetZ=r.ReadSingle(),Angle=r.ReadSingle(),Flip=r.ReadBoolean()};if(v.Key.Length!=32||!ids.Add(v.Target)||v.Width<=0||v.Height<=0||v.Width>128||v.Height>128||float.IsNaN(v.Width)||float.IsNaN(v.Height)||float.IsNaN(v.Angle)||float.IsInfinity(v.Angle)||Math.Abs(v.OffsetX)>128||Math.Abs(v.OffsetZ)>128||float.IsNaN(v.OffsetX)||float.IsNaN(v.OffsetZ))throw new InvalidDataException("Invalid visual record");s.Records.Add(v);}return s;});
 static void Validate(VisualAsset a){var p=a.Png;if(a.Scope.Length!=32||a.Key.Length!=32||a.Map.Length==0||a.Width<1||a.Height<1||a.Width>512||a.Height>512||p.Length<24||p.Length>256*1024||p[0]!=137||p[1]!=80||p[2]!=78||p[3]!=71||p[4]!=13||p[5]!=10||p[6]!=26||p[7]!=10)throw new InvalidDataException("Invalid visual asset");int width=p[16]<<24|p[17]<<16|p[18]<<8|p[19],height=p[20]<<24|p[21]<<16|p[22]<<8|p[23];if(width!=a.Width||height!=a.Height)throw new InvalidDataException("Image dimension mismatch");}
 public static byte[] Encode(VisualAsset a){Validate(a);return Wire.Payload(w=>{Wire.Text(w,a.Scope);Wire.Text(w,a.Map);Wire.Text(w,a.Key);w.Write(a.Width);w.Write(a.Height);w.Write(a.Png.Length);w.Write(a.Png);});}
 public static VisualAsset Asset(byte[] b)=>Wire.Decode(b,r=>{var a=new VisualAsset{Scope=Wire.Text(r),Map=Wire.Text(r),Key=Wire.Text(r),Width=r.ReadInt32(),Height=r.ReadInt32()};int n=r.ReadInt32();if(n<24||n>256*1024)throw new InvalidDataException("Invalid image size");a.Png=r.ReadBytes(n);Validate(a);return a;});
 public static byte[] Request(string scope,string map,string key)=>Wire.Payload(w=>{Wire.Text(w,scope);Wire.Text(w,map);Wire.Text(w,key);});
 public static string[] Request(byte[] b)=>Wire.Decode(b,r=>{var s=new[]{Wire.Text(r),Wire.Text(r),Wire.Text(r)};if(s[0].Length!=32||s[1].Length==0||s[2].Length!=32)throw new InvalidDataException("Invalid image request");return s;});
}
}
