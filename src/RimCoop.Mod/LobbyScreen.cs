using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Frame = RimCoop.Core.Frame;

namespace RimCoop {
/// <summary>
/// While the host sets up a new colony, guests watch the host's screen: scenario, storyteller, world
/// generation, the planet and the starting site, the starting pawns, the ideoligion, every pop-up and
/// any mod's setup window, exactly as the host sees them. Guests cannot click anything in it; a click
/// on the picture shows a marker with the guest's name on the host's screen (and so in everyone's
/// picture), to point at what they are talking about.
///
/// The host captures its screen at the end of a frame (at most 4 times a second, only while a guest is
/// ready for the next picture), scales it to at most 1280 pixels wide and sends it as JPEG; quality
/// adapts to keep a picture around 150 KB. A picture identical to the last one is not sent again; the
/// host's mouse travels on its own in small messages. Each guest acknowledges what it got, so a slow
/// connection simply gets fewer pictures.
/// </summary>
public static partial class Session {
 /// <summary>The host's choice in the lobby (this session only): guests see the host's screen while the host sets up the game.</summary>
 internal static bool ShareSetupScreen = true;

 sealed class ScreenPeer { public int Sent, Acked, Image; public float SentAt; public float CursorX = -2f, CursorY = -2f; }
 static readonly Dictionary<Peer, ScreenPeer> screenPeers = new Dictionary<Peer, ScreenPeer>();
 static byte[]? screenImage;
 static int screenImageNumber, screenWidth, screenHeight, screenQuality = 70;
 static float screenCapturedAt = -10f;
 static readonly bool screenOff = GenCommandLine.CommandLineArgPassed("rimcoopnoscreen");

 internal static bool ScreenWanted => !screenOff && ShareSetupScreen && Hosting && lobbyActive && guests.Count > 0 && Current.ProgramState == ProgramState.Entry;

 static (float x, float y) HostCursor() {
  var m = Input.mousePosition;
  if (Screen.width <= 0 || Screen.height <= 0 || m.x < 0 || m.y < 0 || m.x > Screen.width || m.y > Screen.height) return (-1f, -1f);
  return (Mathf.Clamp01(m.x / Screen.width), Mathf.Clamp01(1f - m.y / Screen.height));
 }

 static bool Ready(ScreenPeer p, float now) => p.Acked >= p.Sent || now - p.SentAt > 5f;

 /// <summary>Host, every frame of the lobby: pictures and mouse moves to every guest that is ready for one.</summary>
 static void LobbyScreenPump() {
  foreach (var gone in screenPeers.Keys.Where(p => !guests.Contains(p)).ToList()) screenPeers.Remove(gone);
  if (!ScreenWanted) return;
  LobbyScreenCapture.Ensure();
  float now = Time.realtimeSinceStartup;
  var (cx, cy) = HostCursor();
  foreach (var peer in guests) {
   if (!peer.Connected) continue;
   if (!screenPeers.TryGetValue(peer, out var p)) screenPeers[peer] = p = new ScreenPeer();
   if (!Ready(p, now)) continue;
   bool image = screenImage != null && p.Image != screenImageNumber;
   bool moved = Math.Abs(p.CursorX - cx) > 0.001f || Math.Abs(p.CursorY - cy) > 0.001f;
   if (!image && !(moved && now - p.SentAt > 0.05f)) continue;
   var frame = new LobbyScreen { Message = ++p.Sent, CursorX = cx, CursorY = cy };
   if (image) { frame.Jpeg = screenImage!; frame.Width = screenWidth; frame.Height = screenHeight; p.Image = screenImageNumber; }
   p.CursorX = cx; p.CursorY = cy; p.SentAt = now;
   try { peer.Send(Kind.LobbyScreen, LobbyScreenWire.Encode(frame)); } catch (Exception e) { Log.Warning("[RimCoop] Could not send the screen: " + e.Message); }
  }
 }

