using System.Linq;
using Verse;

namespace RimCoop.Start;

/// <summary>
/// RimCoop.dll needs Harmony loaded before it; without that the game drops the whole assembly. This one needs
/// nothing but the game: it turns Harmony on, puts it first and offers the restart.
/// </summary>
public class HarmonyCheck : Mod {
 const string Harmony = "brrainz.harmony", RimCoopId = "stickeers.rimcoop", Page = "https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077";

 public HarmonyCheck(ModContentPack content) : base(content) {
  var order = ModsConfig.ActiveModsInLoadOrder.ToList();
  int harmony = order.FindIndex(m => m.SamePackageId(Harmony, true)), self = order.FindIndex(m => m.SamePackageId(RimCoopId, true));
  if (harmony >= 0 && harmony < self) return;
  LongEventHandler.ExecuteWhenFinished(Fix);
 }

 static void Fix() {
  var mod = ModLister.GetModWithIdentifier(Harmony, true);
  if (mod == null) {
   Find.WindowStack.Add(new Dialog_MessageBox("RimCoop.Harmony.Missing".Translate(), "RimCoop.Harmony.OpenPage".Translate(),
    () => SteamUtility.OpenUrl(Page), "RimCoop.Harmony.Later".Translate()));
   return;
  }
  ModsConfig.SetActive(mod, true);
  int at = ModsConfig.ActiveModsInLoadOrder.ToList().FindIndex(m => m.SamePackageId(Harmony, true));
  if (at > 0) ModsConfig.TryReorder(at, 0, out _);
  ModsConfig.Save();
  Find.WindowStack.Add(new Dialog_MessageBox("RimCoop.Harmony.Enabled".Translate(), "RimCoop.Harmony.Restart".Translate(),
   GenCommandLine.Restart, "RimCoop.Harmony.Later".Translate()));
 }
}
