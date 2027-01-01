using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>The refraction wall asks for its far end from inside the game: every computer gets the cursor, and the place
/// chosen stayed on the computer that clicked. The choice is sent; the first one to arrive builds the wall.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicRefractionPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.Projectile_Refraction") is { } t ? AccessTools.DeclaredMethod(t, "BeginTargetingWithVerb") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(Thing __instance, ref Action<LocalTargetInfo> action) {
  if (!Session.LockstepControllingClock) return;
  var wall = __instance;
  action = target => Send(wall, target.Cell);
 }
 internal static void Send(Thing wall, IntVec3 cell) {
  if (wall == null || wall.Destroyed || AccessTools.Field(wall.GetType(), "wallActive")?.GetValue(wall) is true) return;
  AccessTools.Field(wall.GetType(), "secondTarget")?.SetValue(wall, new LocalTargetInfo(cell));
 }
}

/// <summary>A cast techno turret writes its strength into the shared definitions of the turret and its gun. Those are not
/// saved and live as long as the program, so a computer that had seen a turret cast had a stronger one than a computer
/// that had just joined. Every load starts from the definitions as the mod ships them.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicTurretDefsPatch {
 static readonly string[] Guns = { "Gun_Mark-IV", "Gun_Mark-IV_RL", "Gun_Mark-IV_RL_MTR" };
 static readonly string[] Turrets = { "TM_TechnoTurret_Base", "TM_TechnoTurret_Base_RL", "TM_TechnoTurret_Base_RL_MTR" };
 static List<Action>? restore;

 static bool Prepare() => AccessTools.TypeByName("TorannMagic.Projectile_TechnoTurret") != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };

 static void Prefix() {
  if (restore == null) { restore = Collect(); return; }
  foreach (var action in restore) action();
 }

 static List<Action> Collect() {
  var result = new List<Action>();
  foreach (var name in Guns.Concat(Turrets)) {
   if (DefDatabase<ThingDef>.GetNamedSilentFail(name) is not { } def) continue;
   var stats = def.statBases?.Select(s => (s.stat, s.value)).ToList();
   if (stats != null) result.Add(() => def.statBases = stats.Select(s => new StatModifier { stat = s.stat, value = s.value }).ToList());
   if (Guns.Contains(name) && def.Verbs.FirstOrDefault() is { } verb) {
    var (burst, warmup, range) = (verb.burstShotCount, verb.warmupTime, verb.range);
    result.Add(() => { verb.burstShotCount = burst; verb.warmupTime = warmup; verb.range = range; });
   }
   if (Turrets.Contains(name) && def.building is { } building) {
    var (gun, cooldown) = (building.turretGunDef, building.turretBurstCooldownTime);
    result.Add(() => { building.turretGunDef = gun; building.turretBurstCooldownTime = cooldown; });
   }
  }
  return result;
 }
}

/// <summary>A RimWorld of Magic, the living wall: it looks for a target and a path on threads of its own, and the answer
/// arrives at a different tick on every computer. In a shared game the same work is done on the spot.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicThreadPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.FlyingObject_LivingWall") is { } t ? AccessTools.DeclaredMethod(t, "TickInterval") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var create = AccessTools.Constructor(typeof(Thread), new[] { typeof(ThreadStart) });
  foreach (var i in instructions) {
   if (i.opcode == OpCodes.Newobj && Equals(i.operand, create)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(TorannMagicThreadPatch), nameof(Make)); }
   yield return i;
  }
 }
 public static Thread Make(ThreadStart work) {
  if (!Session.LockstepControllingClock) return new Thread(work);
  work();
  return new Thread(() => { });
 }
}

/// <summary>Spells and portals that open the world map from inside the game: every computer would get the cursor, and each
/// choice would happen on that computer alone. They are refused in a shared game.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicWorldTargetPatch {
 static IEnumerable<MethodBase> Methods() {
  var owner = AccessTools.TypeByName("TorannMagic.TorannMagicMod");
  if (owner == null) yield break;
  foreach (var type in AccessTools.GetTypesFromAssembly(owner.Assembly))
   if (AccessTools.DeclaredMethod(type, "StartChoosingDestination") is { } method && method.ReturnType == typeof(void) && method.GetMethodBody() != null) yield return method;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static bool Prefix() {
  if (!Session.LockstepControllingClock) return true;
  Session.Notify("This spell picks a place on the world map and does not work in a co-op game yet");
  return false;
 }
}

