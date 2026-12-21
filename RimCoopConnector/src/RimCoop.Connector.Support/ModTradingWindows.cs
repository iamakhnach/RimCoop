using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Trading Expanded: the terminal's windows changed the bank accounts, loans, contracts and shares on the
/// computer of the player who clicked only. Each decision goes as one command every player runs at the same tick.
/// Banks are named by their faction, companies and loans by their place in the list, contracts by what they ask.
/// A sale that a contract brought (the game opens its window for everyone) is answered once, for everyone.
/// </summary>
internal static class ModTradingWindows {
 const string PackageId = "VanillaExpanded.VanillaTradingExpanded";

 static Type? managerType, bankType, contractType, processType, bankWindow, gainsWindow, costsWindow;
 static bool answered, running;

 static bool Coop => Session.LockstepControllingClock;

 internal static void Register() {
  if (!ModSupport.Active(PackageId)) return;
  try { Install(); Log.Message("[RimCoop] Co-op support for the windows of Vanilla Trading Expanded enabled."); }
  catch (Exception e) { Log.Warning("[RimCoop] Vanilla Trading Expanded: its windows are not synchronized and will desynchronize the game: " + e); }
 }

 static Type TypeNamed(string name) => AccessTools.TypeByName("VanillaTradingExpanded." + name) ?? throw new TypeLoadException(name + " not found");
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static object? Get(object target, string name) => Field(target.GetType(), name).GetValue(target);
 static void Set(object target, string name, object? value) => Field(target.GetType(), name).SetValue(target, value);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(ModTradingWindows), name);
 static MethodInfo Mine(string name) => Method(typeof(ModTradingWindows), name);

 static void Install() {
  var harmony = new Harmony("stickeers.rimcoop.trading");
  managerType = TypeNamed("TradingManager"); bankType = TypeNamed("Bank"); contractType = TypeNamed("Contract"); processType = TypeNamed("TransactionProcess");
  bankWindow = TypeNamed("Window_Bank"); gainsWindow = TypeNamed("Window_PerformTransactionGains"); costsWindow = TypeNamed("Window_PerformTransactionCosts");
  foreach (var name in new[] { nameof(MoveSilver), nameof(TakeLoan), nameof(RepayLoan), nameof(CompleteContract), nameof(RemoveContract), nameof(AddContract), nameof(Trade), nameof(CancelSale) })
   MpApi.MpBridge.SyncMethod(Mine(name));

  var deposit = bankWindow.GetNestedTypes(AccessTools.all).SelectMany(t => t.GetMethods(AccessTools.all))
   .Single(m => m.Name.StartsWith("<DrawDepositAndWithdrawInfo>", StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetParameters().Length == 0);
  harmony.Patch(deposit, prefix: Own(nameof(DepositPrefix)));
  harmony.Patch(Method(bankWindow, "DrawLoanOption"), transpiler: Own(nameof(LoanButtons)));
  harmony.Patch(Method(TypeNamed("Window_Contracts"), "DoWindowContents"), transpiler: Own(nameof(ContractButtons)));
  harmony.Patch(Method(processType, "PerformTransaction"), prefix: Own(nameof(TradePrefix)));
  foreach (var window in new[] { gainsWindow, costsWindow }) harmony.Patch(AccessTools.GetDeclaredConstructors(window).Single(c => !c.IsStatic), postfix: Own(nameof(SaleOpened)));
  foreach (var window in new[] { gainsWindow, costsWindow }) harmony.Patch(AccessTools.DeclaredMethod(window, "PostClose") ?? throw new MissingMethodException(window.FullName, "PostClose"), prefix: Own(nameof(SaleClosePrefix)));
 }

 static object Manager => AccessTools.Field(managerType, "Instance").GetValue(null) ?? AccessTools.Property(managerType, "Instance")!.GetValue(null);
 static IList ManagerList(string name) => (IList)Get(Manager, name)!;

 static object? BankOf(Faction faction) => ((IDictionary)Get(Manager, "banksByFaction")!)[faction];
 static Faction FactionOf(object bank) {
  foreach (DictionaryEntry pair in (IDictionary)Get(Manager, "banksByFaction")!) if (pair.Value == bank) return (Faction)pair.Key;
  throw new InvalidOperationException("The bank is not in the list.");
 }

 // ---- deposits and withdrawals ---------------------------------------------------------------

 static bool DepositPrefix(object __instance) {
  if (!ColonyInput.Capture) return true;
  var window = Get(__instance, "<>4__this")!;
  int amount = (int)Get(window, "amountToDepositOrWithdraw")!;
  if (amount != 0) MoveSilver(FactionOf(Get(window, "bank")!), (Pawn)Get(window, "negotiator")!, amount);
  Set(window, "amountToDepositOrWithdraw", 0);
  Set(window, "cachedThings", null);
  return false;
 }

 static void MoveSilver(Faction faction, Pawn negotiator, int amount) {
  if (negotiator?.Map == null || BankOf(faction) is not object bank) return;
  if (amount > 0) {
   // The window's own list of silver that can be handed over.
   var window = FormatterServices.GetUninitializedObject(bankWindow!);
   Set(window, "negotiator", negotiator);
   var silver = (List<Thing>)AccessTools.PropertyGetter(bankWindow, "AvailableSilver").Invoke(window, null);
   int has = silver.Sum(t => t.stackCount);
   if (has > 0) Method(bankType!, "DepositSilver").Invoke(bank, new object[] { silver, Math.Min(amount, has) });
  } else {
   int has = (int)AccessTools.PropertyGetter(bankType, "DepositAmount").Invoke(bank, null);
   if (has > 0) Method(bankType!, "WithdrawSilver").Invoke(bank, new object[] { negotiator, Math.Min(-amount, has) });
  }
 }

 // ---- loans -----------------------------------------------------------------------------------

 static IEnumerable<CodeInstruction> LoanButtons(IEnumerable<CodeInstruction> instructions) =>
  Replace(instructions, ("TakeLoan", nameof(TakeLoanClick)), ("TryRepayFromBalance", nameof(RepayClick)));

 static void TakeLoanClick(object bank, Pawn negotiator, int first, int second, int third, object option) {
  if (!ColonyInput.Capture) { Method(bankType!, "TakeLoan").Invoke(bank, new[] { negotiator, first, second, third, option }); return; }
  var options = (IList)Get(Get(bank, "bankExtension")!, "loanOptions")!;
  TakeLoan(FactionOf(bank), negotiator, first, second, third, options.IndexOf(option));
 }

 static void TakeLoan(Faction faction, Pawn negotiator, int first, int second, int third, int optionIndex) {
  if (negotiator?.Map == null || BankOf(faction) is not object bank) return;
  var options = (IList)Get(Get(bank, "bankExtension")!, "loanOptions")!;
  if (optionIndex < 0 || optionIndex >= options.Count) return;
  var args = new object?[] { options[optionIndex], null };
  if ((bool)Method(bankType!, "LoanIsTaken").Invoke(bank, args)) return;
  Method(bankType!, "TakeLoan").Invoke(bank, new[] { negotiator, first, second, third, options[optionIndex] });
 }

 static void RepayClick(object bank, object loan) {
  if (!ColonyInput.Capture) { Method(bankType!, "TryRepayFromBalance").Invoke(bank, new[] { loan }); return; }
  RepayLoan(FactionOf(bank), ((IList)Get(bank, "loans")!).IndexOf(loan));
 }

 static void RepayLoan(Faction faction, int index) {
  if (BankOf(faction) is not object bank) return;
  var loans = (IList)Get(bank, "loans")!;
  if (index >= 0 && index < loans.Count) Method(bankType!, "TryRepayFromBalance").Invoke(bank, new[] { loans[index] });
 }

 // ---- contracts -------------------------------------------------------------------------------

 static IEnumerable<CodeInstruction> ContractButtons(IEnumerable<CodeInstruction> instructions) =>
  Replace(instructions, ("CompleteContract", nameof(CompleteClick)), ("Remove", nameof(RemoveClick)), ("Add", nameof(AddClick)));

 static string Key(object contract) => ((ThingDef?)Get(contract, "item"))?.defName + "|" + ((ThingDef?)Get(contract, "stuff"))?.defName + "|" + Get(contract, "amount") + "|" + Get(contract, "reward") + "|" + Get(contract, "expiresInTicks");

 static object? Contract(string list, string key) => ManagerList(list).Cast<object>().FirstOrDefault(c => Key(c) == key);

 static void CompleteClick(object manager, object contract) {
  if (!ColonyInput.Capture) { Method(managerType!, "CompleteContract").Invoke(manager, new[] { contract }); return; }
  string list = ManagerList("npcSubmittedContracts").Contains(contract) ? "npcSubmittedContracts" : "playerSubmittedContracts";
  CompleteContract((Map)Get(contract, "mapToTakeItems")!, list, Key(contract));
 }

 static void CompleteContract(Map map, string list, string key) {
  if (map == null || Contract(list, key) is not object contract) return;
  // The goods may be gone between the click and the tick.
  var found = (List<Thing>)Method(contractType!, "FoundItemsInMap").Invoke(contract, new object[] { map });
  if (found.Sum(t => t.stackCount) < (int)Get(contract, "amount")!) return;
  Set(contract, "mapToTakeItems", map);
  Method(managerType!, "CompleteContract").Invoke(Manager, new[] { contract });
 }

 // The mod's window calls List.Remove and List.Add on the manager's contracts.
 static bool RemoveClick(IList list, object contract) {
  if (!ColonyInput.Capture || list != ManagerList("playerSubmittedContracts")) { bool had = list.Contains(contract); list.Remove(contract); return had; }
  RemoveContract(Key(contract));
  return true;
 }

 static void RemoveContract(string key) {
  if (Contract("playerSubmittedContracts", key) is object contract) ManagerList("playerSubmittedContracts").Remove(contract);
 }

 static void AddClick(IList list, object contract) {
  if (!ColonyInput.Capture || list != ManagerList("playerSubmittedContracts")) { list.Add(contract); return; }
  AddContract((ThingDef?)Get(contract, "item"), (ThingDef?)Get(contract, "stuff"), (int)Get(contract, "amount")!, Convert.ToInt32(Get(contract, "reward")),
   Convert.ToSingle(Get(contract, "rewardAsFloat")), (int)Get(contract, "expiresInTicks")! - Find.TickManager.TicksGame);
 }

 static void AddContract(ThingDef? item, ThingDef? stuff, int amount, int reward, float rewardAsFloat, int duration) {
  if (item == null) return;
  var contract = Activator.CreateInstance(contractType!)!;
  Set(contract, "item", item); Set(contract, "stuff", stuff); Set(contract, "amount", amount);
  Set(contract, "reward", reward); Set(contract, "rewardAsFloat", rewardAsFloat); Set(contract, "expiresInTicks", Find.TickManager.TicksGame + duration);
  ManagerList("playerSubmittedContracts").Add(contract);
 }

 /// <summary>Swaps calls of the named methods for this class's ones (which take the instance first).</summary>
 static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, params (string called, string with)[] swaps) {
  var seen = new HashSet<string>();
  var result = new List<CodeInstruction>();
  foreach (var i in instructions) {
   var m = i.operand as MethodInfo;
   var swap = m == null ? default : swaps.FirstOrDefault(s => s.called == m.Name && (m.DeclaringType == managerType || m.DeclaringType == bankType ||
     m.DeclaringType?.IsGenericType == true && m.DeclaringType.GetGenericArguments()[0] == contractType));
   if (swap.with != null) { i.opcode = OpCodes.Call; i.operand = Mine(swap.with); seen.Add(swap.called); }
   result.Add(i);
  }
  if (seen.Count != swaps.Length) throw new InvalidOperationException("The mod's window changed: found only " + string.Join(", ", seen) + ".");
  return result;
 }

 // ---- shares and the sales of contracts -------------------------------------------------------

 /// <summary>A transaction the game itself started (a fulfilled contract): every player has its window.</summary>
 static bool Shared(object process) => Get(process, "postTransactionAction") != null || Get(process, "postCloseAction") != null;

 static object? SaleWindowProcess(Window window) => window.GetType() == gainsWindow || window.GetType() == costsWindow ? Get(window, "transactionProcess") : null;

 /// <summary>What a sale is worth and what it costs: the same on every computer, unlike its window.</summary>
 static string Price(object process) => Convert.ToSingle(Get(process, "transactionGain")).ToString("R") + "|" + Convert.ToSingle(Get(process, "transactionCost")).ToString("R");

 static bool TradePrefix(object __instance) {
  if (!ColonyInput.Capture || running) return true;
  var transfer = Money(__instance, "amountToTransfer");
  var spend = Money(__instance, "amountToSpend");
  var shares = new List<string>();
  if (Get(__instance, "companySharesToBuyOrSell") is IDictionary trades) {
   var companies = ManagerList("companies");
   foreach (DictionaryEntry pair in trades) if ((int)pair.Value != 0) shares.Add(companies.IndexOf(pair.Key) + ":" + (int)pair.Value);
   trades.Clear();
  }
  bool shared = Shared(__instance);
  answered = shared;
  Trade(shared, Price(__instance), transfer, spend, string.Join(";", shares));
  return false;
 }

 static Dictionary<Faction, int> Money(object process, string field) {
  var result = new Dictionary<Faction, int>();
  if (Get(process, field) is IDictionary money) foreach (DictionaryEntry pair in money) if ((int)pair.Value != 0) result[FactionOf(pair.Key)] = (int)pair.Value;
  return result;
 }

 // The sales the game itself opened, on every computer in the same order. A window is no proof: the player who
 // answered has closed theirs before the command runs.
 // Weak by game: the sales of a game that is over go with it.
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Game, List<object>> sales = new System.Runtime.CompilerServices.ConditionalWeakTable<Game, List<object>>();
 static List<object> Sales => sales.GetValue(Current.Game, _ => new List<object>());

 static void SaleOpened(object __instance) {
  if (!Session.InSimulation || Get(__instance, "transactionProcess") is not object process) return;
  if (!Sales.Contains(process)) Sales.Add(process);
 }

 static object? Sale(string price) => Sales.FirstOrDefault(s => Shared(s) && Price(s) == price);

 /// <summary>Answered: forget it, close whoever still has its window and run the sale's closing action.</summary>
 static void EndSale(object process) {
  Sales.Remove(process);
  foreach (var window in Find.WindowStack.Windows.Where(w => SaleWindowProcess(w) == process).ToList()) window.Close(false);
  Method(processType!, "PostClose").Invoke(process, null);
 }

 static void Trade(bool shared, string price, Dictionary<Faction, int> transfer, Dictionary<Faction, int> spend, string shares) {
  object? process;
  if (shared) {
   process = Sale(price);
   if (process == null) return; // another player's answer came first
  } else process = Activator.CreateInstance(processType!)!;

  // Two players may have spent the same money or shares between the click and the tick.
  var companies = ManagerList("companies");
  var bought = (IDictionary)Activator.CreateInstance(Field(processType!, "companySharesToBuyOrSell").FieldType)!;
  foreach (var part in shares.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   var pair = part.Split(':');
   int index = int.Parse(pair[0]), count = int.Parse(pair[1]);
   if (index < 0 || index >= companies.Count || count < 0 && ((IList)Get(companies[index]!, "sharesHeldByPlayer")!).Count < -count) return;
   bought[companies[index]!] = count;
  }
  IDictionary Banks(string field, Dictionary<Faction, int> money, bool taken) {
   var result = (IDictionary)Activator.CreateInstance(Field(processType!, field).FieldType)!;
   foreach (var pair in money) {
    if (BankOf(pair.Key) is not object bank || taken && (int)AccessTools.PropertyGetter(bankType, "DepositAmount").Invoke(bank, null) < pair.Value) throw new InvalidOperationException("short");
    result[bank] = pair.Value;
   }
   return result;
  }
  try { Set(process, "amountToTransfer", Banks("amountToTransfer", transfer, false)); Set(process, "amountToSpend", Banks("amountToSpend", spend, true)); }
  catch (InvalidOperationException) { return; }
  Set(process, "companySharesToBuyOrSell", bought);
  running = true;
  try {
   Method(processType!, "PerformTransaction").Invoke(process, null);
   if (shared) EndSale(process);
  } finally { running = false; answered = false; }
 }

 /// <summary>Closing a shared sale's window removes the contract: in co-op only a command does it, for everyone.</summary>
 static bool SaleClosePrefix(object __instance) {
  if (!Coop) return true;
  var process = Get(__instance, "transactionProcess");
  if (process == null || !Shared(process)) return true;
  if (running) return false;
  // The gains window closes when it hands over to the costs window: the sale is not over.
  if (__instance.GetType() == gainsWindow && Find.WindowStack.Windows.Any(w => w.GetType() == costsWindow && Get(w, "transactionProcess") == process)) return false;
  if (!answered && MpApi.MpBridge.Capturing) CancelSale(Price(process));
  answered = false;
  return false;
 }

 static void CancelSale(string price) {
  if (Sale(price) is not object process) return;
  running = true;
  try { EndSale(process); }
  finally { running = false; }
 }
}
}
