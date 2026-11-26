using System;
using System.Collections.Concurrent;
using System.IO;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;

namespace RimCoop.Core {
// Socket workers only handle DTOs. No Verse/Unity access outside the game thread.
public sealed class Peer : IDisposable {
 readonly Stream stream; readonly Action close;
 readonly ConcurrentQueue<Frame> incoming=new ConcurrentQueue<Frame>(), outgoing=new ConcurrentQueue<Frame>();
 readonly AutoResetEvent signal=new AutoResetEvent(false), incomingSpace=new AutoResetEvent(false);
 long sent, received; int closed; public string Error {get;private set;}="";
 public bool Connected=>Volatile.Read(ref closed)==0;
 public Peer(TcpClient socket,long sent=1,long received=1):this(socket.GetStream(),socket.Close,sent,received) {
  socket.NoDelay=true;socket.ReceiveTimeout=30000;socket.SendTimeout=5000;
 }
 /// <summary>A connection over any ordered, reliable byte stream (TCP, Steam P2P). The handshake is already done.</summary>
 public Peer(Stream stream,Action close,long sent=1,long received=1) {
  this.stream=stream;this.close=close;this.sent=sent;this.received=received;
  if(stream.CanTimeout){try{stream.ReadTimeout=30000;}catch(InvalidOperationException){}}
  new Thread(ReadLoop){IsBackground=true,Name="RimCoop reader"}.Start();
  new Thread(WriteLoop){IsBackground=true,Name="RimCoop writer"}.Start();
 }
 // Upper bound of queued frames before the receiver is declared too slow. Lockstep sends up to
 // eight Step frames per rendered frame plus feeds; 32 disconnected guests on ordinary bursts.
 public const int MaxOutgoing=1024;
 public int OutgoingCount=>outgoing.Count;
 public bool Poll(out Frame frame){bool found=incoming.TryDequeue(out frame!);if(found)incomingSpace.Set();return found;}
 public void Send(Kind kind,byte[] payload) {
  if(!Connected)return;
  lock(outgoing){if(outgoing.Count>=MaxOutgoing){Fail("Slow receiver");return;}outgoing.Enqueue(new Frame{Kind=kind,Sequence=++sent,Payload=payload});}signal.Set();
 }
 void ReadLoop(){try{while(Connected){
  // Stop reading when the game thread is busy; TCP supplies bounded backpressure.
  var stalled=Stopwatch.StartNew();
  while(Connected&&incoming.Count>=128){if(stalled.ElapsedMilliseconds>=30000)throw new IOException("Incoming queue stalled");incomingSpace.WaitOne(250);}
  if(!Connected)break;
  var f=Wire.Read(stream);Interlocked.Add(ref bytesReceived,f.Payload.Length+16);Interlocked.Exchange(ref lastFrameTick,Stopwatch.GetTimestamp());if(f.Sequence!=received+1)throw new InvalidDataException("Out-of-order or duplicate message");received=f.Sequence;incoming.Enqueue(f);
 }}catch(Exception e){Fail(e.Message);}}
 // Keepalive from the writer thread itself: the game's main thread stops for whole seconds while a
 // colony is saved or loaded, and the other side's 30 s receive timeout must not read that as a broken
 // connection. Both sides already accept and ignore empty Ping frames.
 public static int KeepAliveMs=4000;
 public long BytesSent=>Interlocked.Read(ref bytesSent);
 /// <summary>Milliseconds since the reader last got a whole frame (a heartbeat counts), measured on the reader's own thread so a busy game thread does not hide it.</summary>
 public long MsSinceLastFrame=>(Stopwatch.GetTimestamp()-Interlocked.Read(ref lastFrameTick))*1000/Stopwatch.Frequency;
 long lastFrameTick=Stopwatch.GetTimestamp();
 /// <summary>How long the reader waits for any data before the connection counts as dead.</summary>
 public int ReadTimeoutMs{get;private set;}=30000;
 public void SetReadTimeout(int ms){ReadTimeoutMs=ms;if(stream.CanTimeout){try{stream.ReadTimeout=ms;}catch(InvalidOperationException){}}}
 public long BytesReceived=>Interlocked.Read(ref bytesReceived);
 long bytesSent,bytesReceived;
 void WriteLoop(){try{var idle=Stopwatch.StartNew();while(Connected){
  while(outgoing.TryDequeue(out var f)){Wire.Write(stream,f);Interlocked.Add(ref bytesSent,f.Payload.Length+16);idle.Restart();}
  if(idle.ElapsedMilliseconds>=KeepAliveMs){idle.Restart();Send(Kind.Ping,Array.Empty<byte>());continue;}
  signal.WaitOne(Math.Min(1000,KeepAliveMs));
 }}catch(Exception e){Fail(e.Message);}}
 void Fail(string reason){Error=reason;Dispose();}
 public void Dispose(){if(Interlocked.Exchange(ref closed,1)!=0)return;try{close();}catch{}signal.Set();incomingSpace.Set();}
}
public sealed class Listener : IDisposable {
 readonly System.Net.Sockets.TcpListener listener;
 readonly ConcurrentQueue<Peer> accepted=new ConcurrentQueue<Peer>();
 readonly string token,fingerprint; int closed;
 public Listener(string address,int port,string token,string fingerprint) {
  this.token=token;this.fingerprint=fingerprint;
  listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Parse(address),port);listener.Start(8);
  new Thread(AcceptLoop){IsBackground=true,Name="RimCoop accept"}.Start();
 }
 void AcceptLoop(){while(Volatile.Read(ref closed)==0){TcpClient? c=null;try{
  c=listener.AcceptTcpClient();c.ReceiveTimeout=5000;c.SendTimeout=5000;var s=c.GetStream();
  if(!Admit(s)){Thread.Sleep(500);c.Close();c=null;continue;}
  var p=new Peer(c);c=null;if(Volatile.Read(ref closed)!=0||accepted.Count>=8)p.Dispose();else accepted.Enqueue(p);
 }catch{c?.Close();}}}
 public bool Poll(out Peer p)=>accepted.TryDequeue(out p!);
 /// <summary>A guest that passed the same handshake over another transport (Steam).</summary>
 public bool Adopt(Peer p){if(Volatile.Read(ref closed)!=0||accepted.Count>=8){p.Dispose();return false;}accepted.Enqueue(p);return true;}
 public string Token=>token;public string Fingerprint=>fingerprint;
 /// <summary>The host's mod list (ModListWire), sent with a "mods" refusal so the guest can see and fix what differs.</summary>
 public byte[] ModList=Array.Empty<byte>();
 /// <summary>The host's RimCoop version text, sent with a "protocol" refusal.</summary>
 public string RimCoopVersion="";
 /// <summary>Joins this host refused (refusal codes), for telling the host.</summary>
 public readonly ConcurrentQueue<string> Refused=new ConcurrentQueue<string>();
 /// <summary>Mod lists of guests refused for their mods (ModListWire; empty when the guest did not send one).</summary>
 public readonly ConcurrentQueue<byte[]> RefusedModLists=new ConcurrentQueue<byte[]>();
 /// <summary>
 /// Reads the guest's handshake from <paramref name="s"/> and answers it: Welcome when the room code and the
 /// mod list match, else a refusal the guest can explain (with the host's mod list, or its RimCoop version).
 /// Also used for Steam connections.
 /// </summary>
 public bool Admit(Stream s){
  string code;string detail="";byte[]? extra=null;
  try{var hello=Wire.Read(s);Wire.CheckHello(hello,token,fingerprint);Wire.Write(s,new Frame{Kind=Kind.Welcome,Sequence=1,Payload=Wire.Payload(w=>Wire.Text(w,"Accepted"))});return true;}
  catch(ProtocolMismatchException e){code=Wire.RefuseProtocol;detail=Wire.Version+"|"+RimCoopVersion+"|"+e.Remote;}
  catch(JoinRefusedException e){code=e.Code;if(code==Wire.RefuseMods){extra=ModList;RefusedModLists.Enqueue(e.Extra);}}
  Refused.Enqueue(code);
  try{Wire.Write(s,new Frame{Kind=Kind.Error,Sequence=1,Payload=Wire.Refusal(code,detail,extra)});}catch{}
  return false;
 }
 public static Peer Connect(string address,int port,string token,string fingerprint){
  var c=new TcpClient();try{
   var task=c.ConnectAsync(address,port);if(!task.Wait(5000))throw new IOException("Connection timeout");
   c.ReceiveTimeout=5000;c.SendTimeout=5000;var s=c.GetStream();
   Wire.Write(s,new Frame{Kind=Kind.Hello,Sequence=1,Payload=Wire.Hello(token,fingerprint)});
   var reply=Wire.Read(s);if(reply.Kind==Kind.Error&&reply.Sequence==1)throw Wire.ReadRefusal(reply.Payload);if(reply.Kind!=Kind.Welcome||reply.Sequence!=1)throw new JoinRefusedException(Wire.RefuseHandshake,"",Array.Empty<byte>());return new Peer(c);
  }catch{c.Close();throw;}
 }
 public void Dispose(){if(Interlocked.Exchange(ref closed,1)!=0)return;listener.Stop();while(accepted.TryDequeue(out var p))p.Dispose();}
}
}