/// <summary>The techno bit fires from the place where it was last drawn. Only a computer whose camera sees the mage draws
/// it, with a random sway, so the shot left from a different point on every computer. In a shared game it leaves from
/// the same point beside the mage's cell.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicTechnoBitPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.HediffComp_TechnoBit") is { } t ? AccessTools.DeclaredMethod(t, "CompPostTick") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(HediffComp __instance) {
  if (!Session.LockstepControllingClock || __instance.Pawn is not { } pawn) return;
  var comp = pawn.AllComps.FirstOrDefault(c => c.GetType().FullName == "TorannMagic.CompAbilityUserMagic");
  if (comp == null) return;
  var from = pawn.Position.ToVector3Shifted();
  from.x -= 0.5f;
  from.z += 0.45f;
  from.y = Altitudes.AltitudeFor((AltitudeLayer)28);
  AccessTools.Field(comp.GetType(), "bitPosition")?.SetValue(comp, from);
 }
}

/// <summary>Weapon damage of a pawn is kept for some 40 seconds and also filled by tooltips, so computers kept different
/// numbers. In a shared game it is counted anew.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicDamageCachePatch {
 static readonly string[] Names = { "GetSkillDamage", "GetSkillDamage_Melee", "GetSkillDamage_Range" };
 static IEnumerable<MethodBase> Methods() {
  if (AccessTools.TypeByName("TorannMagic.TM_Calc") is not { } calc) yield break;
  foreach (var name in Names) if (AccessTools.GetDeclaredMethods(calc).FirstOrDefault(m => m.Name == name) is { } method) yield return method;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static void Prefix(MethodBase __originalMethod) {
  if (!Session.LockstepControllingClock) return;
  var timer = __originalMethod.Name == "GetSkillDamage" ? "DamageCacheTimer" : __originalMethod.Name.EndsWith("Melee", StringComparison.Ordinal) ? "DamageCacheTimer_Melee" : "DamageCacheTimer_Ranged";
  AccessTools.Field(__originalMethod.DeclaringType, timer)?.SetValue(null, 0);
 }
}

/// <summary>Leaps, dashes, storms and some other abilities send the flying caster from a queued long event. It ran on a
/// later frame, outside the shared clock, after a different number of ticks on every computer. In a shared game it waits
/// for the end of the tick instead: the mod puts it off so as not to remove the caster in the middle of the cast.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class TorannMagicFlyerEventPatch {
 static Game? game;
 static readonly List<Action> waiting = new List<Action>();

 static bool Prefix(Action action, string textKey) {
  if (textKey != "LaunchingFlyer" || action == null || !Session.InSimulation) return true;
  if (!ReferenceEquals(game, Current.Game)) { waiting.Clear(); game = Current.Game; }
  waiting.Add(action);
  return false;
 }

 internal static void Run() {
  if (waiting.Count == 0) return;
  var run = waiting.ToArray();
  waiting.Clear();
  if (!ReferenceEquals(game, Current.Game)) return;
  foreach (var action in run)
   try { action(); }
   catch (Exception e) { Log.Error("[RimCoop] A RimWorld of Magic, launching a flying caster failed: " + e); }
 }
}

[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
static class TorannMagicFlyerTickPatch {
 static void Postfix() { if (Session.InSimulation) TorannMagicFlyerEventPatch.Run(); }
}

/// <summary>The arcane forge writes the copied item into one recipe that every forge shares. That recipe outlives a
/// loaded game, so the host kept the last copy while a player who had just started the game had the empty one. It is
/// put back before every game is loaded, and the forges fill it again from the save, with the same random choice.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicForgeRecipePatch {
 static RecipeDef? recipe;
 static List<IngredientCount>? ingredients;
 static float work;
 static string? description, label;
 static ThingDef? unfinished;
 static List<ThingDefCountClass>? products;

 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
 static void Prefix() {
  if (recipe == null) {
   // The first game of this run: no forge has written into the recipe yet.
   recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("ArcaneForge_Replication");
   if (recipe == null) return;
   ingredients = recipe.ingredients == null ? null : new List<IngredientCount>(recipe.ingredients);
   work = recipe.workAmount;
   description = recipe.description;
   label = recipe.label;
   unfinished = recipe.unfinishedThingDef;
   products = recipe.products;
   return;
  }
  if (ingredients != null) { recipe.ingredients.Clear(); recipe.ingredients.AddRange(ingredients); }
  recipe.workAmount = work;
  recipe.description = description;
  recipe.label = label;
  recipe.unfinishedThingDef = unfinished;
  recipe.products = products;
 }
}

