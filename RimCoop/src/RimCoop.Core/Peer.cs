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
 long sent, received; int closed, closing; public string Error {get;private set;}="";
 public bool Connected=>Volatile.Read(ref closed)==0;
 public Peer(TcpClient socket,long sent=1,long received=1):this(socket,socket.GetStream(),sent,received) {}
 /// <summary>A TCP connection read and written through <paramref name="stream"/> (the encrypted layer).</summary>
 public Peer(TcpClient socket,Stream stream,long sent=1,long received=1):this(stream,socket.Close,sent,received) {
  socket.NoDelay=true;socket.ReceiveTimeout=30000;socket.SendTimeout=5000;
 }
 /// <summary>A connection over any ordered, reliable byte stream (TCP, Steam P2P). The handshake is already done.</summary>
 public Peer(Stream stream,Action close,long sent=1,long received=1) {
  this.stream=stream;this.close=close;this.sent=sent;this.received=received;
  if(stream.CanTimeout){try{stream.ReadTimeout=30000;}catch(InvalidOperationException){}}
  new Thread(ReadLoop){IsBackground=true,Name="RimCoop reader"}.Start();
  new Thread(WriteLoop){IsBackground=true,Name="RimCoop writer"}.Start();
 }
 // Cap memory independently from the number of frames. Checkpoints already send in chunks.
 public const int MaxOutgoing=1024;
 public const int MaxQueuedBytes=16*1024*1024;
 int outgoingBytes,incomingBytes;
 public int OutgoingCount=>outgoing.Count;
 public int QueueBytes=>Volatile.Read(ref outgoingBytes)+Volatile.Read(ref incomingBytes);
 public bool Poll(out Frame frame) {
  if(!incoming.TryDequeue(out frame!))return false;
  Interlocked.Add(ref incomingBytes,-(frame.Payload.Length+21));
  incomingSpace.Set();
  return true;
 }
 public void Send(Kind kind,byte[] payload) {
  lock(outgoing) {
   if(!Connected||Volatile.Read(ref closing)!=0)return;
   if(payload.Length>Wire.MaxFrame-17){Fail("Frame too large");return;}
   int bytes=payload.Length+21;
   if(outgoing.Count>=MaxOutgoing||bytes>MaxQueuedBytes-Volatile.Read(ref outgoingBytes)){Fail("Slow receiver");return;}
   Interlocked.Add(ref outgoingBytes,bytes);
   outgoing.Enqueue(new Frame{Kind=kind,Sequence=++sent,Payload=payload});
  }
  signal.Set();
 }
 /// <summary>A last message: the connection closes once it is written. <see cref="Dispose"/> right after
 /// <see cref="Send"/> closes it before the writer thread has taken the message.</summary>
 public void SendAndClose(Kind kind,byte[] payload){Send(kind,payload);Volatile.Write(ref closing,1);signal.Set();}
 // Cursors, pointers and the lobby picture are sent again and again, and only the newest matters. While the game thread
 // does not read (a colony is loading) they must not fill the queue: a full queue closes the connection.
 const int MaxWaitingState=64;
 static bool Replaceable(Frame f)=>f.Kind==Kind.Cursor||f.Kind==Kind.Cursors||f.Kind==Kind.LobbyState;
 void ReadLoop(){try{while(Connected){
  // Stop reading when the game thread is busy; TCP supplies bounded backpressure.
  var stalled=Stopwatch.StartNew();
  while(Connected&&(incoming.Count>=128||Volatile.Read(ref incomingBytes)>MaxQueuedBytes-Wire.MaxFrame-4)){if(stalled.ElapsedMilliseconds>=30000)throw new IOException("Incoming queue stalled");incomingSpace.WaitOne(250);}
  if(!Connected)break;
  var f=Wire.Read(stream);Interlocked.Add(ref bytesReceived,f.Payload.Length+21);Interlocked.Exchange(ref lastFrameTick,Stopwatch.GetTimestamp());if(f.Sequence!=received+1)throw new InvalidDataException("Out-of-order or duplicate message");received=f.Sequence;
  if (!HandleProbe(f) && !(incoming.Count>=MaxWaitingState && Replaceable(f))) { Interlocked.Add(ref incomingBytes,f.Payload.Length+21); incoming.Enqueue(f); }
 }}catch(Exception e){Fail(e.Message);}}
 // The transport heartbeat runs independently of the simulation and also keeps idle connections alive.
 public static int KeepAliveMs=4000;
 const byte ProbeRequest = 1, ProbeReply = 2;
 const int ProbeTimeoutMs = 15000;
 long pendingProbe, lastProbeReply;
 int probeRoundTripMs, jitterMs, probesAnswered, probesTimedOut;
 long lastRateSample = Stopwatch.GetTimestamp(), previousSentBytes, previousReceivedBytes;
 int sendBytesPerSecond, receiveBytesPerSecond;
 public int IncomingCount => incoming.Count;
 public int TransportRttMs {
  get {
   long receivedAt = Interlocked.Read(ref lastProbeReply);
   return receivedAt != 0 && ElapsedMs(receivedAt) <= ProbeTimeoutMs ? Volatile.Read(ref probeRoundTripMs) : 0;
  }
 }

 /// <summary>
 /// The round trip of the link alone: the shortest of the recent probes (0 when unknown). A probe waits behind the
 /// steps the other side has not read yet, so <see cref="TransportRttMs"/> grows with its backlog; pacing that
 /// excused that growth as network delay never slowed down for a guest that could not keep up.
 /// </summary>
 public int BaseRttMs => TransportRttMs == 0 ? 0 : baseRtt.Value;
 readonly RecentMinimum baseRtt = new RecentMinimum(16);

 static long ElapsedMs(long timestamp) => (Stopwatch.GetTimestamp() - timestamp) * 1000 / Stopwatch.Frequency;

 bool HandleProbe(Frame frame) {
  if (frame.Kind != Kind.Ping || frame.Payload.Length == 0) return false;
  byte[] data = frame.Payload;
  if (data.Length != 9) throw new InvalidDataException("Invalid transport probe");
  long stamp = BitConverter.ToInt64(data, 1);
  if (data[0] == ProbeRequest) {
   data[0] = ProbeReply;
   Send(Kind.Ping, data);
  } else if (data[0] == ProbeReply) {
   if (stamp != 0 && Interlocked.CompareExchange(ref pendingProbe, 0, stamp) == stamp) {
    long elapsed = ElapsedMs(stamp);
    if (elapsed <= ProbeTimeoutMs) {
     int sample = (int)Math.Max(1, elapsed);
     int previous = Volatile.Read(ref probeRoundTripMs);
     if (previous > 0) Volatile.Write(ref jitterMs, (3 * jitterMs + Math.Abs(sample - previous) + 2) / 4);
     Volatile.Write(ref probeRoundTripMs, sample);
     baseRtt.Add(sample);
     Interlocked.Exchange(ref lastProbeReply, Stopwatch.GetTimestamp());
     Interlocked.Increment(ref probesAnswered);
    } else Interlocked.Increment(ref probesTimedOut);
   }
  } else throw new InvalidDataException("Invalid transport probe");
  return true;
 }

 void QueueProbe() {
  long pending = Interlocked.Read(ref pendingProbe);
  if (pending != 0) {
   if (ElapsedMs(pending) <= ProbeTimeoutMs) return;
   if (Interlocked.CompareExchange(ref pendingProbe, 0, pending) == pending) Interlocked.Increment(ref probesTimedOut);
  }
  Send(Kind.Ping, new byte[9] { ProbeRequest, 0, 0, 0, 0, 0, 0, 0, 0 });
 }
 public LinkStats MeasureLink(int stepAckMs = 0, int tickBacklog = 0) => new LinkStats {
  PingMs = TransportRttMs,
  JitterMs = Volatile.Read(ref jitterMs),
  StepAckMs = stepAckMs,
  TickBacklog = tickBacklog,
  SendBytesPerSecond = Volatile.Read(ref sendBytesPerSecond),
  ReceiveBytesPerSecond = Volatile.Read(ref receiveBytesPerSecond),
  ProbesAnswered = Volatile.Read(ref probesAnswered),
  ProbesTimedOut = Volatile.Read(ref probesTimedOut),
  OutgoingFrames = OutgoingCount,
  IncomingFrames = IncomingCount,
 };

 void SampleTransferRate() {
  long elapsed = ElapsedMs(lastRateSample);
  if (elapsed < 1000) return;
  long tx = BytesSent, rx = BytesReceived;
  Volatile.Write(ref sendBytesPerSecond, (int)Math.Min(int.MaxValue, (tx - previousSentBytes) * 1000 / elapsed));
  Volatile.Write(ref receiveBytesPerSecond, (int)Math.Min(int.MaxValue, (rx - previousReceivedBytes) * 1000 / elapsed));
  previousSentBytes = tx;
  previousReceivedBytes = rx;
  lastRateSample = Stopwatch.GetTimestamp();
 }

 /// <summary>The permanent key this guest gave when it joined (host side; "" when it gave none).</summary>
 public string GuestKey="";
 /// <summary>Where the guest came from (host side): the address, or "steam:&lt;id&gt;".</summary>
 public string Source="";
 public long BytesSent=>Interlocked.Read(ref bytesSent);
 /// <summary>Milliseconds since the reader last got a whole frame (a heartbeat counts), measured on the reader's own thread so a busy game thread does not hide it.</summary>
 public long MsSinceLastFrame=>(Stopwatch.GetTimestamp()-Interlocked.Read(ref lastFrameTick))*1000/Stopwatch.Frequency;
 long lastFrameTick=Stopwatch.GetTimestamp();
 /// <summary>How long the reader waits for any data before the connection counts as dead.</summary>
 public int ReadTimeoutMs{get;private set;}=30000;
 public void SetReadTimeout(int ms){ReadTimeoutMs=ms;if(stream.CanTimeout){try{stream.ReadTimeout=ms;}catch(InvalidOperationException){}}}
 public long BytesReceived=>Interlocked.Read(ref bytesReceived);
 long bytesSent,bytesReceived;
 void WriteLoop() {
  try {
   var probeTimer = Stopwatch.StartNew();
   var idle = Stopwatch.StartNew();
   while (Connected) {
    if (probeTimer.ElapsedMilliseconds >= KeepAliveMs) { QueueProbe(); probeTimer.Restart(); }
    if (idle.ElapsedMilliseconds >= KeepAliveMs) Send(Kind.Ping, Array.Empty<byte>());
    bool last = Volatile.Read(ref closing) != 0;
    while (Connected && outgoing.TryDequeue(out var frame)) {
     Interlocked.Add(ref outgoingBytes, -(frame.Payload.Length+21));
     if (frame.Kind == Kind.Ping && frame.Payload.Length == 9 && frame.Payload[0] == ProbeRequest) {
      long stamp = Stopwatch.GetTimestamp();
      Buffer.BlockCopy(BitConverter.GetBytes(stamp), 0, frame.Payload, 1, 8);
      Interlocked.Exchange(ref pendingProbe, stamp);
     }
     Wire.Write(stream, frame);
     Interlocked.Add(ref bytesSent, frame.Payload.Length + 21);
     if (frame.Kind != Kind.Ping || frame.Payload.Length == 0) idle.Restart();
    }
    if (last) { Dispose(); break; }
    SampleTransferRate();
    signal.WaitOne(Math.Min(1000, KeepAliveMs));
   }
  } catch (Exception e) { Fail(e.Message); }
 }
 void Fail(string reason){Error=reason;Dispose();}
 public void Dispose(){if(Interlocked.Exchange(ref closed,1)!=0)return;try{close();}catch{}signal.Set();incomingSpace.Set();}
}
/// <summary>The smallest of the last few samples. One thread adds, any thread reads.</summary>
public sealed class RecentMinimum {
 readonly int[] samples;
 int count, next, value;
 public RecentMinimum(int size) { samples = new int[size]; }
 public int Value => Volatile.Read(ref value);
 public void Add(int sample) {
  samples[next] = sample;
  next = (next + 1) % samples.Length;
  if (count < samples.Length) count++;
  int least = samples[0];
  for (int i = 1; i < count; i++) least = Math.Min(least, samples[i]);
  Volatile.Write(ref value, least);
 }
}
/// <summary>A player waiting at the door while the host decides whether to let it in.</summary>
public sealed class JoinRequest {
 public string Name="", Key="", Where="";
 /// <summary>The Steam id of a player knocking through Steam (0 over TCP): the host shows its Steam name.</summary>
 public ulong SteamId;
 /// <summary>The player typed the right room code (else it knocked without a code).</summary>
 public bool CodeOk;
 public readonly DateTime Asked=DateTime.UtcNow;
 readonly ManualResetEventSlim answered=new ManualResetEventSlim(false);
 volatile bool allowed;
 public bool Answered=>answered.IsSet;
 public void Answer(bool yes){allowed=yes;answered.Set();}
 internal bool Wait(int ms){answered.Wait(ms);return answered.IsSet&&allowed;}
}

