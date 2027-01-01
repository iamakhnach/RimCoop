namespace Multiplayer.Common {
/// <summary>
/// Found by the Multiplayer API (Multiplayer.API.MP looks for an assembly named "Multiplayer" and reads
/// this field). RimCoop sets it at startup to its implementation of the API (RimCoop.MpApi.MpBridge).
/// The field is typed object so that this assembly does not depend on any version of 0MultiplayerAPI.dll.
/// </summary>
public static class MultiplayerAPIBridge {
 public static object Instance;
}
}
