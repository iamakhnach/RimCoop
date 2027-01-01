using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RimCoop.Core {
/// <summary>
/// Encryption of a connection by address (Steam connections are already encrypted by Steam). Key exchange: the
/// guest sends the magic, the host answers with the magic and its RSA key, the guest returns a random secret
/// encrypted with that key; both derive their keys from it. Then records of [length][IV][AES-256-CBC][HMAC-SHA256],
/// numbered in each direction, so a changed, repeated or reordered record ends the connection.
/// This stops reading and altering the traffic of an existing connection. It does NOT prove who the host is:
/// someone able to intercept the connection from its start can pose as the host.
/// </summary>
public sealed class SecureStream : Stream {
 /// <summary>"RCE1". Read as a frame length by an older RimCoop it is far over the limit, so it fails at once.</summary>
 static readonly byte[] Magic = { 0x52, 0x43, 0x45, 0x31 };
 const int MaxPlain = 64 * 1024, IvSize = 16, MacSize = 32, SecretSize = 48, KeyBits = 2048;

 static readonly object keyLock = new object();
 static RSACryptoServiceProvider? hostKey;

 /// <summary>Makes the host's key (it takes a moment), once per game start. Safe to call from any thread.</summary>
 static RSACryptoServiceProvider HostKey() {
  lock (keyLock) {
   if (hostKey == null) {
    var key = new RSACryptoServiceProvider(KeyBits) { PersistKeyInCsp = false };
    key.ExportCspBlob(false);
    hostKey = key;
   }
   return hostKey;
  }
 }
 public static void PrepareHostKey() => System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { HostKey(); } catch { } });

 /// <summary>Host side. Null when the other side did not ask for encryption; <paramref name="first"/> then holds
 /// the four bytes already read from the connection.</summary>
 public static SecureStream? Accept(Stream inner, out byte[] first) {
  first = Exact(inner, 4);
  if (!Same(first, Magic)) return null;
  var key = HostKey();
  byte[] publicKey, secret;
  lock (keyLock) publicKey = key.ExportCspBlob(false);
  inner.Write(Magic, 0, 4);
  WriteBlock(inner, publicKey);
  var sealedSecret = ReadBlock(inner, 1024);
  lock (keyLock) secret = key.Decrypt(sealedSecret, true);
  if (secret.Length != SecretSize) throw new InvalidDataException("Invalid encryption secret");
  return new SecureStream(inner, secret, host: true);
 }

 /// <summary>Guest side. Null when the host does not encrypt (an older RimCoop).</summary>
 public static SecureStream? Connect(Stream inner) {
  inner.Write(Magic, 0, 4);
  inner.Flush();
  if (!Same(Exact(inner, 4), Magic)) return null;
  var publicKey = ReadBlock(inner, 1024);
  var secret = new byte[SecretSize];
  using (var random = RandomNumberGenerator.Create()) random.GetBytes(secret);
  using (var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false }) {
   rsa.ImportCspBlob(publicKey);
   if (rsa.KeySize < KeyBits) throw new InvalidDataException("Weak host key");
   WriteBlock(inner, rsa.Encrypt(secret, true));
  }
  return new SecureStream(inner, secret, host: false);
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
