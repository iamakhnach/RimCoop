using System;
using System.Collections.Generic;
using System.IO;
namespace RimCoop.Core {
public sealed class ResearchProjectView {public string Category="",CategoryLabel="";public bool Active;public string Def="",Label="",Reason="";public float Progress,Cost;public bool Available,Finished;}
public sealed class ResearchCompletionView {public string Key="",Project="",Label="";}
public sealed class ResearchState {public List<ResearchCompletionView> Completions=new List<ResearchCompletionView>();public string Scope="",Current="";public int Tick;public List<ResearchProjectView> Projects=new List<ResearchProjectView>();}
public static class ResearchWire {
 public static void Validate(ResearchState s){
  if(s.Scope==null||s.Scope.Length!=32||s.Tick<0||s.Projects.Count>2048)throw new InvalidDataException("Invalid research state");
  var active=new HashSet<string>();var ids=new HashSet<string>();bool current=s.Current=="";
  foreach(var p in s.Projects){if(p.Category==null||p.Category.Length>128||p.CategoryLabel==null||p.CategoryLabel.Length>256||p.Active&&(p.Finished||!active.Add(p.Category))||string.IsNullOrEmpty(p.Def)||p.Def.Length>128||p.Label==null||p.Label.Length>256||p.Reason==null||p.Reason.Length>256||!ids.Add(p.Def)||float.IsNaN(p.Progress)||float.IsInfinity(p.Progress)||p.Progress<0||float.IsNaN(p.Cost)||float.IsInfinity(p.Cost)||p.Cost<=0||p.Available&&p.Finished)throw new InvalidDataException("Invalid research project");if(p.Def==s.Current){if(p.Finished)throw new InvalidDataException("Completed current project");current=true;}}
  if(!current)throw new InvalidDataException("Unknown current research");if(s.Completions.Count>32)throw new InvalidDataException("Too many research completions");var keys=new HashSet<string>();foreach(var c in s.Completions)if(c.Key==null||c.Key.Length!=32||!keys.Add(c.Key)||c.Project==null||!ids.Contains(c.Project)||c.Label==null||c.Label.Length>256)throw new InvalidDataException("Invalid research completion");
 }
 public static byte[] Encode(ResearchState s){Validate(s);var data=Wire.Payload(w=>{Wire.Text(w,s.Scope);Wire.Text(w,s.Current);w.Write(s.Tick);w.Write(s.Projects.Count);foreach(var p in s.Projects){Wire.Text(w,p.Def);Wire.Text(w,p.Label);Wire.Text(w,p.Reason);w.Write(p.Progress);w.Write(p.Cost);w.Write(p.Available);w.Write(p.Finished);Wire.Text(w,p.Category);Wire.Text(w,p.CategoryLabel);w.Write(p.Active);}w.Write(s.Completions.Count);foreach(var c in s.Completions){Wire.Text(w,c.Key);Wire.Text(w,c.Project);Wire.Text(w,c.Label);}});if(data.Length>Wire.MaxFrame-17)throw new InvalidDataException("Research frame too large");return data;}
 public static ResearchState Decode(byte[] data)=>Wire.Decode(data,r=>{var s=new ResearchState{Scope=Wire.Text(r),Current=Wire.Text(r),Tick=r.ReadInt32()};int n=r.ReadInt32();if(n<0||n>2048)throw new InvalidDataException("Too many research projects");for(int i=0;i<n;i++)s.Projects.Add(new ResearchProjectView{Def=Wire.Text(r),Label=Wire.Text(r),Reason=Wire.Text(r),Progress=r.ReadSingle(),Cost=r.ReadSingle(),Available=r.ReadBoolean(),Finished=r.ReadBoolean(),Category=Wire.Text(r),CategoryLabel=Wire.Text(r),Active=r.ReadBoolean()});n=r.ReadInt32();if(n<0||n>32)throw new InvalidDataException("Too many research completions");for(int i=0;i<n;i++)s.Completions.Add(new ResearchCompletionView{Key=Wire.Text(r),Project=Wire.Text(r),Label=Wire.Text(r)});Validate(s);return s;});
}
}