 /// <summary>At the end of a frame (LobbyScreenCapture): a new picture when a guest is ready for one.</summary>
 internal static void LobbyScreenCaptureNow() {
  if (!ScreenWanted) return;
  float now = Time.realtimeSinceStartup;
  if (now - screenCapturedAt < 0.25f) return;
  if (!screenPeers.Values.Any(p => Ready(p, now) && p.Image == screenImageNumber)) return;
  screenCapturedAt = now;
  Texture2D? full = null; RenderTexture? scaled = null; Texture2D? small = null;
  var previous = RenderTexture.active;
  try {
   full = ScreenCapture.CaptureScreenshotAsTexture();
   if (full == null || full.width <= 0) return;
   int w = Math.Min(1280, full.width), h = Math.Max(1, full.height * w / full.width);
   scaled = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
   Graphics.Blit(full, scaled);
   RenderTexture.active = scaled;
   small = new Texture2D(w, h, TextureFormat.RGB24, false);
   small.ReadPixels(new Rect(0f, 0f, w, h), 0, 0, false);
   small.Apply(false);
   var jpeg = small.EncodeToJPG(screenQuality);
   // Keep pictures around 150 KB: busy screens (the planet) get a lower quality.
   if (jpeg.Length > 220 * 1024 && screenQuality > 35) screenQuality -= 10;
   else if (jpeg.Length < 100 * 1024 && screenQuality < 75) screenQuality += 5;
   if (jpeg.Length > LobbyScreenWire.MaxImage) return;
   if (screenImage != null && screenImage.Length == jpeg.Length && screenImage.SequenceEqual(jpeg)) return;
   screenImage = jpeg; screenWidth = w; screenHeight = h; screenImageNumber++;
  } catch (Exception e) {
   Log.ErrorOnce("[RimCoop] Could not capture the screen for guests: " + e.Message, 0x52435343);
  } finally {
   RenderTexture.active = previous;
   if (scaled != null) RenderTexture.ReleaseTemporary(scaled);
   if (full != null) UnityEngine.Object.Destroy(full);
   if (small != null) UnityEngine.Object.Destroy(small);
  }
 }

 sealed class LobbyMarker { public string Name = ""; public Color Color; public float X, Y, At; }
 static readonly List<LobbyMarker> lobbyMarkers = new List<LobbyMarker>();

 /// <summary>Host: a guest's acknowledgement or pointer.</summary>
 static bool HostHandleLobbyScreen(Peer peer, Frame frame) {
  if (frame.Kind == Kind.LobbyScreenAck) {
   int m = LobbyScreenWire.Ack(frame.Payload);
   if (screenPeers.TryGetValue(peer, out var p) && m <= p.Sent) p.Acked = Math.Max(p.Acked, m);
   return true;
  }
  if (frame.Kind == Kind.LobbyPoint) {
   LobbyScreenWire.Point(frame.Payload, out float x, out float y);
   string name = NameOf(peer);
   lobbyMarkers.RemoveAll(k => k.Name == name);
   lobbyMarkers.Add(new LobbyMarker { Name = name, Color = CursorColor((byte)(guests.IndexOf(peer) + 1)), X = x, Y = y, At = Time.realtimeSinceStartup });
   return true;
  }
  return false;
 }

 /// <summary>Host, main menu and setup pages: the guests' markers, above every window.</summary>
 internal static void DrawLobbyMarkers() {
  if (lobbyMarkers.Count == 0) return;
  float now = Time.realtimeSinceStartup;
  lobbyMarkers.RemoveAll(k => now - k.At > 4f || !Hosting);
  for (int i = 0; i < lobbyMarkers.Count; i++) {
   var k = lobbyMarkers[i];
   float px = k.X * UI.screenWidth, py = k.Y * UI.screenHeight;
   Text.Font = GameFont.Small;
   float w = Math.Max(60f, Text.CalcSize(k.Name).x + 16f);
   var rect = new Rect(px - 22f, py - 22f, Math.Max(44f, w + 26f), 44f);
   var marker = k;
   float age = now - k.At;
   Find.WindowStack.ImmediateWindow(0x52434C00 + i, rect, WindowLayer.Super, () => {
    float pulse = 14f + 6f * Mathf.Abs(Mathf.Sin(age * 6f));
    var c = marker.Color; c.a = Mathf.Clamp01(1.4f - age / 3f);
    GUI.color = c;
    var ring = new Rect(22f - pulse, 22f - pulse, pulse * 2f, pulse * 2f);
    Widgets.DrawBox(ring, 3);
    GUI.DrawTexture(new Rect(19f, 19f, 6f, 6f), BaseContent.WhiteTex);
    Widgets.Label(new Rect(40f, 10f, w, 24f), marker.Name);
    GUI.color = Color.white;
   }, false, false, 0f);
  }
 }

 // ---- guest ----

