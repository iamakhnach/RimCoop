using System;
using System.IO;
using System.Security.Cryptography;

namespace RimCoop.Core {
// Bounded transport for a serialized RimWorld game checkpoint. The receiver
// exposes bytes only after the complete ordered transfer passes SHA-256.
public static class GameCheckpointWire {
 // Checkpoints travel gzip-compressed: a RimWorld save is XML and shrinks about tenfold, which is
 // most of a join or resync on a real connection. Unpack accepts plain saves too.
 public static byte[] Pack(byte[] data){
  using(var output=new MemoryStream(data.Length/6+1024)){
   using(var gzip=new System.IO.Compression.GZipStream(output,System.IO.Compression.CompressionLevel.Fastest,true))gzip.Write(data,0,data.Length);
   return output.ToArray();
  }
 }
 public static bool IsPacked(byte[] data)=>data!=null&&data.Length>2&&data[0]==0x1f&&data[1]==0x8b;
 public static byte[] Unpack(byte[] data){
  if(!IsPacked(data))return data;
  // The last four bytes of a gzip say how long the text is: the buffer is made once and handed out without a copy.
  long told=data.Length<18?0:BitConverter.ToUInt32(data,data.Length-4);
  if(told>MaxBytes)throw new InvalidDataException("Checkpoint exceeds the size limit when unpacked");
  using(var input=new MemoryStream(data))using(var gzip=new System.IO.Compression.GZipStream(input,System.IO.Compression.CompressionMode.Decompress)){
   var result=new byte[told];int at=0,read;
   while(at<result.Length&&(read=gzip.Read(result,at,result.Length-at))>0)at+=read;
   if(at!=result.Length||gzip.ReadByte()!=-1)throw new InvalidDataException("Damaged compressed checkpoint");
   return result;
  }
 }
 public const int MaxBytes=256*1024*1024,ChunkBytes=768*1024;
 public static System.Collections.Generic.List<Frame> Encode(long revision,byte[] data){var frames=new System.Collections.Generic.List<Frame>{Begin(revision,data)};for(int offset=0;offset<data.Length;offset+=ChunkBytes){int count=Math.Min(ChunkBytes,data.Length-offset);var chunk=new byte[count];Buffer.BlockCopy(data,offset,chunk,0,count);frames.Add(Chunk(revision,offset,chunk));}frames.Add(End(revision));return frames;}
 public static Frame Begin(long revision,byte[] data){
  if(revision<1||data==null||data.Length==0||data.Length>MaxBytes)throw new InvalidDataException("Invalid game checkpoint");
  byte[] hash;using(var sha=SHA256.Create())hash=sha.ComputeHash(data);
  return new Frame{Kind=Kind.GameStateBegin,Payload=Wire.Payload(w=>{w.Write(revision);w.Write(data.Length);w.Write(hash);})};
 }
 public static Frame Chunk(long revision,int offset,byte[] data){
  if(revision<1||offset<0||data==null||data.Length==0||data.Length>ChunkBytes)throw new InvalidDataException("Invalid game checkpoint chunk");
  return new Frame{Kind=Kind.GameStateChunk,Payload=Wire.Payload(w=>{w.Write(revision);w.Write(offset);w.Write(data.Length);w.Write(data);})};
 }
 public static Frame End(long revision)=>new Frame{Kind=Kind.GameStateEnd,Payload=Wire.Payload(w=>w.Write(revision))};
}

public sealed class GameCheckpointReceiver {
 long revision;int expected;byte[]? hash;MemoryStream? buffer;
 /// <summary>The revision of the last checkpoint received whole.</summary>
 public long LastRevision{get;private set;}
 public bool Active=>buffer!=null;
 public int Received=>buffer==null?0:checked((int)buffer.Length);
 /// <summary>The size of the checkpoint being received (0 when none is).</summary>
 public int Expected=>buffer==null?0:expected;
 public void Reset(){ClearTransfer();LastRevision=0;}
 void ClearTransfer(){buffer?.Dispose();buffer=null;hash=null;expected=0;revision=0;}
 public byte[]? Accept(Frame frame){
  if(frame.Kind==Kind.GameStateBegin){
   if(Active)throw new InvalidDataException("Previous game checkpoint transfer is incomplete");
   Wire.Decode(frame.Payload,r=>{revision=r.ReadInt64();expected=r.ReadInt32();hash=r.ReadBytes(32);if(revision<=LastRevision||expected<1||expected>GameCheckpointWire.MaxBytes||hash.Length!=32)throw new InvalidDataException("Invalid game checkpoint header");return true;});buffer=new MemoryStream(expected);return null;
  }
  if(buffer==null||hash==null)throw new InvalidDataException("Game checkpoint has no header");
  if(frame.Kind==Kind.GameStateChunk){Wire.Decode(frame.Payload,r=>{long id=r.ReadInt64();int offset=r.ReadInt32(),length=r.ReadInt32();if(id!=revision||offset!=buffer.Length||length<1||length>GameCheckpointWire.ChunkBytes||length>expected-offset)throw new InvalidDataException("Invalid game checkpoint chunk");byte[] bytes=r.ReadBytes(length);if(bytes.Length!=length)throw new EndOfStreamException();buffer.Write(bytes,0,bytes.Length);return true;});return null;}
  if(frame.Kind!=Kind.GameStateEnd)throw new InvalidDataException("Unexpected game checkpoint frame");
  long ending=Wire.Decode(frame.Payload,r=>r.ReadInt64());if(ending!=revision||buffer.Length!=expected)throw new InvalidDataException("Incomplete game checkpoint");byte[] result=buffer.ToArray();byte[] actual;using(var sha=SHA256.Create())actual=sha.ComputeHash(result);if(!Equal(hash,actual)){ClearTransfer();throw new InvalidDataException("Game checkpoint checksum mismatch");}LastRevision=revision;ClearTransfer();return result;
 }
 static bool Equal(byte[] a,byte[] b){if(a.Length!=b.Length)return false;int diff=0;for(int i=0;i<a.Length;i++)diff|=a[i]^b[i];return diff==0;}
}
}
