using System;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Everyone hears the host's music: the host's song and the place in it travel with the cursor, and guests play
/// that instead of choosing their own. Volume stays each player's own. Sound only: nothing here touches the game.
/// </summary>
internal static class SharedMusic {
 const float AllowedDrift = 3f, SeekPause = 5f;
 static readonly System.Reflection.FieldInfo audioSource = AccessTools.Field(typeof(MusicManagerPlay), "audioSource");
 static readonly System.Reflection.PropertyInfo currentSong = AccessTools.Property(typeof(MusicManagerPlay), "CurrentSong");
 static readonly System.Reflection.FieldInfo clipField = AccessTools.Field(typeof(SongDef), "clip");
 static CursorInfo? seen;
 static float seenAt, nextSeek;

 /// <summary>The host's cursor while it reports the music; null for the host and while nothing is known.</summary>
 static CursorInfo? Leader =>
  !Session.Hosting && Session.LockstepInputActive ? Session.OtherCursors.FirstOrDefault(c => c.Color == 0 && c.ReportsMusic) : null;

 internal static bool Following => Leader != null;

 // The audio types are reached by reflection: the mod references no audio assembly, which the games 1.6 and 1.7
 // lay out differently.
 static object? Source(MusicManagerPlay manager) {
  var source = audioSource?.GetValue(manager);
  return source is UnityEngine.Object unity && unity != null ? source : null;
 }
 static float Number(object of, string property) => (float)AccessTools.Property(of.GetType(), property).GetValue(of, null);

 /// <summary>Host: what is playing now.</summary>
 internal static void Capture(CursorInfo c) {
  var manager = Find.MusicManagerPlay;
  if (!Session.Hosting || manager == null) return;
  c.ReportsMusic = true;
  if (!manager.IsPlaying || !(currentSong?.GetValue(manager) is SongDef song) || !(Source(manager) is { } source)) return;
  c.Song = song.defName;
  c.SongTime = Math.Max(0f, Number(source, "time"));
 }

 /// <summary>Guest, after the game's own music update.</summary>
 internal static void Follow(MusicManagerPlay manager) {
  var host = Leader;
  if (host == null) return;
  float now = Time.realtimeSinceStartup;
  if (!ReferenceEquals(host, seen)) { seen = host; seenAt = now; }
  if (host.Song.Length == 0) { if (manager.IsPlaying) manager.Stop(); return; }
  var song = DefDatabase<SongDef>.GetNamedSilentFail(host.Song);
  if (song == null || !(clipField?.GetValue(song) is { } clip)) return;
  float at = host.SongTime + (now - seenAt);
  if (at >= Number(clip, "length") - 2f) return;   // almost over: wait for the host's next song
  bool same = manager.IsPlaying && currentSong?.GetValue(manager) as SongDef == song;
  if (!same) { manager.ForcePlaySong(song, false); nextSeek = 0f; }
  if (now < nextSeek || !(Source(manager) is { } source) || Math.Abs(Number(source, "time") - at) <= AllowedDrift) return;
  nextSeek = now + SeekPause;
  AccessTools.Property(source.GetType(), "time").SetValue(source, Math.Max(0f, at), null);
 }
}

[HarmonyPatch(typeof(MusicManagerPlay), nameof(MusicManagerPlay.MusicUpdate))]
static class SharedMusicUpdatePatch {
 static void Postfix(MusicManagerPlay __instance) {
  try { SharedMusic.Follow(__instance); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not play the host's music: " + e.Message, 0x4D555349); }
 }
}

/// <summary>A guest following the host does not pick songs of its own.</summary>
[HarmonyPatch(typeof(MusicManagerPlay), "StartNewSong")]
static class SharedMusicChoicePatch {
 static bool Prefix() => !SharedMusic.Following;
}
}
