using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimCoop.Core;
using UnityEngine;
using Verse;
using Verse.Sound;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// The guide: opens once on the first start after RimCoop is installed and any time from the mod's settings or the
/// co-op window. Eight pages: what the mod is, how it works, how to host, how to join, what to check, pictures,
/// the settings and the controls. Diagrams are drawn here (no pictures to translate), the screenshots are files.
/// </summary>
public sealed class WelcomeWindow : Window {
 const int Pages = 8, Shots = 5;
 static int page, shot;
 static readonly bool[] visited = new bool[Pages];
 static readonly Texture2D?[] pictures = new Texture2D?[Shots];
 static bool picturesLoaded;
 Vector2 scroll;
 float contentHeight = 600f, bodyHeight = 500f;
 float openedAt;

 static string G(string key) => T("Guide." + key);
 static string G(string key, NamedArgument a) => T("Guide." + key, a);

 static readonly Color Blue = new Color(0.45f, 0.72f, 0.95f), Ink = new Color(0f, 0f, 0f, 0.35f);

 public WelcomeWindow() {
  doCloseX = true; doCloseButton = false; forcePause = false; absorbInputAroundWindow = true;
  closeOnClickedOutside = false; closeOnAccept = false; draggable = true; preventCameraMotion = false;
 }

 public override Vector2 InitialSize => new Vector2(Math.Min(1060f, UI.screenWidth - 30f), Math.Min(740f, UI.screenHeight - 30f));

 public static void Open() {
  if (Find.WindowStack == null || Find.WindowStack.WindowOfType<WelcomeWindow>() != null) return;
  page = 0; shot = 0;
  Find.WindowStack.Add(new WelcomeWindow());
 }

 public override void PostOpen() {
  base.PostOpen();
  openedAt = Time.realtimeSinceStartup;
  // The mark is written when the window is closed (read), not when it opens.
 }

 public override void PostClose() {
  base.PostClose();
  MarkRead();
 }

 /// <summary>The file that says this player has read the guide: in the game's Config folder, so it outlives the mod's settings.</summary>
 static string ReadMarkPath => System.IO.Path.Combine(GenFilePaths.ConfigFolderPath, "RimCoop_GuideRead.txt");
 internal static bool Read => System.IO.File.Exists(ReadMarkPath);
 static void MarkRead() {
  try { System.IO.File.WriteAllText(ReadMarkPath, "read " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " RimCoop " + Core.Wire.Version + "\n"); }
  catch (Exception e) { Log.Warning("[RimCoop] Could not write the guide's mark: " + e.Message); }
 }

