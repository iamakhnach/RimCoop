using System;
using System.Collections.Generic;
using System.IO;
namespace RimCoop.Core {
public enum InfoAction {Object=1,Letter=2,DismissLetter=3}
public sealed class InfoEntry {public string Key="",Label="",Text="";public int Target,Value,X=-1,Z=-1;public byte Kind;}
public sealed class ColonyInfo {public string Scope="",Map="";public int Tick;public bool Truncated;public List<InfoEntry> Resources=new List<InfoEntry>(),Letters=new List<InfoEntry>(),Messages=new List<InfoEntry>(),Alerts=new List<InfoEntry>(),Threats=new List<InfoEntry>();}
public sealed class ObjectInfo {public string Scope="",Map="",Key="",Label="";public int Target;public bool Letter,Truncated,CanDismiss;public List<InfoEntry> Sections=new List<InfoEntry>();}
public static class InfoWire {
 static void Header(string scope,string map){if(scope.Length!=32||map.Length==0||map.Length>128)throw new InvalidDataException("Invalid information scope");}
 static void Write(BinaryWriter w,List<InfoEntry> entries,int max){if(entries.Count>max)throw new InvalidDataException("Information list too large");w.Write(entries.Count);foreach(var e in entries){Wire.Text(w,e.Key);Wire.Text(w,e.Label);Wire.Text(w,e.Text);w.Write(e.Target);w.Write(e.Value);w.Write(e.X);w.Write(e.Z);w.Write(e.Kind);}}
 static List<InfoEntry> Read(BinaryReader r,int max){int n=r.ReadInt32();if(n<0||n>max)throw new InvalidDataException("Invalid information count");var list=new List<InfoEntry>();for(int i=0;i<n;i++)list.Add(new InfoEntry{Key=Wire.Text(r),Label=Wire.Text(r),Text=Wire.Text(r),Target=r.ReadInt32(),Value=r.ReadInt32(),X=r.ReadInt32(),Z=r.ReadInt32(),Kind=r.ReadByte()});return list;}
 static byte[] Size(byte[] b){if(b.Length>Wire.MaxFrame-17)throw new InvalidDataException("Information frame too large");return b;}
 public static byte[] Encode(ColonyInfo s){Header(s.Scope,s.Map);if(s.Tick<0)throw new InvalidDataException("Invalid information tick");return Size(Wire.Payload(w=>{Wire.Text(w,s.Scope);Wire.Text(w,s.Map);w.Write(s.Tick);w.Write(s.Truncated);Write(w,s.Resources,2048);Write(w,s.Letters,256);Write(w,s.Messages,128);Write(w,s.Alerts,128);Write(w,s.Threats,2048);}));}
 public static ColonyInfo Overview(byte[] b)=>Wire.Decode(b,r=>{var s=new ColonyInfo{Scope=Wire.Text(r),Map=Wire.Text(r),Tick=r.ReadInt32(),Truncated=r.ReadBoolean(),Resources=Read(r,2048),Letters=Read(r,256),Messages=Read(r,128),Alerts=Read(r,128),Threats=Read(r,2048)};Header(s.Scope,s.Map);if(s.Tick<0)throw new InvalidDataException("Invalid information tick");return s;});
 public static byte[] Encode(ObjectInfo s){Header(s.Scope,s.Map);return Size(Wire.Payload(w=>{Wire.Text(w,s.Scope);Wire.Text(w,s.Map);Wire.Text(w,s.Key);Wire.Text(w,s.Label);w.Write(s.Target);w.Write(s.Letter);w.Write(s.Truncated);w.Write(s.CanDismiss);Write(w,s.Sections,256);}));}
 public static ObjectInfo Detail(byte[] b)=>Wire.Decode(b,r=>{var s=new ObjectInfo{Scope=Wire.Text(r),Map=Wire.Text(r),Key=Wire.Text(r),Label=Wire.Text(r),Target=r.ReadInt32(),Letter=r.ReadBoolean(),Truncated=r.ReadBoolean(),CanDismiss=r.ReadBoolean(),Sections=Read(r,256)};Header(s.Scope,s.Map);if(s.Letter?s.Key.Length!=32:s.Target<1)throw new InvalidDataException("Invalid detail identity");return s;});
}
}