 static void ClientReceiveScreen(byte[] payload) {
  var frame = LobbyScreenWire.Decode(payload);
  LobbyScreenView.Show(frame);
  if (LobbyScreenView.Wanted) client?.Send(Kind.LobbyScreenAck, LobbyScreenWire.Ack(frame.Message));
  else LobbyScreenView.pendingAck = frame.Message;
 }

 /// <summary>Every frame on a guest: the acknowledgement held back while the picture was not shown goes out once it is.</summary>
 internal static void FlushScreenAck() {
  if (LobbyScreenView.pendingAck > 0 && LobbyScreenView.Wanted && Connected) { client!.Send(Kind.LobbyScreenAck, LobbyScreenWire.Ack(LobbyScreenView.pendingAck)); LobbyScreenView.pendingAck = 0; }
 }

 internal static void SendLobbyPoint(float x, float y) {
  if (Connected && Lobby != null) client!.Send(Kind.LobbyPoint, LobbyScreenWire.Point(Mathf.Clamp01(x), Mathf.Clamp01(y)));
 }
}

/// <summary>Captures the host's screen at the end of a frame, after everything is drawn.</summary>
internal sealed class LobbyScreenCapture : MonoBehaviour {
 static LobbyScreenCapture? instance;
 internal static void Ensure() {
  if (instance != null) return;
  var go = new GameObject("RimCoopLobbyScreen");
  DontDestroyOnLoad(go);
  instance = go.AddComponent<LobbyScreenCapture>();
 }
 void Start() => StartCoroutine(Loop());
 IEnumerator Loop() {
  var end = new WaitForEndOfFrame();
  while (true) {
   yield return end;
   try { Session.LobbyScreenCaptureNow(); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Screen capture failed: " + e, 0x52435344); }
  }
 }
}

/// <summary>The guest's picture of the host's screen.</summary>
internal static class LobbyScreenView {
 static Texture2D? image;
 static float cursorX = -1f, cursorY = -1f, receivedAt, imageAt;
 static readonly bool flip = GenCommandLine.CommandLineArgPassed("rimcoopscreenflip");

 internal static bool HasImage => image != null;

 internal static void Show(LobbyScreen frame) {
  float now = Time.realtimeSinceStartup;
  if (frame.Jpeg.Length > 0) {
   if (image == null) image = new Texture2D(2, 2, TextureFormat.RGB24, false);
   if (!image.LoadImage(frame.Jpeg, false)) { Log.ErrorOnce("[RimCoop] The host's screen picture could not be read.", 0x52435345); return; }
   imageAt = now;
  }
  cursorX = frame.CursorX; cursorY = frame.CursorY; receivedAt = now;
 }

 internal static void OpenFull() {
  if (!Find.WindowStack.IsOpen<Dialog_HostScreen>()) Find.WindowStack.Add(new Dialog_HostScreen());
 }

 /// <summary>
 /// The picture is on screen (the full view, or the lobby window). While the guest looks at the
 /// rebuilt setup windows instead, pictures are not acknowledged: the host then sends one every few
 /// seconds only, so a recent one is at hand when the guest switches.
 /// </summary>
 internal static bool Wanted => Find.WindowStack != null && (Find.WindowStack.IsOpen<Dialog_HostScreen>() || Find.WindowStack.IsOpen<CoopMenuWindow>());
 internal static int pendingAck;

 internal static void Clear() {
  if (image != null) UnityEngine.Object.Destroy(image);
  image = null; cursorX = cursorY = -1f; pendingAck = 0;
 }

