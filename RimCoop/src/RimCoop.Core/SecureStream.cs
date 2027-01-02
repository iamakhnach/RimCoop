using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RimCoop.Core {
/// <summary>
/// Encryption of a connection by address (Steam connections are already encrypted by Steam). Key exchange: the
/// guest sends the magic; the host answers with the magic, its identity key (kept between games), a key made for this
/// game start, a fresh random number and the identity's signature of the last two; the guest returns a random secret
/// encrypted with the game key; both derive their keys from the secret and the host's number, so a recorded
/// connection cannot be played again. Then records of [length][IV][AES-256-CBC][HMAC-SHA256], numbered in each
/// direction, so a changed, repeated or reordered record ends the connection.
/// The guest remembers the identity of each address (<see cref="HostId"/>): someone who intercepts a later
/// connection cannot pose as that host. The first connection to an address is taken on trust.
/// </summary>
public sealed class SecureStream : Stream {
 /// <summary>"RCE2". Read as a frame length by an older RimCoop it is far over the limit, so it fails at once.</summary>
 static readonly byte[] Magic = { 0x52, 0x43, 0x45, 0x32 };
 const int MaxPlain = 64 * 1024, IvSize = 16, MacSize = 32, SecretSize = 48, NonceSize = 32, KeyBits = 2048;

 static readonly object keyLock = new object();
 static RSACryptoServiceProvider? hostKey, identityKey;
 /// <summary>Where this computer keeps the key it is known by as a host ("" keeps it for this game start only).</summary>
 public static string IdentityPath = "";

 /// <summary>On the guest's side: which host answered, as a fingerprint of its identity key ("" on the host).</summary>
 public string HostId { get; private set; } = "";

 static RSACryptoServiceProvider NewKey() {
  var key = new RSACryptoServiceProvider(KeyBits) { PersistKeyInCsp = false };
  key.ExportCspBlob(false);
  return key;
 }

 static RSACryptoServiceProvider Identity() {
  if (identityKey != null) return identityKey;
  try {
   if (IdentityPath.Length > 0 && File.Exists(IdentityPath)) {
    var kept = new RSACryptoServiceProvider { PersistKeyInCsp = false };
    kept.ImportCspBlob(File.ReadAllBytes(IdentityPath));
    if (kept.KeySize >= KeyBits && !kept.PublicOnly) return identityKey = kept;
   }
  } catch (Exception e) when (e is CryptographicException || e is IOException || e is UnauthorizedAccessException) { }
  var made = NewKey();
  try { if (IdentityPath.Length > 0) File.WriteAllBytes(IdentityPath, made.ExportCspBlob(true)); }
  catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
  return identityKey = made;
 }

 /// <summary>Makes the host's keys (it takes a moment). Safe to call from any thread.</summary>
 static RSACryptoServiceProvider HostKey() {
  lock (keyLock) { Identity(); return hostKey ??= NewKey(); }
 }
 public static void PrepareHostKey() => System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { HostKey(); } catch { } });

 static byte[] Signed(byte[] sessionKey, byte[] nonce) {
  var label = Encoding.ASCII.GetBytes("RimCoop host");
  var all = new byte[label.Length + nonce.Length + sessionKey.Length];
  Buffer.BlockCopy(label, 0, all, 0, label.Length);
  Buffer.BlockCopy(nonce, 0, all, label.Length, nonce.Length);
  Buffer.BlockCopy(sessionKey, 0, all, label.Length + nonce.Length, sessionKey.Length);
  return all;
 }

 static byte[] Random(int count) {
  var bytes = new byte[count];
  using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
  return bytes;
 }

 static byte[] Join(byte[] a, byte[] b) {
  var all = new byte[a.Length + b.Length];
  Buffer.BlockCopy(a, 0, all, 0, a.Length);
  Buffer.BlockCopy(b, 0, all, a.Length, b.Length);
  return all;
 }

 /// <summary>Host side. Null when the other side did not ask for encryption; <paramref name="first"/> then holds
 /// the four bytes already read from the connection.</summary>
 public static SecureStream? Accept(Stream inner, out byte[] first) {
  first = Exact(inner, 4);
  if (!Same(first, Magic)) return null;
  var key = HostKey();
  var nonce = Random(NonceSize);
  byte[] identity, sessionKey, signature, secret;
  lock (keyLock) {
   identity = identityKey!.ExportCspBlob(false);
   sessionKey = key.ExportCspBlob(false);
   signature = identityKey.SignData(Signed(sessionKey, nonce), "SHA256");
  }
  inner.Write(Magic, 0, 4);
  WriteBlock(inner, identity); WriteBlock(inner, sessionKey); WriteBlock(inner, nonce); WriteBlock(inner, signature);
  var sealedSecret = ReadBlock(inner, 1024);
  lock (keyLock) secret = key.Decrypt(sealedSecret, true);
  if (secret.Length != SecretSize) throw new InvalidDataException("Invalid encryption secret");
  return new SecureStream(inner, Join(secret, nonce), host: true);
 }

 /// <summary>Guest side. Null when the host does not speak this encryption (another RimCoop version).</summary>
 public static SecureStream? Connect(Stream inner) {
  inner.Write(Magic, 0, 4);
  inner.Flush();
  if (!Same(Exact(inner, 4), Magic)) return null;
  var identity = ReadBlock(inner, 1024);
  var sessionKey = ReadBlock(inner, 1024);
  var nonce = ReadBlock(inner, NonceSize);
  var signature = ReadBlock(inner, 1024);
  using (var known = new RSACryptoServiceProvider { PersistKeyInCsp = false }) {
   known.ImportCspBlob(identity);
   if (known.KeySize < KeyBits) throw new InvalidDataException("Weak host key");
   if (nonce.Length != NonceSize || !known.VerifyData(Signed(sessionKey, nonce), "SHA256", signature)) throw new InvalidDataException("The host's signature does not match its key");
  }
  var secret = Random(SecretSize);
  using (var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false }) {
   rsa.ImportCspBlob(sessionKey);
   if (rsa.KeySize < KeyBits) throw new InvalidDataException("Weak host key");
   WriteBlock(inner, rsa.Encrypt(secret, true));
  }
  string id;
  using (var sha = SHA256.Create()) id = BitConverter.ToString(sha.ComputeHash(identity)).Replace("-", "");
  return new SecureStream(inner, Join(secret, nonce), host: false) { HostId = id };
 }

 readonly Stream inner;
 readonly Aes sendAes = Aes.Create(), receiveAes = Aes.Create();
 readonly HMACSHA256 sendMac, receiveMac;
 readonly RandomNumberGenerator random = RandomNumberGenerator.Create();
 readonly MemoryStream pending = new MemoryStream();
 long sendSequence, receiveSequence;
 byte[] plain = Array.Empty<byte>();
 int plainOffset;

 SecureStream(Stream inner, byte[] secret, bool host) {
  this.inner = inner;
  var toHost = (Derive(secret, "guest-to-host key"), Derive(secret, "guest-to-host mac"));
  var toGuest = (Derive(secret, "host-to-guest key"), Derive(secret, "host-to-guest mac"));
  var send = host ? toGuest : toHost;
  var receive = host ? toHost : toGuest;
  sendAes.Key = send.Item1;
  sendMac = new HMACSHA256(send.Item2);
  receiveAes.Key = receive.Item1;
  receiveMac = new HMACSHA256(receive.Item2);
 }

 static byte[] Derive(byte[] secret, string label) {
  using (var mac = new HMACSHA256(secret)) return mac.ComputeHash(Encoding.ASCII.GetBytes("RimCoop " + label));
 }

 // Writes are collected until Flush: one RimCoop frame becomes one record.
 public override void Write(byte[] buffer, int offset, int count) {
  while (count > 0) {
   int part = Math.Min(count, MaxPlain - (int)pending.Length);
   pending.Write(buffer, offset, part);
   offset += part;
   count -= part;
   if (pending.Length >= MaxPlain) Send();
  }
 }
 public override void Flush() {
  if (pending.Length > 0) Send();
  inner.Flush();
 }
 void Send() {
  var iv = new byte[IvSize];
  random.GetBytes(iv);
  byte[] cipher;
  using (var encrypt = sendAes.CreateEncryptor(sendAes.Key, iv)) cipher = encrypt.TransformFinalBlock(pending.GetBuffer(), 0, (int)pending.Length);
  pending.SetLength(0);
  int length = IvSize + cipher.Length + MacSize;
  var record = new byte[4 + length];
  Buffer.BlockCopy(BitConverter.GetBytes(length), 0, record, 0, 4);
  Buffer.BlockCopy(iv, 0, record, 4, IvSize);
  Buffer.BlockCopy(cipher, 0, record, 4 + IvSize, cipher.Length);
  var mac = Mac(sendMac, ++sendSequence, record, 4 + IvSize + cipher.Length);
  Buffer.BlockCopy(mac, 0, record, 4 + IvSize + cipher.Length, MacSize);
  inner.Write(record, 0, record.Length);
 }
 /// <summary>HMAC over the record's number, then its first <paramref name="count"/> bytes (length, IV, cipher).</summary>
 static byte[] Mac(HMACSHA256 mac, long sequence, byte[] record, int count) {
  var data = new byte[8 + count];
  Buffer.BlockCopy(BitConverter.GetBytes(sequence), 0, data, 0, 8);
  Buffer.BlockCopy(record, 0, data, 8, count);
  return mac.ComputeHash(data);
 }

 public override int Read(byte[] buffer, int offset, int count) {
  if (count == 0) return 0;
  if (plainOffset >= plain.Length && !Receive()) return 0;
  int n = Math.Min(count, plain.Length - plainOffset);
  Buffer.BlockCopy(plain, plainOffset, buffer, offset, n);
  plainOffset += n;
  return n;
 }
 /// <summary>False at a clean end of the connection (between records).</summary>
 bool Receive() {
  var header = new byte[4];
  int got = inner.Read(header, 0, 4);
  if (got == 0) return false;
  if (got < 4) Buffer.BlockCopy(Exact(inner, 4 - got), 0, header, got, 4 - got);
  int length = BitConverter.ToInt32(header, 0);
  if (length < IvSize + 16 + MacSize || length > IvSize + MaxPlain + 16 + MacSize || (length - IvSize - MacSize) % 16 != 0)
   throw new InvalidDataException("Invalid encrypted record");
  var record = new byte[4 + length];
  Buffer.BlockCopy(header, 0, record, 0, 4);
  Buffer.BlockCopy(Exact(inner, length), 0, record, 4, length);
  int signed = record.Length - MacSize;
  var expected = Mac(receiveMac, ++receiveSequence, record, signed);
  int difference = 0;
  for (int i = 0; i < MacSize; i++) difference |= expected[i] ^ record[signed + i];
  if (difference != 0) throw new InvalidDataException("Encrypted record was altered");
  var iv = new byte[IvSize];
  Buffer.BlockCopy(record, 4, iv, 0, IvSize);
  using (var decrypt = receiveAes.CreateDecryptor(receiveAes.Key, iv)) plain = decrypt.TransformFinalBlock(record, 4 + IvSize, signed - 4 - IvSize);
  plainOffset = 0;
  return true;
 }

 static byte[] Exact(Stream s, int n) {
  var bytes = new byte[n];
  int p = 0;
  while (p < n) {
   int got = s.Read(bytes, p, n - p);
   if (got == 0) throw new EndOfStreamException();
   p += got;
  }
  return bytes;
 }
 static bool Same(byte[] a, byte[] b) {
  if (a.Length != b.Length) return false;
  for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
  return true;
 }
 static void WriteBlock(Stream s, byte[] data) {
  s.Write(BitConverter.GetBytes(data.Length), 0, 4);
  s.Write(data, 0, data.Length);
  s.Flush();
 }
 static byte[] ReadBlock(Stream s, int max) {
  int n = BitConverter.ToInt32(Exact(s, 4), 0);
  if (n < 1 || n > max) throw new InvalidDataException("Invalid encryption handshake");
  return Exact(s, n);
 }

 public override bool CanRead => true;
 public override bool CanWrite => true;
 public override bool CanSeek => false;
 public override bool CanTimeout => inner.CanTimeout;
 public override int ReadTimeout { get => inner.ReadTimeout; set => inner.ReadTimeout = value; }
 public override int WriteTimeout { get => inner.WriteTimeout; set => inner.WriteTimeout = value; }
 public override long Length => throw new NotSupportedException();
 public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
 public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
 public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>A connection some of whose first bytes were already read: gives those back first.</summary>
sealed class PrefixedStream : Stream {
 readonly byte[] first;
 readonly Stream inner;
 int offset;
 public PrefixedStream(byte[] first, Stream inner) { this.first = first; this.inner = inner; }
 public override int Read(byte[] buffer, int at, int count) {
  if (offset >= first.Length) return inner.Read(buffer, at, count);
  int n = Math.Min(count, first.Length - offset);
  Buffer.BlockCopy(first, offset, buffer, at, n);
  offset += n;
  return n;
 }
 public override void Write(byte[] buffer, int at, int count) => inner.Write(buffer, at, count);
 public override void Flush() => inner.Flush();
 public override bool CanRead => true;
 public override bool CanWrite => true;
 public override bool CanSeek => false;
 public override long Length => throw new NotSupportedException();
 public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
 public override long Seek(long o, SeekOrigin origin) => throw new NotSupportedException();
 public override void SetLength(long value) => throw new NotSupportedException();
}
}
