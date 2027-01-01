using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>The player's own marks on mods: favourites, tags and a note, kept in RimCoop's settings on this computer.</summary>
internal static class ModNotes {
 static string Key(ModMetaData mod) => mod.PackageIdNonUnique.ToLowerInvariant();
 static RimCoopSettings Kept => RimCoopSettings.Current;

 internal static bool Favorite(ModMetaData mod) => Kept.modFavorites.Contains(Key(mod));
 internal static string Tags(ModMetaData mod) => Kept.modTags.TryGetValue(Key(mod), out var tags) ? tags : "";
 internal static string Note(ModMetaData mod) => Kept.modNotes.TryGetValue(Key(mod), out var note) ? note : "";

 internal static void Toggle(ModMetaData mod) {
  if (!Kept.modFavorites.Remove(Key(mod))) Kept.modFavorites.Add(Key(mod));
  Save();
 }

 static void Set(Dictionary<string, string> into, ModMetaData mod, string value) {
  value = value.Trim();
  if (value.Length == 0) into.Remove(Key(mod)); else into[Key(mod)] = value;
 }

 static void Save() { try { Kept.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the mod marks: " + e.Message); } }

 internal sealed class Editor : Window {
  readonly ModMetaData mod;
  readonly Action changed;
  string tags, note;
  internal Editor(ModMetaData mod, Action changed) {
   this.mod = mod; this.changed = changed;
   tags = Tags(mod); note = Note(mod);
   doCloseX = true; absorbInputAroundWindow = true; forcePause = true; closeOnAccept = false;
  }
  public override Vector2 InitialSize => new Vector2(520f, 380f);

  public override void DoWindowContents(Rect rect) {
   var color = GUI.color;
   Text.Font = GameFont.Medium;
   Widgets.Label(new Rect(rect.x, rect.y, rect.width - 30f, 34f), mod.Name.Truncate(rect.width - 30f));
   Text.Font = GameFont.Small;
   Widgets.Label(new Rect(rect.x, rect.y + 46f, rect.width, 24f), CoopUi.T("ModList.TagsField"));
   tags = Widgets.TextField(new Rect(rect.x, rect.y + 72f, rect.width, 30f), tags, 200);
   Widgets.Label(new Rect(rect.x, rect.y + 114f, rect.width, 24f), CoopUi.T("ModList.NoteField"));
   note = Widgets.TextArea(new Rect(rect.x, rect.y + 140f, rect.width, rect.height - 190f), note);
   GUI.color = color;
   if (Widgets.ButtonText(new Rect(rect.xMax - 160f, rect.yMax - 36f, 160f, 34f), CoopUi.T("ModList.Save"))) Close();
  }

  // Closing by any way keeps what was typed.
  public override void PostClose() {
   base.PostClose();
   Set(Kept.modTags, mod, tags);
   Set(Kept.modNotes, mod, note.Length > 2000 ? note.Substring(0, 2000) : note);
   Save();
   changed();
  }
 }
}
}
