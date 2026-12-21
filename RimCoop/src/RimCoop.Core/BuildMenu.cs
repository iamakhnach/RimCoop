using System;
using System.Collections.Generic;
using System.IO;
namespace RimCoop.Core {
public sealed class MaterialOption {public string Def="",Label="",Cost="";}
public sealed class BuildOption {public string Def="",Label="",Category="",Cost="";public bool Rotatable;public int Width=1,Height=1;public List<MaterialOption> Materials=new List<MaterialOption>();}
public static class BuildMenuWire {
 public static byte[] Encode(List<BuildOption> options)=>Wire.Payload(w=>{
  if(options.Count>2048)throw new InvalidDataException("Build catalogue too large");w.Write(options.Count);
  foreach(var o in options){Wire.Text(w,o.Def);Wire.Text(w,o.Label);Wire.Text(w,o.Category);Wire.Text(w,o.Cost);w.Write(o.Rotatable);w.Write(o.Width);w.Write(o.Height);if(o.Materials.Count>256)throw new InvalidDataException("Too many materials");w.Write(o.Materials.Count);foreach(var m in o.Materials){Wire.Text(w,m.Def);Wire.Text(w,m.Label);Wire.Text(w,m.Cost);}}
 });
 public static List<BuildOption> Decode(byte[] bytes)=>Wire.Decode(bytes,r=>{
  int n=r.ReadInt32();if(n<0||n>2048)throw new InvalidDataException("Invalid build catalogue");var list=new List<BuildOption>();var defs=new HashSet<string>();
  for(int i=0;i<n;i++){
   var o=new BuildOption{Def=Wire.Text(r),Label=Wire.Text(r),Category=Wire.Text(r),Cost=Wire.Text(r),Rotatable=r.ReadBoolean(),Width=r.ReadInt32(),Height=r.ReadInt32()};
   if(!defs.Add(o.Def)||string.IsNullOrEmpty(o.Def)||o.Width<1||o.Height<1||o.Width>512||o.Height>512)throw new InvalidDataException("Invalid build option");int m=r.ReadInt32();if(m<0||m>256)throw new InvalidDataException("Invalid materials");var materials=new HashSet<string>();
   for(int j=0;j<m;j++){var material=new MaterialOption{Def=Wire.Text(r),Label=Wire.Text(r),Cost=Wire.Text(r)};if(!materials.Add(material.Def)||material.Def.Length==0)throw new InvalidDataException("Invalid material");o.Materials.Add(material);}list.Add(o);
  }return list;
 });
}
}
