using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace RimCoop.Core {
/// <summary>Stable digest of gameplay-relevant pawn state for client drift diagnostics.</summary>
public static class SyncDigest {
 public static string Pawns(IEnumerable<PawnView> pawns){
  using(var stream=new MemoryStream()){
   using(var writer=new BinaryWriter(stream)){
    var ordered=pawns.OrderBy(p=>p.Id).ToArray();writer.Write(ordered.Length);
    foreach(var p in ordered){writer.Write(p.Id);writer.Write(p.X);writer.Write(p.Z);Wire.Text(writer,p.Job);writer.Write((int)Math.Round(p.Health*1000f));writer.Write(p.Dead);writer.Write(p.Drafted);writer.Write(p.Downed);writer.Write(p.Relation);}
   }
   using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","");
  }
 }
 public static bool Valid(string? value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='A'&&c<='F');
 /// <summary>Hashes an ordered list of labels so peers can compare composite state.</summary>
 public static string Combine(params string?[] parts){
  using(var sha=SHA256.Create()){
   var text=string.Join("\n",(parts??Array.Empty<string?>()).Select(p=>p??""));
   return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","");
  }
 }
}

/// <summary>A readable breakdown of the digested state ("key=value" lines), sent compressed with each
/// guest digest so the host can name what differs when the digests disagree.</summary>
public static class DesyncDetail {
 public const int MaxPacked = 60000;
 public static byte[] Pack(string detail){
  using(var output=new MemoryStream()){
   using(var deflate=new System.IO.Compression.DeflateStream(output,System.IO.Compression.CompressionLevel.Fastest,true)){var b=System.Text.Encoding.UTF8.GetBytes(detail);deflate.Write(b,0,b.Length);}
   var packed=output.ToArray();return packed.Length>MaxPacked?new byte[0]:packed;
  }
 }
 public static string Unpack(byte[] packed){
  if(packed==null||packed.Length==0)return "";
  using(var input=new MemoryStream(packed))using(var deflate=new System.IO.Compression.DeflateStream(input,System.IO.Compression.CompressionMode.Decompress))using(var output=new MemoryStream()){
   var buffer=new byte[8192];int n,total=0;while((n=deflate.Read(buffer,0,buffer.Length))>0){total+=n;if(total>4*1024*1024)throw new InvalidDataException("Desync detail too large");output.Write(buffer,0,n);}
   return System.Text.Encoding.UTF8.GetString(output.ToArray());
  }
 }
 static Dictionary<string,string> Lines(string detail){
  var map=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var line in detail.Split('\n')){if(line.Length==0)continue;int eq=line.IndexOf('=');string k=eq<0?line:line.Substring(0,eq),v=eq<0?"":line.Substring(eq+1);map[k]=v;}
  return map;
 }
 /// <summary>The entries that differ, "key: host value | guest value", at most <paramref name="max"/>.</summary>
 public static List<string> Diff(string host,string guest,int max=40){
  var h=Lines(host);var g=Lines(guest);var result=new List<string>();int total=0;
  foreach(var key in h.Keys.Union(g.Keys).OrderBy(k=>k,StringComparer.Ordinal)){
   h.TryGetValue(key,out var hv);g.TryGetValue(key,out var gv);
   if(hv==gv)continue;total++;
   if(result.Count<max)result.Add(key+": host "+(hv??"(none)")+" | guest "+(gv??"(none)"));
  }
  if(total>result.Count)result.Add("… and "+(total-result.Count)+" more");
  return result;
 }
}
}
