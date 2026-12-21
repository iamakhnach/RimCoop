using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RimCoop.Core {
public sealed class AssignmentDefView {public string Def="",Label="";}
public sealed class WorkerView {public int Id;public string Name="";public byte[] Priorities=Array.Empty<byte>();public bool[] Disabled=Array.Empty<bool>();public string[] Hours=Array.Empty<string>();}
public sealed class WorkState {public string Scope="",Map="";public int Tick;public bool Manual;public List<AssignmentDefView> Work=new List<AssignmentDefView>(),Times=new List<AssignmentDefView>();public List<WorkerView> Pawns=new List<WorkerView>();}
public static class WorkWire {
 public static void Validate(WorkState state){
  if(state.Scope.Length!=32||string.IsNullOrEmpty(state.Map)||state.Map.Length>128||state.Tick<0||state.Work.Count>128||state.Times.Count<1||state.Times.Count>32||state.Pawns.Count>256)throw new InvalidDataException("Invalid work state");
  foreach(var list in new[]{state.Work,state.Times}){var ids=new HashSet<string>();foreach(var d in list)if(string.IsNullOrEmpty(d.Def)||d.Def.Length>128||d.Label==null||d.Label.Length>256||!ids.Add(d.Def))throw new InvalidDataException("Invalid assignment definition");}
  var times=new HashSet<string>(state.Times.Select(t=>t.Def));var pawns=new HashSet<int>();
  foreach(var p in state.Pawns){if(p.Id<1||!pawns.Add(p.Id)||p.Name==null||p.Name.Length>256||p.Priorities.Length!=state.Work.Count||p.Disabled.Length!=state.Work.Count||p.Hours.Length!=24||p.Priorities.Any(v=>v>4)||p.Hours.Any(h=>!times.Contains(h)))throw new InvalidDataException("Invalid worker assignments");for(int i=0;i<p.Priorities.Length;i++)if(p.Disabled[i]&&p.Priorities[i]!=0)throw new InvalidDataException("Disabled work has priority");}
 }
 static void WriteDefs(BinaryWriter w,List<AssignmentDefView> defs){w.Write(defs.Count);foreach(var d in defs){Wire.Text(w,d.Def);Wire.Text(w,d.Label);}}
 static List<AssignmentDefView> ReadDefs(BinaryReader r,int max){int n=r.ReadInt32();if(n<0||n>max)throw new InvalidDataException("Too many assignment definitions");var defs=new List<AssignmentDefView>();for(int i=0;i<n;i++)defs.Add(new AssignmentDefView{Def=Wire.Text(r),Label=Wire.Text(r)});return defs;}
 public static byte[] Encode(WorkState state){Validate(state);var data=Wire.Payload(w=>{Wire.Text(w,state.Scope);Wire.Text(w,state.Map);w.Write(state.Tick);w.Write(state.Manual);WriteDefs(w,state.Work);WriteDefs(w,state.Times);w.Write(state.Pawns.Count);foreach(var p in state.Pawns){w.Write(p.Id);Wire.Text(w,p.Name);for(int i=0;i<state.Work.Count;i++){w.Write(p.Priorities[i]);w.Write(p.Disabled[i]);}foreach(string h in p.Hours)Wire.Text(w,h);}});if(data.Length>Wire.MaxFrame-17)throw new InvalidDataException("Work state exceeds frame budget");return data;}
 public static WorkState Decode(byte[] data)=>Wire.Decode(data,r=>{var state=new WorkState{Scope=Wire.Text(r),Map=Wire.Text(r),Tick=r.ReadInt32(),Manual=r.ReadBoolean(),Work=ReadDefs(r,128),Times=ReadDefs(r,32)};int n=r.ReadInt32();if(n<0||n>256)throw new InvalidDataException("Too many workers");for(int j=0;j<n;j++){var p=new WorkerView{Id=r.ReadInt32(),Name=Wire.Text(r),Priorities=new byte[state.Work.Count],Disabled=new bool[state.Work.Count],Hours=new string[24]};for(int i=0;i<state.Work.Count;i++){p.Priorities[i]=r.ReadByte();p.Disabled[i]=r.ReadBoolean();}for(int h=0;h<24;h++)p.Hours[h]=Wire.Text(r);state.Pawns.Add(p);}Validate(state);return state;});
}
}