[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicForgeRandomPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.Building_TMArcaneForge") is { } t ? AccessTools.DeclaredMethod(t, "RestoreForgeRecipeAfterLoad") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(Thing __instance) => Rand.PushState(__instance.thingIDNumber);
 static void Finalizer() => Rand.PopState();
}

/// <summary>The mod aims leaps, spirits, beams and effects from where a pawn is drawn. The drawn place is smoothed from
/// frame to frame and moves only while this computer's camera shows the pawn, so flying things and targets came out
/// different. Inside the shared simulation the mod's code gets the place from the pawn's path instead.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicDrawPosPatch {
 static List<MethodBase>? found;

 static bool Reads(object? operand) => operand is MethodInfo { Name: "get_DrawPos" } m && (typeof(Thing).IsAssignableFrom(m.DeclaringType) || m.DeclaringType == typeof(Pawn_DrawTracker));

 static List<MethodBase> Methods() {
  if (found != null) return found;
  found = new List<MethodBase>();
  var owner = AccessTools.TypeByName("TorannMagic.TorannMagicMod");
  if (owner == null) return found;
  foreach (var type in AccessTools.GetTypesFromAssembly(owner.Assembly)) {
   if (type.ContainsGenericParameters) continue;
   foreach (var method in AccessTools.GetDeclaredMethods(type)) {
    if (method.Name == "get_DrawPos" || method.ContainsGenericParameters) continue;
    try {
     if (method.GetMethodBody() != null && PatchProcessor.ReadMethodBody(method).Any(i => Reads(i.Value))) found.Add(method);
    }
    catch (Exception e) { Log.Warning("[RimCoop] A RimWorld of Magic, could not read " + type.Name + "." + method.Name + ": " + e.Message); }
   }
  }
  return found;
 }
 static bool Prepare() => Methods().Count > 0;
 static IEnumerable<MethodBase> TargetMethods() => Methods();

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var thing = AccessTools.Method(typeof(SimDrawPos), nameof(SimDrawPos.Of));
  var tracker = AccessTools.Method(typeof(TorannMagicDrawPosPatch), nameof(OfTracker));
  foreach (var i in instructions) {
   if (i.opcode == OpCodes.Callvirt && Reads(i.operand)) { i.opcode = OpCodes.Call; i.operand = ((MethodInfo)i.operand).DeclaringType == typeof(Pawn_DrawTracker) ? tracker : thing; }
   yield return i;
  }
 }

 static FieldInfo? owned;
 public static UnityEngine.Vector3 OfTracker(Pawn_DrawTracker drawer) {
  owned ??= AccessTools.Field(typeof(Pawn_DrawTracker), "pawn");
  return Session.InSimulation && owned?.GetValue(drawer) is Pawn pawn ? SimDrawPos.Of(pawn) : drawer.DrawPos;
 }
}

/// <summary>The number of a techno weapon or a specialist's weapon copy was drawn at random every time a save was
/// loaded, so computers numbered the same weapon differently. The same name now gives the same number.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicWeaponIdPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.TorannMagicMod+TechnoWeapon_ThingID") is { } t ? AccessTools.DeclaredMethod(t, "Postfix") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(string thingID) => Rand.PushState(GenText.StableStringHash(thingID));
 static void Finalizer() => Rand.PopState();
}

/// <summary>Reading the fertility of a cell under the cursor moved the time of the last growth mote, which decides
/// whether the shared simulation draws random numbers for one. Only the simulation moves it now.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGrowthMotePatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.ModOptions.Constants") is { } t ? AccessTools.DeclaredMethod(t, "SetLastGrowthMoteTick") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

/// <summary>"Incite passion" asks for the skill with a menu of its own opened by a right click on the button. The order
/// menu handling took it for a right click on the map, looked for the skill among the orders and refused it. The skill
/// chosen is sent.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch(typeof(FloatMenuOption), nameof(FloatMenuOption.Chosen))]
static class TorannMagicPassionPatch {
 static bool Prepare() => AccessTools.TypeByName("TorannMagic.TM_Action") != null;

 [HarmonyPriority(Priority.First)]
 static bool Prefix(FloatMenuOption __instance, FloatMenu floatMenu) {
  if (!MpApi.MpBridge.Capturing || __instance.action?.Target is not { } closure) return true;
  if (__instance.action.Method.DeclaringType?.FullName?.StartsWith("TorannMagic.TM_Action+", StringComparison.Ordinal) != true) return true;
  var skill = closure.GetType().GetFields(AccessTools.all).Where(f => f.FieldType == typeof(SkillRecord)).Select(f => f.GetValue(closure)).OfType<SkillRecord>().FirstOrDefault();
  if (skill == null) return true;
  Send(skill.Pawn, skill.def);
  floatMenu?.Close();
  return false;
 }