 static void Save() { try { LoadedModManager.GetMod<CoopMod>()?.WriteSettings(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the guide's setting: " + e.Message); } }

 static void LoadPictures() {
  if (picturesLoaded) return;
  picturesLoaded = true;
  for (int i = 0; i < Shots; i++) pictures[i] = ContentFinder<Texture2D>.Get("RimCoop/Guide/Shot" + (i + 1), false);
 }

 // ---------------------------------------------------------------------------------------------- the frame

 public override void DoWindowContents(Rect rect) {
  LoadPictures();
  visited[page] = true;
  Title(new Rect(rect.x, rect.y, rect.width - 30f, 40f), G("Title"), G("Subtitle"));

  const float rail = 196f, footer = 40f;
  var railRect = new Rect(rect.x, rect.y + 72f, rail, rect.height - 72f - footer - 12f);
  var body = new Rect(rect.x + rail + 14f, rect.y + 72f, rect.width - rail - 14f, rect.height - 72f - footer - 12f);
  DrawRail(railRect);

  bodyHeight = body.height;
  var view = new Rect(0f, 0f, body.width - (contentHeight > body.height ? 16f : 0f), Math.Max(contentHeight, body.height));
  Widgets.BeginScrollView(body, ref scroll, view);
  var area = new Rect(0f, 0f, view.width, 0f);
  float y = page switch {
   0 => PageWelcome(area), 1 => PageHow(area), 2 => PageHost(area), 3 => PageJoin(area),
   4 => PageChecklist(area), 5 => PageShots(area), 6 => PageSettings(area), _ => PageHelp(area),
  };
  contentHeight = y + 6f;
  Widgets.EndScrollView();

  DrawFooter(new Rect(rect.x, rect.yMax - footer, rect.width, footer));
 }

 void Go(int to) { page = Mathf.Clamp(to, 0, Pages - 1); scroll = Vector2.zero; contentHeight = 0f; }

 void DrawRail(Rect r) {
  Widgets.DrawBoxSolid(r, new Color(1f, 1f, 1f, 0.03f));
  float h = Math.Min(48f, (r.height - 8f) / Pages);
  for (int i = 0; i < Pages; i++) {
   var row = new Rect(r.x + 4f, r.y + 4f + i * h, r.width - 8f, h - 3f);
   bool on = i == page;
   Widgets.DrawBoxSolid(row, on ? new Color(Accent.r, Accent.g, Accent.b, 0.18f) : Mouse.IsOver(row) ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0f));
   if (on) Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), Accent);
   Badge(new Rect(row.x + 8f, row.y + (row.height - 24f) / 2f, 24f, 24f), (i + 1).ToString(), on ? Accent : visited[i] ? Good : Subtle, 0.9f);
   GUI.color = on ? Color.white : Subtle;
   Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(row.x + 40f, row.y, row.width - 44f, row.height), G("Page" + i));
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   MouseoverSounds.DoRegion(row);
   if (Widgets.ButtonInvisible(row) && !on) { Click(); Go(i); }
  }
 }

 void DrawFooter(Rect r) {
  var settings = RimCoopSettings.Current;
  bool every = settings.welcomeEveryStart;
  var check = new Rect(r.x, r.y + 6f, 330f, 28f);
  TooltipHandler.TipRegion(check, G("EveryStartTip"));
  Widgets.CheckboxLabeled(check, G("EveryStart"), ref every, placeCheckboxNearText: true);
  if (every != settings.welcomeEveryStart) { settings.welcomeEveryStart = every; Save(); }

  float bw = 130f, gap = 8f;
  bool last = page == Pages - 1;
  var next = new Rect(r.xMax - bw, r.y, bw, r.height);
  var back = new Rect(next.x - bw - gap, r.y, bw, r.height);
  var open = new Rect(back.x - 236f - gap, r.y, 236f, r.height);
  if (SecondaryButton(open, T("OpenCoop"))) { Close(); Find.WindowStack.Add(new CoopMenuWindow()); }
  if (SecondaryButton(back, G("Back"), page > 0)) Go(page - 1);
  if (PrimaryButton(next, last ? G("Done") : G("Next"))) { if (last) Close(); else Go(page + 1); }
  Text.Font = GameFont.Tiny; GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  var hint = new Rect(r.x + 340f, r.y, open.x - r.x - 350f, r.height);
  if (hint.width > 120f && Text.CalcHeight(G("ReopenHint"), hint.width) <= hint.height + 1f) Widgets.Label(hint, G("ReopenHint"));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white; Text.Font = GameFont.Small;
 }

 // ---------------------------------------------------------------------------------------------- pieces

 /// <summary>A square number badge.</summary>
 static void Badge(Rect r, string text, Color color, float fill = 0.85f) {
  Widgets.DrawBoxSolid(r, new Color(color.r * 0.55f, color.g * 0.55f, color.b * 0.55f, fill));
  GUI.color = color; Widgets.DrawBox(r); GUI.color = Color.white;
  Text.Anchor = TextAnchor.MiddleCenter; Text.Font = r.height >= 30f ? GameFont.Medium : GameFont.Small;
  Widgets.Label(r, text);
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
 }

 static float Measure(float width, string text) => Text.CalcHeight(text, width);

 static float CardHeight(float width, string body, float extra = 0f) => CardHead + 8f + Measure(width - 2f * CardPad, body) + CardPad + extra;

 /// <summary>A card with a coloured stripe, a title and a text; returns the rectangle under the text.</summary>
 static Rect Card(Rect r, string title, string body, Color color) {
  Panel(r);
  Widgets.DrawBoxSolid(new Rect(r.x, r.y, r.width, 3f), color);
  Text.Font = GameFont.Small; GUI.color = color;
  Widgets.Label(new Rect(r.x + CardPad, r.y + 8f, r.width - 2f * CardPad, 24f), title.Truncate(r.width - 2f * CardPad));
  GUI.color = Color.white;
  float h = Measure(r.width - 2f * CardPad, body);
  GUI.color = new Color(0.88f, 0.88f, 0.88f);
  Widgets.Label(new Rect(r.x + CardPad, r.y + CardHead + 4f, r.width - 2f * CardPad, h), body);
  GUI.color = Color.white;
  return new Rect(r.x + CardPad, r.y + CardHead + 8f + h, r.width - 2f * CardPad, Math.Max(0f, r.height - CardHead - 8f - h - CardPad));
 }

 /// <summary>Two columns of cards of equal height each row; returns the next y.</summary>
 static float Grid(Rect area, float y, string[] keys, Color[] colors, int columns = 2) {
  float gap = 12f, w = (area.width - gap * (columns - 1)) / columns;
  for (int i = 0; i < keys.Length; i += columns) {
   float h = 0f;
   for (int c = 0; c < columns && i + c < keys.Length; c++) h = Math.Max(h, CardHeight(w, G(keys[i + c] + ".Text")));
   for (int c = 0; c < columns && i + c < keys.Length; c++)
    Card(new Rect(area.x + c * (w + gap), y, w, h), G(keys[i + c] + ".Title"), G(keys[i + c] + ".Text"), colors[(i + c) % colors.Length]);
   y += h + gap;
  }
  return y;
 }

 static float Heading(Rect area, float y, string text, string? lede = null) {
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(area.x, y, area.width, 32f), text);
  Text.Font = GameFont.Small;
  y += 36f;
  if (lede != null) y += Hint(new Rect(area.x, y, area.width, 60f), lede) + 10f;
  return y;
 }

 /// <summary>An arrow from a to b with a small head.</summary>
 static void Arrow(Vector2 a, Vector2 b, Color color, float width = 2f) {
  Widgets.DrawLine(a, b, color, width);
  var dir = (b - a).normalized;
  var side = new Vector2(-dir.y, dir.x);
  Widgets.DrawLine(b, b - dir * 9f + side * 5f, color, width);
  Widgets.DrawLine(b, b - dir * 9f - side * 5f, color, width);
 }

 static void Label(Rect r, string text, TextAnchor anchor, Color color, GameFont font = GameFont.Small) {
  Text.Font = font; Text.Anchor = anchor; GUI.color = color;
  Widgets.Label(r, text);
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
 }

 /// <summary>A drawing of a game control: a dark box, a frame and a text.</summary>
 static void Mock(Rect r, string text, Color frame, bool field = false) {
  Widgets.DrawBoxSolid(r, field ? new Color(0.05f, 0.05f, 0.05f, 0.85f) : new Color(0.16f, 0.16f, 0.16f, 0.95f));
  GUI.color = frame; Widgets.DrawBox(r, field ? 1 : 2); GUI.color = Color.white;
  Label(r, text.Truncate(r.width - 8f), TextAnchor.MiddleCenter, field ? new Color(0.9f, 0.9f, 0.9f) : Color.white);
 }

 static void Picture(Rect r, int index) {
  Widgets.DrawBoxSolid(r.ExpandedBy(3f), Ink);
  var texture = pictures[index];
  if (texture != null) GUI.DrawTexture(r, texture, ScaleMode.ScaleAndCrop);
  else Widgets.DrawBoxSolid(r, new Color(1f, 1f, 1f, 0.05f));
  GUI.color = new Color(Accent.r, Accent.g, Accent.b, 0.7f); Widgets.DrawBox(r.ExpandedBy(3f)); GUI.color = Color.white;
 }

 // ---------------------------------------------------------------------------------------------- pages

 float PageWelcome(Rect a) {
  float y = 0f;
  float pic = Math.Min(a.width * 0.5f, 460f);
  var image = new Rect(a.x + 3f, y + 3f, pic, pic * 9f / 16f);
  Picture(image, 0);
  float tx = image.xMax + 22f, tw = a.width - tx - 4f;
  Text.Font = GameFont.Medium; GUI.color = Accent;
  Widgets.Label(new Rect(tx, y, tw, 34f), G("Welcome.Headline"));
  Text.Font = GameFont.Small; GUI.color = Color.white;
  float h = Measure(tw, G("Welcome.Lede"));
  Widgets.Label(new Rect(tx, y + 40f, tw, h), G("Welcome.Lede"));
  float ty = y + 48f + h;
  foreach (var key in new[] { "Welcome.Tag1", "Welcome.Tag2", "Welcome.Tag3" }) {
   var tag = new Rect(tx, ty, Math.Min(tw, 260f), 26f);
   Mock(tag, G(key), Good);
   ty += 32f;
  }
  y = Math.Max(image.yMax + 18f, ty + 6f);
  return Grid(a, y, new[] { "Feature1", "Feature2", "Feature3", "Feature4" }, new[] { Accent, Blue, Good, Warn });
 }

 float PageHow(Rect a) {
  float y = Heading(a, 0f, G("Page1"), G("How.Lede"));
  // Diagram: one host in the middle of the left, guests on the right, arrows both ways.
  float dh = 236f;
  var frame = new Rect(a.x, y, a.width, dh);
  Panel(frame);
  var host = new Rect(frame.x + 28f, y + 28f, Math.Min(280f, frame.width * 0.34f), dh - 56f);
  Widgets.DrawBoxSolid(host, new Color(Accent.r, Accent.g, Accent.b, 0.13f));
  GUI.color = Accent; Widgets.DrawBox(host, 2); GUI.color = Color.white;
  Label(new Rect(host.x, host.y + 8f, host.width, 26f), G("How.Host"), TextAnchor.MiddleCenter, Accent, GameFont.Medium);
  Label(new Rect(host.x + 8f, host.y + 38f, host.width - 16f, 40f), G("How.HostSub"), TextAnchor.UpperCenter, Subtle);
  var world = new Rect(host.x + 20f, host.y + 90f, host.width - 40f, host.height - 110f);
  Mock(world, G("How.World"), Good);
  float gw = Math.Min(250f, frame.width * 0.3f), gx = frame.xMax - gw - 28f;
  for (int i = 0; i < 2; i++) {
   var guest = new Rect(gx, y + 22f + i * 102f, gw, 88f);
   Widgets.DrawBoxSolid(guest, new Color(Blue.r, Blue.g, Blue.b, 0.1f));
   GUI.color = Blue; Widgets.DrawBox(guest, 2); GUI.color = Color.white;
   Label(new Rect(guest.x, guest.y + 6f, guest.width, 24f), G("How.Guest", i + 1), TextAnchor.MiddleCenter, Blue);
   Label(new Rect(guest.x + 6f, guest.y + 32f, guest.width - 12f, 50f), G("How.GuestSub"), TextAnchor.UpperCenter, Subtle, GameFont.Tiny);
   float my = guest.y + guest.height / 2f;
   float x0 = host.xMax + 6f, x1 = guest.x - 6f, mid = (x0 + x1) / 2f;
   Arrow(new Vector2(x1, my - 12f), new Vector2(x0, my - 12f), Blue);
   Arrow(new Vector2(x0, my + 12f), new Vector2(x1, my + 12f), Good);
   if (i == 0) {
    Label(new Rect(mid - 110f, my - 36f, 220f, 20f), G("How.Orders"), TextAnchor.MiddleCenter, Blue, GameFont.Tiny);
    Label(new Rect(mid - 110f, my + 16f, 220f, 20f), G("How.State"), TextAnchor.MiddleCenter, Good, GameFont.Tiny);
   }
  }
  y += dh + 14f;
  return Grid(a, y, new[] { "How.C1", "How.C2", "How.C3" }, new[] { Accent, Blue, Good }, 3);
 }

 /// <summary>A row of numbered steps joined by arrows, each with a drawing under its text.</summary>
 static float Steps(Rect a, float y, string[] keys, Action<Rect, int>[] mocks) {
  float gap = 30f, w = (a.width - gap * (keys.Length - 1)) / keys.Length;
  float h = 0f;
  for (int i = 0; i < keys.Length; i++) h = Math.Max(h, CardHeight(w, G(keys[i] + ".Text"), 56f));
  for (int i = 0; i < keys.Length; i++) {
   var card = new Rect(a.x + i * (w + gap), y, w, h);
   var inner = Card(card, "      " + G(keys[i] + ".Title"), G(keys[i] + ".Text"), Accent);
   Badge(new Rect(card.x + 8f, card.y + 7f, 24f, 22f), (i + 1).ToString(), Accent);
   mocks[i](new Rect(card.x + CardPad, card.yMax - 52f, card.width - 2f * CardPad, 40f), i);
   if (i < keys.Length - 1) Arrow(new Vector2(card.xMax + 5f, card.center.y), new Vector2(card.xMax + gap - 5f, card.center.y), Accent, 3f);
  }
  return y + h + 14f;
 }

 float PageHost(Rect a) {
  float y = Heading(a, 0f, G("Page2"), G("Host.Lede"));
  y = Steps(a, y, new[] { "Host.S1", "Host.S2", "Host.S3" }, new Action<Rect, int>[] {
   (r, i) => Mock(new Rect(r.x + r.width * 0.15f, r.y, r.width * 0.7f, r.height), T("MainMenuButton"), Good),
   (r, i) => { Mock(new Rect(r.x, r.y, r.width * 0.5f - 3f, r.height), "482 913", Accent, true); Mock(new Rect(r.center.x + 3f, r.y, r.width * 0.5f - 3f, r.height), T("OpenLobby"), Accent); },
   (r, i) => { Mock(new Rect(r.x, r.y, r.width * 0.5f - 3f, r.height), G("Mock.New"), Good); Mock(new Rect(r.center.x + 3f, r.y, r.width * 0.5f - 3f, r.height), G("Mock.Load"), Blue); },
  });
  Text.Font = GameFont.Small; GUI.color = Accent;
  Widgets.Label(new Rect(a.x, y, a.width, 26f), G("Host.WaysTitle"));
  GUI.color = Color.white;
  y += 30f;
  y = Grid(a, y, new[] { "Host.W1", "Host.W2", "Host.W3" }, new[] { Blue, Good, Warn }, 3);
  if (SecondaryButton(new Rect(a.x, y, 320f, 34f), G("Host.Open"))) { Close(); Find.WindowStack.Add(new CoopMenuWindow()); }
  return y + 40f;
 }

 float PageJoin(Rect a) {
  float y = Heading(a, 0f, G("Page3"), G("Join.Lede"));
  y = Lane(a, y, G("Join.SteamTitle"), Blue, new[] { "Join.A1", "Join.A2", "Join.A3" });
  y = Lane(a, y, G("Join.IpTitle"), Good, new[] { "Join.B1", "Join.B2", "Join.B3" });
  float h = CardHeight(a.width, G("Join.After.Text"));
  Card(new Rect(a.x, y, a.width, h), G("Join.After.Title"), G("Join.After.Text"), Warn);
  y += h + 12f;
  if (SecondaryButton(new Rect(a.x, y, 320f, 34f), G("Join.Open"))) { Close(); Find.WindowStack.Add(new CoopMenuWindow(join: true)); }
  return y + 40f;
 }

 /// <summary>A named way of joining: three short steps in a row.</summary>
 static float Lane(Rect a, float y, string title, Color color, string[] keys) {
  Widgets.DrawBoxSolid(new Rect(a.x, y, 4f, 24f), color);
  Label(new Rect(a.x + 12f, y, a.width, 24f), title, TextAnchor.MiddleLeft, color);
  y += 30f;
  float gap = 30f, w = (a.width - gap * 2f) / 3f, h = 0f;
  for (int i = 0; i < 3; i++) h = Math.Max(h, CardHeight(w, G(keys[i] + ".Text")) - 4f);
  for (int i = 0; i < 3; i++) {
   var card = new Rect(a.x + i * (w + gap), y, w, h);
   Card(card, "      " + G(keys[i] + ".Title"), G(keys[i] + ".Text"), color);
   Badge(new Rect(card.x + 8f, card.y + 7f, 24f, 22f), (i + 1).ToString(), color);
   if (i < 2) Arrow(new Vector2(card.xMax + 5f, card.center.y), new Vector2(card.xMax + gap - 5f, card.center.y), color, 3f);
  }
  return y + h + 16f;
 }

 float PageChecklist(Rect a) {
  float y = Heading(a, 0f, G("Page4"), G("Check.Lede"));
  float w = a.width;
  for (int i = 1; i <= 6; i++) {
   string title = G("Check.I" + i + ".Title"), text = G("Check.I" + i + ".Text");
   float th = Measure(w - 64f, text), h = Math.Max(52f, 30f + th + 10f);
   var row = new Rect(a.x, y, w, h);
   Panel(row);
   var tick = new Rect(row.x + 12f, row.y + (row.height - 28f) / 2f, 28f, 28f);
   Widgets.DrawBoxSolid(tick, new Color(Good.r * 0.5f, Good.g * 0.5f, Good.b * 0.5f, 0.9f));
   GUI.color = Good; Widgets.DrawBox(tick); GUI.color = Color.white;
   Label(tick, "✓", TextAnchor.MiddleCenter, Good, GameFont.Medium);
   Label(new Rect(row.x + 52f, row.y + 6f, w - 64f, 24f), title, TextAnchor.MiddleLeft, Color.white);
   GUI.color = Subtle;
   Widgets.Label(new Rect(row.x + 52f, row.y + 28f, w - 64f, th), text);
   GUI.color = Color.white;
   y += h + 8f;
  }
  float wh = CardHeight(w, G("Check.Warn.Text"));
  Card(new Rect(a.x, y + 4f, w, wh), G("Check.Warn.Title"), G("Check.Warn.Text"), Warn);
  return y + wh + 8f;
 }

 float PageShots(Rect a) {
  float y = Heading(a, 0f, G("Page5"), G("Shots.Lede"));
  float width = Math.Max(240f, Math.Min(Math.Min(a.width - 30f, 700f), (bodyHeight - y - 170f - Measure(a.width - 60f, G("Shot" + (shot + 1) + ".Text"))) * 16f / 9f));
  var big = new Rect(a.x + (a.width - width) / 2f, y + 3f, width, width * 9f / 16f);
  Picture(big, shot);
  y = big.yMax + 14f;
  Label(new Rect(a.x, y, a.width, 26f), G("Shot" + (shot + 1) + ".Title"), TextAnchor.MiddleCenter, Accent, GameFont.Medium);
  y += 32f;
  float h = Measure(a.width - 60f, G("Shot" + (shot + 1) + ".Text"));
  Label(new Rect(a.x + 30f, y, a.width - 60f, h), G("Shot" + (shot + 1) + ".Text"), TextAnchor.UpperCenter, new Color(0.88f, 0.88f, 0.88f));
  y += h + 14f;
  float tw = Math.Min(132f, (a.width - 4f * 10f) / Shots), th = tw * 9f / 16f, x = a.x + (a.width - (tw * Shots + 10f * (Shots - 1))) / 2f;
  for (int i = 0; i < Shots; i++) {
   var thumb = new Rect(x + i * (tw + 10f), y, tw, th);
   var texture = pictures[i];
   if (texture != null) GUI.DrawTexture(thumb, texture, ScaleMode.ScaleAndCrop);
   if (i != shot) Widgets.DrawBoxSolid(thumb, new Color(0f, 0f, 0f, Mouse.IsOver(thumb) ? 0.15f : 0.45f));
   GUI.color = i == shot ? Accent : CardOutline; Widgets.DrawBox(thumb, i == shot ? 2 : 1); GUI.color = Color.white;
   MouseoverSounds.DoRegion(thumb);
   if (Widgets.ButtonInvisible(thumb)) { Click(); shot = i; }
  }
  return y + th + 10f;
 }

 static readonly Color CardOutline = new Color(1f, 1f, 1f, 0.2f);

 float PageSettings(Rect a) {
  float y = Heading(a, 0f, G("Page6"), G("Settings.Lede"));
  var colors = new[] { Blue, Good, Accent, Warn };
  string[] tabs = { "Player", "Game", "Host", "Cheats" };
  int[] counts = { 5, 5, 4, 2 };
  float gap = 12f, w = (a.width - gap) / 2f;
  for (int row = 0; row < 2; row++) {
   float h = 0f;
   for (int c = 0; c < 2; c++) {
    int t = row * 2 + c;
    float sum = CardHead + 10f;
    for (int i = 1; i <= counts[t]; i++) sum += Measure(w - 2f * CardPad - 14f, G("Settings." + tabs[t] + i)) + 4f;
    h = Math.Max(h, sum + CardPad);
   }
   for (int c = 0; c < 2; c++) {
    int t = row * 2 + c;
    var card = new Rect(a.x + c * (w + gap), y, w, h);
    Panel(card);
    Widgets.DrawBoxSolid(new Rect(card.x, card.y, card.width, 3f), colors[t]);
    Label(new Rect(card.x + CardPad, card.y + 7f, card.width - 2f * CardPad, 24f), G("Settings.Tab") + ": " + T("Settings." + tabs[t]), TextAnchor.MiddleLeft, colors[t]);
    float ly = card.y + CardHead + 8f;
    for (int i = 1; i <= counts[t]; i++) {
     string line = G("Settings." + tabs[t] + i);
     float lh = Measure(card.width - 2f * CardPad - 14f, line);
     Widgets.DrawBoxSolid(new Rect(card.x + CardPad, ly + 7f, 5f, 5f), colors[t]);
     GUI.color = new Color(0.88f, 0.88f, 0.88f);
     Widgets.Label(new Rect(card.x + CardPad + 14f, ly, card.width - 2f * CardPad - 14f, lh), line);
     GUI.color = Color.white;
     ly += lh + 4f;
    }
   }
   y += h + gap;
  }
  if (PrimaryButton(new Rect(a.x, y, 340f, 38f), G("Settings.Open"))) {
   var mod = LoadedModManager.GetMod<CoopMod>();
   if (mod != null) { Close(); Find.WindowStack.Add(new Dialog_ModSettings(mod)); }
  }
  return y + 46f;
 }

 float PageHelp(Rect a) {
  float y = Heading(a, 0f, G("Page7"));
  float gap = 12f, w = (a.width - gap) / 2f;
  string[] keys = { "Alt", "Enter", "Tab", "Mini" };
  string[] caps = { "Alt + " + G("Help.Click"), "Enter", G("Help.TabCap"), G("Help.MiniCap") };
  float h = CardHead + 10f;
  var heights = new float[4];
  for (int i = 0; i < 4; i++) { heights[i] = Math.Max(30f, Measure(w - 2f * CardPad - 150f, G("Help." + keys[i]))); h += heights[i] + 8f; }
  var controls = new Rect(a.x, y, w, h + CardPad);
  Panel(controls); Widgets.DrawBoxSolid(new Rect(controls.x, controls.y, controls.width, 3f), Accent);
  Label(new Rect(controls.x + CardPad, controls.y + 7f, controls.width - 2f * CardPad, 24f), G("Help.ControlsTitle"), TextAnchor.MiddleLeft, Accent);
  float cy = controls.y + CardHead + 8f;
  for (int i = 0; i < 4; i++) {
   Mock(new Rect(controls.x + CardPad, cy, 132f, 28f), caps[i], Accent, true);
   GUI.color = new Color(0.88f, 0.88f, 0.88f);
   Widgets.Label(new Rect(controls.x + CardPad + 142f, cy + 2f, w - 2f * CardPad - 150f, heights[i]), G("Help." + keys[i]));
   GUI.color = Color.white;
   cy += heights[i] + 8f;
  }
  var fix = new Rect(a.x + w + gap, y, w, controls.height);
  Panel(fix); Widgets.DrawBoxSolid(new Rect(fix.x, fix.y, fix.width, 3f), Warn);
  Label(new Rect(fix.x + CardPad, fix.y + 7f, fix.width - 2f * CardPad, 24f), G("Help.FixTitle"), TextAnchor.MiddleLeft, Warn);
  float fy = fix.y + CardHead + 8f;
  for (int i = 1; i <= 4; i++) {
   string line = G("Help.Fix" + i);
   float lh = Measure(fix.width - 2f * CardPad - 14f, line);
   Widgets.DrawBoxSolid(new Rect(fix.x + CardPad, fy + 7f, 5f, 5f), Warn);
   GUI.color = new Color(0.88f, 0.88f, 0.88f);
   Widgets.Label(new Rect(fix.x + CardPad + 14f, fy, fix.width - 2f * CardPad - 14f, lh), line);
   GUI.color = Color.white;
   fy += lh + 6f;
  }
  fix.height = Math.Max(fix.height, fy - fix.y + CardPad);
  y += Math.Max(controls.height, fix.height) + 16f;
  float bw = (a.width - 2f * gap) / 3f;
  if (SecondaryButton(new Rect(a.x, y, bw, 36f), T("OpenLogs"))) CoopLog.OpenFolder();
  if (SecondaryButton(new Rect(a.x + bw + gap, y, bw, 36f), G("Help.Issues"))) Application.OpenURL("https://github.com/iamakhnach/RimCoop/issues/new/choose");
  if (PrimaryButton(new Rect(a.xMax - bw, y, bw, 36f), G("Help.Play"))) { Close(); Find.WindowStack.Add(new CoopMenuWindow()); }
  return y + 44f;
 }

 // ---------------------------------------------------------------------------------------------- first start

 static bool autoChecked;
 static float readyAt = -1f;

 /// <summary>Every frame: opens the guide on the main menu on the first start after the install (or on every start when the player asked for it).</summary>
 internal static void Update() {
#if RIMCOOP_QA
  return;
#else
  if (autoChecked) return;
  if (!LoadingPanel.StartupDone || Current.ProgramState != ProgramState.Entry || Find.WindowStack == null || RimCoopSettings.Current == null) return;
  if (readyAt < 0f) { readyAt = Time.realtimeSinceStartup + 1.2f; return; }
  if (Time.realtimeSinceStartup < readyAt) return;
  var settings = RimCoopSettings.Current;
  if (Read && !settings.welcomeEveryStart) { autoChecked = true; return; }
  // A join that waits for a restart for the host's mods: not this time.
  if (settings.pendingJoin.Length > 0 || Session.Connected) { autoChecked = true; return; }
  // Another window is open (the Steam notice, a message): wait until the player closes it.
  if (Find.WindowStack.Windows.Count > 0) return;
  autoChecked = true;
  Open();
#endif
 }
}
}