 /// <summary>Draws the picture fitted into <paramref name="rect"/>; a click marks the place for everyone. False when there is no picture yet.</summary>
 internal static bool Draw(Rect rect) {
  if (image == null) return false;
  Widgets.DrawBoxSolid(rect, Color.black);
  float scale = Math.Min(rect.width / image.width, rect.height / image.height);
  float w = image.width * scale, h = image.height * scale;
  var r = new Rect(rect.x + (rect.width - w) / 2f, rect.y + (rect.height - h) / 2f, w, h);
  if (flip) GUI.DrawTextureWithTexCoords(r, image, new Rect(0f, 1f, 1f, -1f));
  else GUI.DrawTexture(r, image, ScaleMode.StretchToFill);
  if (cursorX >= 0f && cursorY >= 0f) {
   var p = new Vector2(r.x + cursorX * r.width, r.y + cursorY * r.height);
   GUI.color = Color.black; GUI.DrawTexture(new Rect(p.x - 5f, p.y - 5f, 11f, 11f), BaseContent.WhiteTex);
   GUI.color = CoopUi.Accent; GUI.DrawTexture(new Rect(p.x - 3f, p.y - 3f, 7f, 7f), BaseContent.WhiteTex);
   GUI.color = Color.white;
  }
  float now = Time.realtimeSinceStartup;
  if (now - receivedAt > 6f) {
   var font = Text.Font; Text.Font = GameFont.Tiny;
   var note = new Rect(r.x + 6f, r.y + 6f, 260f, 22f);
   Widgets.DrawBoxSolid(note, new Color(0f, 0f, 0f, 0.7f));
   GUI.color = CoopUi.Warn; Widgets.Label(note.ContractedBy(3f), CoopUi.T("HostScreenStale", ((int)(now - imageAt)).ToString())); GUI.color = Color.white;
   Text.Font = font;
  }
  if (Mouse.IsOver(r)) {
   TooltipHandler.TipRegion(r, CoopUi.T("HostScreenPointTip"));
   var ev = Event.current;
   if (ev.type == EventType.MouseDown && ev.button == 0) {
    Session.SendLobbyPoint((ev.mousePosition.x - r.x) / r.width, (ev.mousePosition.y - r.y) / r.height);
    ev.Use();
   }
  }
  return true;
 }
}

/// <summary>The host's screen over the whole game window, with a chat line.</summary>
internal sealed class Dialog_HostScreen : Window {
 string input = "";
 public Dialog_HostScreen() {
  doCloseX = true; doCloseButton = false; closeOnClickedOutside = false; absorbInputAroundWindow = true; forcePause = false; preventCameraMotion = false;
  closeOnAccept = false; layer = WindowLayer.Dialog;
 }
 public override Vector2 InitialSize => new Vector2(UI.screenWidth, UI.screenHeight);
 protected override float Margin => 6f;

 public override void DoWindowContents(Rect rect) {
  var state = Session.Lobby;
  if (state == null || Session.Hosting || Current.ProgramState == ProgramState.Playing) { Close(); return; }
  if (Math.Abs(windowRect.width - UI.screenWidth) > 1f || Math.Abs(windowRect.height - UI.screenHeight) > 1f) windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
  float bar = 32f;
  var picture = new Rect(rect.x, rect.y + 26f, rect.width, rect.height - bar - 30f);
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? CoopUi.T("RoleHost");
  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(rect.x + 4f, rect.y, rect.width - 40f, 24f), CoopUi.T("HostScreenTitle", host, state.Page.Length > 0 ? state.Page : CoopUi.T("HostChoosing")));
  GUI.color = Color.white;
  if (!LobbyScreenView.Draw(picture)) {
   Widgets.DrawMenuSection(picture);
   CoopUi.Hint(picture.ContractedBy(16f), CoopUi.T("HostScreenWaiting"));
  }
  // The last chat line and an input, so guests can talk while they watch.
  var last = state.Chat.LastOrDefault();
  float y = rect.yMax - bar;
  float lastWidth = rect.width * 0.45f;
  if (last != null) {
   GUI.color = CoopUi.Accent; Widgets.Label(new Rect(rect.x + 4f, y + 5f, 120f, 24f), last.Author.Truncate(118f)); GUI.color = Color.white;
   Widgets.Label(new Rect(rect.x + 126f, y + 5f, lastWidth - 126f, 24f), last.Text.Truncate(lastWidth - 130f));
  }
  var field = new Rect(rect.x + lastWidth + 8f, y + 2f, rect.width - lastWidth - 100f, 28f);
  GUI.SetNextControlName("RimCoopScreenChat");
  input = Widgets.TextField(field, input);
  bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == "RimCoopScreenChat";
  if (Widgets.ButtonText(new Rect(rect.xMax - 86f, y + 2f, 84f, 28f), CoopUi.T("Send")) || enter) {
   Session.SendLobbyChat(input); input = "";
   if (enter) Event.current.Use();
  }
 }
}

/// <summary>Host: guests' markers drawn above the main menu and the setup pages.</summary>
[HarmonyPatch(typeof(UIRoot_Entry), nameof(UIRoot_Entry.UIRootOnGUI))]
static class LobbyMarkersPatch {
 static void Postfix() { try { Session.DrawLobbyMarkers(); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Lobby markers: " + e.Message, 0x52434C4D); } }
}
}
