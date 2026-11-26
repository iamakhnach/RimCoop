using System;
namespace RimCoop.Core {
public static class Commands {
 public static bool TrySpeed(byte[] payload,bool allowed,Action<int> apply) {
  int speed=Wire.Decode(payload,r=>r.ReadInt32());
  if(!allowed||speed<0||speed>3)return false;
  apply(speed);return true;
 }
}
}