 internal static void Send(Pawn pawn, SkillDef skill) {
  var comp = pawn?.AllComps.FirstOrDefault(c => c.GetType().FullName == "TorannMagic.CompAbilityUserMagic");
  var record = pawn?.skills?.GetSkill(skill);
  if (comp == null || record == null) return;
  AccessTools.Field(comp.GetType(), "incitePassionSkill")?.SetValue(comp, record);
  Messages.Message("TM_IncitePassionSelection".Translate(skill.label), MessageTypeDefOf.NeutralEvent, false);
 }
}

/// <summary>Whether a weapon bars a spell was remembered for a second on the definition of the spell, one answer for all
/// pawns, and drawing the buttons filled it too: the game then took the answer one player's screen had asked for, and
/// used up a random number doing it. In a shared game it is worked out every time, outside the game's random numbers.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicEquipmentCachePatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.TMAbilityDef") is { } t ? AccessTools.DeclaredMethod(t, "IsRestrictedByEquipment") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(Def __instance, out bool __state) {
  __state = Session.LockstepControllingClock;
  if (!__state) return;
  AccessTools.Field(__instance.GetType(), "nextRestrictionCheckTick")?.SetValue(__instance, 0);
  Rand.PushState();
 }

 static Exception? Finalizer(Exception? __exception, bool __state) {
  if (__state) Rand.PopState();
  return __exception;
 }

/// <summary>The magic circle gathers its mages and gives the helpers their jobs while the job is only being looked up,
/// which the right-click menu does on the clicking computer alone. Outside the shared game the circle is left as it
/// was; the chosen order runs the same lookup for everybody.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicCircleLookupPatch {
 static bool looking;
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.WorkGiver_DoMagicBill") is { } t ? AccessTools.DeclaredMethod(t, "JobOnThing") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(Thing thing, out Action? __state) {
  __state = null;
  if (looking || !Session.LockstepControllingClock || Session.InSimulation || thing == null) return;
  var mages = AccessTools.Field(thing.GetType(), "mageList");
  if (mages?.GetValue(thing) is not List<Pawn> list) return;
  var pending = AccessTools.Field(thing.GetType(), "hasPendingJob");
  var recipe = AccessTools.Field(thing.GetType(), "magicRecipeDef");
  var before = list.ToList();
  object? wasPending = pending?.GetValue(thing), wasRecipe = recipe?.GetValue(thing);
  looking = true;
  __state = () => {
   list.Clear();
   list.AddRange(before);
   mages.SetValue(thing, list);
   pending?.SetValue(thing, wasPending);
   recipe?.SetValue(thing, wasRecipe);
  };
 }

 static Exception? Finalizer(Exception? __exception, Action? __state) {
  if (__state != null) {
   looking = false;
   __state();
  }
  return __exception;
 }

 internal static bool Looking => looking;
}

[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicCircleHelperPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.Building_TMMagicCircleBase") is { } t ? AccessTools.DeclaredMethod(t, "IssueAssistJob") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !TorannMagicCircleLookupPatch.Looking;
}

/// <summary>Asking whether a commander can give a speech puts the next speech off, also when the right-click menu asks on
/// one computer. Outside the shared game the time is left as it was.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicSpeechLookupPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.WorkGiver_DoCommanderMotivate") is { } t ? AccessTools.DeclaredMethod(t, "HasJobOnThing") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(Pawn pawn, out Action? __state) {
  __state = null;
  if (!Session.LockstepControllingClock || Session.InSimulation) return;
  var comp = pawn?.health?.hediffSet?.hediffs.OfType<HediffWithComps>().SelectMany(h => h.comps).FirstOrDefault(c => c.GetType().FullName == "TorannMagic.HediffComp_CommanderAura");
  if (comp == null || AccessTools.Field(comp.GetType(), "nextSpeechTick") is not { } field) return;
  var before = field.GetValue(comp);
  Rand.PushState();
  __state = () => {
   Rand.PopState();
   field.SetValue(comp, before);
  };
 }

 static Exception? Finalizer(Exception? __exception, Action? __state) {
  __state?.Invoke();
  return __exception;
 }
}
}
}
