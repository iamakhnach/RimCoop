using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RimCoop.Core {
public enum ActionKind:byte{Speed=1,Draft=2,Move=3,Build=4,Cancel=5,Attack=6,Stop=7,Designate=8,Zone=9,Work=10,Schedule=11,WorkMode=12,Research=13,Bill=14,Area=15,PawnPolicy=16,ScheduleBatch=17,PawnCare=18,PolicyEdit=19,Building=20,Info=21,World=22,DesignateMany=23,BuildMany=24,FloatOption=25,Designator=26,SaveSync=27,Edit=28,Gizmo=29,Dialog=30,Ability=31,PawnDraft=32}
public sealed class Intent {
 public string Scope="",Map="",Def="",Stuff="",Option="";public long Id;public ActionKind Action;public int Pawn,X,Z,Value,Target,X2,Z2;
 /// <summary>The player held the "queue order" key: the order joins the pawn's queue instead of replacing its job.</summary>
 public bool Queued;
}
public sealed class Outcome {
 public long Id;public bool Accepted,Replayed;
 public bool ProtocolViolation;public string Reason="",Scope="";public int Tick;
}
public static class IntentWire {
 /// <summary>Whether every text of the command fits in a message; a command that does not must not be sent or queued.</summary>
 public static bool Fits(Intent c)=>Wire.TextBytes(c.Map)<=Wire.MaxTextBytes&&Wire.TextBytes(c.Def)<=Wire.MaxTextBytes&&Wire.TextBytes(c.Stuff)<=Wire.MaxTextBytes&&Wire.TextBytes(c.Option)<=Wire.MaxTextBytes;
 public static byte[] Encode(Intent c)=>Wire.Payload(w=>{Wire.Text(w,c.Scope);w.Write(c.Id);w.Write((byte)c.Action);Wire.Text(w,c.Map);w.Write(c.Pawn);w.Write(c.X);w.Write(c.Z);w.Write(c.Value);Wire.Text(w,c.Def);Wire.Text(w,c.Stuff);w.Write(c.Target);w.Write(c.X2);w.Write(c.Z2);Wire.Text(w,c.Option);w.Write(c.Queued);});
 public static Intent Decode(byte[] data)=>Wire.Decode(data,r=>{
  var c=new Intent{Scope=Wire.Text(r),Id=r.ReadInt64(),Action=(ActionKind)r.ReadByte(),Map=Wire.Text(r),Pawn=r.ReadInt32(),X=r.ReadInt32(),Z=r.ReadInt32(),Value=r.ReadInt32(),Def=Wire.Text(r),Stuff=Wire.Text(r),Target=r.ReadInt32(),X2=r.ReadInt32(),Z2=r.ReadInt32(),Option=Wire.Text(r),Queued=r.ReadBoolean()};
  if(c.Id<1||c.Scope.Length!=32||!Enum.IsDefined(typeof(ActionKind),c.Action))throw new InvalidDataException("Invalid command envelope");return c;
 });
 public static byte[] Encode(Outcome o)=>Wire.Payload(w=>{if(o.Id<1||o.Scope.Length!=32)throw new InvalidDataException("Invalid result scope");w.Write(o.Id);w.Write(o.Accepted);w.Write(o.Replayed);Wire.Text(w,o.Reason);w.Write(o.Tick);Wire.Text(w,o.Scope);});
 public static Outcome Result(byte[] data)=>Wire.Decode(data,r=>{var result=new Outcome{Id=r.ReadInt64(),Accepted=r.ReadBoolean(),Replayed=r.ReadBoolean(),Reason=Wire.Text(r),Tick=r.ReadInt32(),Scope=Wire.Text(r)};if(result.Id<1||result.Scope.Length!=32)throw new InvalidDataException("Invalid result scope");return result;});
}
// Connection-scoped, ordered, bounded deduplication. Rejected attempts are cached as well.
public sealed class CommandLedger {
 public string Scope{get;} readonly int limit;long highest;
 readonly Dictionary<long,Tuple<byte[],Outcome>> results=new Dictionary<long,Tuple<byte[],Outcome>>();readonly Queue<long> order=new Queue<long>();
 public CommandLedger(string scope,int limit=64){if(scope.Length!=32||limit<1)throw new ArgumentException("Invalid ledger");Scope=scope;this.limit=limit;}
 /// <summary>Replace a cached admission with the actual outcome of its queued execution.</summary>
 public void Complete(Outcome outcome) {
  if (outcome.Scope != Scope || !results.TryGetValue(outcome.Id, out var admission) || !admission.Item2.Accepted) return;
  results[outcome.Id] = Tuple.Create(admission.Item1, outcome);
 }
 public Outcome Execute(Intent c,bool allowed,int tick,Func<Intent,string?> apply){
  var denied=new Outcome{Scope=c.Scope,Id=c.Id,Tick=tick,Reason="Rejected"};
  if(c.Scope!=Scope){denied.Reason="Expired connection; reconnect and issue a new command";return denied;}
  var bytes=IntentWire.Encode(c);
  if(results.TryGetValue(c.Id,out var cached)){
   if(!cached.Item1.SequenceEqual(bytes)){denied.Reason="Command ID reused with different content";denied.ProtocolViolation=true;return denied;}
   var old=cached.Item2;return new Outcome{Scope=old.Scope,Id=old.Id,Tick=old.Tick,Accepted=old.Accepted,Reason=old.Reason,Replayed=true};
  }
  if(c.Id<1||c.Id<=highest){denied.Reason="Command ID expired or out of order";return denied;}
  highest=c.Id;string? reason;
  if(!allowed)reason="Host has not allowed this control";
  else {try{reason=apply(c);}catch{reason="Command execution failed";}}
  var outcome=new Outcome{Scope=c.Scope,Id=c.Id,Tick=tick,Accepted=reason==null,Reason=reason??"Applied"};
  results.Add(c.Id,Tuple.Create(bytes,outcome));order.Enqueue(c.Id);while(order.Count>limit)results.Remove(order.Dequeue());return outcome;
 }
}
}