public sealed class Listener : IDisposable {
 readonly System.Net.Sockets.TcpListener? listener;
 readonly ConcurrentQueue<Peer> accepted=new ConcurrentQueue<Peer>();
 readonly string token; string fingerprint; int closed;
 /// <param name="tcp">False: no TCP port is opened (joining by IP is off); guests come through <see cref="Adopt"/> only.</param>
 public Listener(string address,int port,string token,string fingerprint,bool tcp=true) {
  this.token=token;this.fingerprint=fingerprint;
  if(!tcp)return;
  SecureStream.PrepareHostKey();
  listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Parse(address),port);listener.Start(8);
  new Thread(AcceptLoop){IsBackground=true,Name="RimCoop accept"}.Start();
 }
 public bool AcceptsTcp=>listener!=null;
 // Each connection is admitted on its own thread: a player waiting for the host's answer does not hold up the others.
 void AcceptLoop(){while(Volatile.Read(ref closed)==0){TcpClient? c=null;try{
  c=listener!.AcceptTcpClient();c.ReceiveTimeout=5000;c.SendTimeout=5000;
  // Connections being let in are counted: a stranger cannot make the host start threads without end.
  if(Interlocked.Increment(ref admitting)>MaxAdmitting){Interlocked.Decrement(ref admitting);c.Close();c=null;continue;}
  // One address cannot take all the places with slow handshakes and keep real players out.
  string from=(c.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address.ToString()??"";
  if(admittingFrom.AddOrUpdate(from,1,(_,n)=>n+1)>MaxAdmittingPerAddress){LeaveFrom(from);Interlocked.Decrement(ref admitting);c.Close();c=null;continue;}
  var client=c;c=null;
  // The address's place is held for the handshake only, not while a refusal waits to reach the other side.
  int held=1;void Leave(){if(Interlocked.Exchange(ref held,0)==1)LeaveFrom(from);}
  new Thread(()=>{try{Serve(client,Leave);}finally{Interlocked.Decrement(ref admitting);Leave();}}){IsBackground=true,Name="RimCoop admit"}.Start();
 }catch{c?.Close();}}}
 public const int MaxAdmitting=16,MaxAdmittingPerAddress=4,MaxAsking=3,MaxWrongCodes=10;
 readonly ConcurrentDictionary<string,int> admittingFrom=new ConcurrentDictionary<string,int>();
 void LeaveFrom(string from){admittingFrom.AddOrUpdate(from,0,(_,n)=>n-1);}
 /// <summary>The handshake may take this long plus the wait for the host's answer (a byte now and then does not extend it).</summary>
 public int HandshakeTimeoutMs=20000;
 int admitting,asking;
 readonly ConcurrentDictionary<string,(int count,DateTime since)> wrongCodes=new ConcurrentDictionary<string,(int,DateTime)>();
 void Serve(TcpClient c,Action handshaken){
  int done=0;
  using var limit=new Timer(_=>{if(Volatile.Read(ref done)==0)c.Close();},null,HandshakeTimeoutMs+AskTimeoutMs,Timeout.Infinite);
  try{
  string where=(c.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address.ToString()??"";
  var secure=SecureStream.Accept(c.GetStream(),out var first);
  if(secure==null){RefuseUnencrypted(new PrefixedStream(first,c.GetStream()));Thread.Sleep(500);c.Close();return;}
  bool admitted=Admit(secure,where);handshaken();
  if(!admitted){Thread.Sleep(500);c.Close();return;}
  Volatile.Write(ref done,1);
  var p=new Peer(c,secure);p.GuestKey=TakeKey(secure);p.Source=where;Adopt(p);
 }catch{c.Close();}}
 /// <summary>A connection by address without encryption is never let in: it is an older RimCoop (told which
 /// version the host runs) or not RimCoop at all.</summary>
 void RefuseUnencrypted(Stream s){
  string code=Wire.RefuseHandshake,detail="";
  try{Wire.Read(s);}catch(ProtocolMismatchException e){code=Wire.RefuseProtocol;detail=Wire.Version+"|"+RimCoopVersion+"|"+e.Remote;}catch(Exception){}
  Refused.Enqueue(code);
  try{Wire.Write(s,new Frame{Kind=Kind.Error,Sequence=1,Payload=Wire.Refusal(code,detail)});}catch{}
 }
 /// <summary>Known players enter without the room code (the host's setting; read on every join).</summary>
 public volatile bool AutoAdmitKnown=true;
 /// <summary>The host is asked before a new player enters (and may let in a player without the code).</summary>
 public volatile bool AskNew;
 /// <summary>Whether a player's permanent key belongs to a player the host let in before (called on an admitting thread).</summary>
 public Func<string,bool>? IsKnown;
 /// <summary>Permanent keys of players the host removed from this session: they cannot come back until the host stops hosting.</summary>
 public readonly ConcurrentDictionary<string,byte> Kicked=new ConcurrentDictionary<string,byte>();
 readonly ConcurrentDictionary<Stream,string> keysByStream=new ConcurrentDictionary<Stream,string>();
 /// <summary>The permanent key a player gave while being admitted over <paramref name="s"/> (once; "" when none).</summary>
 public string TakeKey(Stream s)=>keysByStream.TryRemove(s,out var k)?k:"";
 /// <summary>How long a player waits at the door for the host's answer.</summary>
 public int AskTimeoutMs=60000;
 /// <summary>Players waiting for the host's answer, for the host's window.</summary>
 public readonly ConcurrentQueue<JoinRequest> Requests=new ConcurrentQueue<JoinRequest>();
 /// <summary>Players let in (key, name), so the host remembers them.</summary>
 public readonly ConcurrentQueue<(string key,string name)> Admitted=new ConcurrentQueue<(string,string)>();
 public bool Poll(out Peer p)=>accepted.TryDequeue(out p!);
 /// <summary>A guest that passed the same handshake over another transport (Steam).</summary>
 public bool Adopt(Peer p){
  if(Volatile.Read(ref closed)!=0){p.Dispose();return false;}
  // The player already has its Welcome: tell it why the door closes.
  if(accepted.Count>=8){p.SendAndClose(Kind.Error,Wire.Payload(w=>Wire.Text(w,"Too many players are waiting to join the host; try again in a moment")));return false;}
  accepted.Enqueue(p);return true;
 }
 public string Token=>token;public string Fingerprint=>fingerprint;
 /// <summary>The host changed a mod's settings during the session: later joins are compared with the new build fingerprint.</summary>
 public void UpdateFingerprint(string value){fingerprint=value;}
 /// <summary>The host's mod list (ModListWire), sent with a "mods" refusal so the guest can see and fix what differs.</summary>
 public byte[] ModList=Array.Empty<byte>();
 /// <summary>The host's settings files, one frame per mod (ModListWire.EncodeSettingsFile), sent after a "mods" refusal.</summary>
 public System.Collections.Generic.List<byte[]> ModSettingsFrames=new System.Collections.Generic.List<byte[]>();
 /// <summary>The host's RimCoop version text, sent with a "protocol" refusal.</summary>
 public string RimCoopVersion="";
 /// <summary>Why nobody can join right now (<see cref="Wire.RefuseFull"/>, <see cref="Wire.RefuseStopped"/>), "" when
 /// players can. Set by the host's game thread; told to the guest instead of dropping it without a word.</summary>
 public volatile string Unavailable="";
 /// <summary>Joins this host refused (refusal codes), for telling the host.</summary>
 public readonly ConcurrentQueue<string> Refused=new ConcurrentQueue<string>();
 /// <summary>Mod lists of guests refused for their mods (ModListWire; empty when the guest did not send one).</summary>
 public readonly ConcurrentQueue<byte[]> RefusedModLists=new ConcurrentQueue<byte[]>();
 /// <summary>
 /// Reads the guest's handshake from <paramref name="s"/> and answers it: Welcome when the player may enter and
 /// the mod list matches, else a refusal the guest can explain (with the host's mod list, or its RimCoop version).
 /// Also used for Steam connections.
 /// </summary>
 public bool Admit(Stream s,string where="",ulong steamId=0){
  string code;string detail="";byte[]? extra=null;
  try{
   var h=Wire.ParseHello(Wire.Read(s));
   if(h.Key.Length>0&&Kicked.ContainsKey(h.Key)) throw new JoinRefusedException(Wire.RefuseKicked,"",Array.Empty<byte>());
   bool known=h.Key.Length>0&&IsKnown?.Invoke(h.Key)==true,codeOk=h.Token==token;
   string source=steamId!=0?"steam:"+steamId:where;
   if(source.Length>0&&h.Token.Length>0&&!codeOk&&!known){
    // A six-digit code is not to be found by trying: after some wrong ones this source waits.
    var seen=wrongCodes.AddOrUpdate(source,_=>(1,DateTime.UtcNow),(_,v)=>(DateTime.UtcNow-v.since).TotalMinutes>10?(1,DateTime.UtcNow):(v.count+1,v.since));
    if(seen.count>MaxWrongCodes) throw new JoinRefusedException(Wire.RefuseCode,"",Array.Empty<byte>());
   }
   else if(codeOk&&source.Length>0&&wrongCodes.TryGetValue(source,out var tried)&&tried.count>MaxWrongCodes&&(DateTime.UtcNow-tried.since).TotalMinutes<=10) throw new JoinRefusedException(Wire.RefuseCode,"",Array.Empty<byte>());
   var admission=Wire.Decide(codeOk,h.Token.Length>0,known,AutoAdmitKnown,AskNew);
   // Someone removed from the session may return under another key: from that address the host is asked.
   if(admission==Wire.Admission.Accept&&source.Length>0&&Kicked.ContainsKey("from:"+source)) admission=Wire.Admission.Ask;
   if(admission==Wire.Admission.Refuse) throw new JoinRefusedException(Wire.RefuseCode,"",Array.Empty<byte>());
   var unavailable=Unavailable;if(unavailable.Length>0) throw new JoinRefusedException(unavailable,"",Array.Empty<byte>());
   // A "mods" refusal carries the host's mod list and settings files (some mods keep private keys there):
   // only a player who has the room code, is known, or was let in by the host may get it.
   if(admission==Wire.Admission.Ask&&!codeOk) AskHost(s,h,where,steamId,codeOk);
   if(h.Fingerprint!=fingerprint) throw new JoinRefusedException(Wire.RefuseMods,"",h.Mods);
   // With the right code the host is asked only once the mods match.
   if(admission==Wire.Admission.Ask&&codeOk) AskHost(s,h,where,steamId,codeOk);
   Wire.Write(s,new Frame{Kind=Kind.Welcome,Sequence=1,Payload=Wire.Payload(w=>Wire.Text(w,"Accepted"))});
   if(h.Key.Length>0){Admitted.Enqueue((h.Key,h.Name));keysByStream[s]=h.Key;}
   return true;
  }
  catch(ProtocolMismatchException e){code=Wire.RefuseProtocol;detail=Wire.Version+"|"+RimCoopVersion+"|"+e.Remote;}
  catch(JoinRefusedException e){code=e.Code;if(code==Wire.RefuseMods){extra=ModList;RefusedModLists.Enqueue(e.Extra);}}
  catch(Exception){code=Wire.RefuseHandshake;}
  Refused.Enqueue(code);
  try{
   Wire.Write(s,new Frame{Kind=Kind.Error,Sequence=1,Payload=Wire.Refusal(code,detail,extra)});
   if(code==Wire.RefuseMods)Wire.WriteSettingsFrames(s,ModSettingsFrames);
  }catch{}
  return false;
 }
 /// <summary>The guest is told to wait (it waits longer than the usual handshake), the host's window asks.</summary>
 void AskHost(Stream s,Wire.HelloInfo h,string where,ulong steamId,bool codeOk){
  // Only a few windows at once: strangers cannot bury the host in them.
  if(Interlocked.Increment(ref asking)>MaxAsking){Interlocked.Decrement(ref asking);throw new JoinRefusedException(Wire.RefuseDeclined,"",Array.Empty<byte>());}
  try{
   Wire.Write(s,new Frame{Kind=Kind.Pending,Sequence=1,Payload=Array.Empty<byte>()});
   var request=new JoinRequest{Name=h.Name,Key=h.Key,Where=where,SteamId=steamId,CodeOk=codeOk};
   Requests.Enqueue(request);
   if(!request.Wait(AskTimeoutMs)||Volatile.Read(ref closed)!=0){request.Answer(false);throw new JoinRefusedException(Wire.RefuseDeclined,"",Array.Empty<byte>());}
  }finally{Interlocked.Decrement(ref asking);}
 }
 /// <param name="trustedHost">Given the host's identity (<see cref="SecureStream.HostId"/>), false stops the join.</param>
 public static Peer Connect(string address,int port,string token,string fingerprint,Func<string,bool>? trustedHost=null){
  var c=new TcpClient();connecting=c;try{
   var task=c.ConnectAsync(address,port);if(!task.Wait(5000))throw new IOException("Connection timeout");
   // The first answer may wait for the host's key to be made.
   c.ReceiveTimeout=20000;c.SendTimeout=5000;
   var s=SecureStream.Connect(c.GetStream())??throw new JoinRefusedException(Wire.RefuseProtocol,"≤63||",Array.Empty<byte>());
   // Before anything of this player is sent: is this the host that answered at this address before?
   if(trustedHost!=null&&!trustedHost(s.HostId))throw new JoinRefusedException(Wire.RefuseHostKey,s.HostId,Array.Empty<byte>());
   c.ReceiveTimeout=5000;
   Wire.Write(s,new Frame{Kind=Kind.Hello,Sequence=1,Payload=Wire.Hello(token,fingerprint)});
   var reply=Wire.Read(s);
   if(reply.Kind==Kind.Pending&&reply.Sequence==1){AwaitingApproval=true;try{c.ReceiveTimeout=ApprovalWaitMs;reply=Wire.Read(s);}finally{AwaitingApproval=false;c.ReceiveTimeout=5000;}}
   if(reply.Kind==Kind.Error&&reply.Sequence==1){var refusal=Wire.ReadRefusal(reply.Payload);if(refusal.Code==Wire.RefuseMods)Wire.ReadSettingsFrames(s,refusal);throw refusal;}if(reply.Kind!=Kind.Welcome||reply.Sequence!=1)throw new JoinRefusedException(Wire.RefuseHandshake,"",Array.Empty<byte>());return new Peer(c,s);
  }catch{c.Close();throw;}
 }
 static volatile TcpClient? connecting;
 /// <summary>Guest: the player gave up while still connecting or waiting for the host's answer.</summary>
 public static void CancelConnect(){try{connecting?.Close();}catch{}}
 /// <summary>Guest: the host is deciding whether to let this player in.</summary>
 public static volatile bool AwaitingApproval;
 /// <summary>Guest: how long to wait for the host's answer (a little longer than the host waits).</summary>
 public const int ApprovalWaitMs=75000;
 public void Dispose(){if(Interlocked.Exchange(ref closed,1)!=0)return;listener?.Stop();while(accepted.TryDequeue(out var p))p.Dispose();while(Requests.TryDequeue(out var r))r.Answer(false);}
}
}
