# Vanilla Expanded: источники рассинхрона и план доработки RimCoop Connector

Составлено 11.12.2026 по RimCoop 0.63.0. **Всё ниже получено разбором кода, в игре ничего не запускалось.**
Статусы в `ModCompat.xml` не менялись.

## Что проверено

- [Коллекция Vanilla Expanded](https://steamcommunity.com/workshop/filedetails/?id=1884025115): 117 модов.
- Разобраны 96 (копии в `workshop-mods`), из них 72 со своими сборками: те сборки, что загружаются в 1.7
  (у большинства это папка `1.6`).
- Не разобран 21 мод, его не было на диске (на момент составления Steam их ещё качал): Vanilla Furniture Expanded
  (основной, Spacer, Security, Farming, Art), Cooking (основной, Stews, Sushi, Haute), Hair, Traits, Social Interactions,
  Textures Variations, Backgrounds, Races Custom Icons, Winston Waves, Food Variety, Christmas, Plants - Flowers,
  Gravship Chapter 2, Ranching.
- Инструмент: [`tools/modscan`](../tools/modscan/README.md). Он не считает методы Harmony-патчей модов началом
  игрового кода, поэтому часть чтений камеры и статических кэшей внутри патчей могла остаться незамеченной.
- Пункты [MOD-CHECK.md](MOD-CHECK.md) 4–7 (сохранение, настройки, кооп-прогон) по этим модам не проходились.

## Что уже закрывает RimCoop

- `UnityEngine.Random`, `System.Random`, часы в коде модов (`ModDeterminism`).
- Случайность во `FleckMaker`, `MoteMaker`, `Effecter` и `SubEffecter` **самой игры** (`EffectRandIsolation`).
- Состояние `Verse.Rand` передаётся с каждым шагом, поэтому случайные числа **в отрисовке** общий поток не ломают.
- Кнопки, дезигнаторы, пункты меню; чужие окна: простые правки полей передаются, остальное ловится и гости перезагружаются.
- Модули Multiplayer Compatibility (если он стоит): есть для 46 из 72 модов с кодом.

## Находки

### A. Эффект тянет случайные числа только там, куда смотрит игрок (в тике)

Метод проверяет `GenView.ShouldSpawnMotesAt` (карта и камера этого игрока) и внутри вызывает `Verse.Rand` сам, мимо
`FleckMaker`. У игроков, смотрящих в разные места, случайность в тике расходится. Подтверждено по IL на
`VHelixienGasE.IntermittentGasSprayer::ThrowGasPuffUp` (газовые гейзеры) и `VEF.Weapons.SmokeMaker::ThrowMoteDef`
(дым от оружия). Таких методов около 35.

- **Закрыты только через MP Compat** (без него рассинхрон): гейзеры Helixien, четыре вида источников Landmarks, дым VEF,
  дроп-капсулы с дымом (Events, Pirates, Insector), The Generator, Hemosage, Puppeteer, Psycasts, турели Vehicle Framework.
- **Не упомянуты в MP Compat:** `VEF.Weapons.GaussProjectile::TickInterval`, `VEF.Weapons.Projectile_VisualEffectComp`,
  Gravship `CompGravMaintainable::EmissionTick` и `GameCondition_Comet::ThrowCometGlow`, Cryptoforge
  `Utils::ThrowExtendedAirPuffUp` и `Building_FrozenMechanoid::PopUpMechanoid`, Deadlife `Utils::ThrowSmoke`,
  `Vehicles.VehicleSkyfaller_Crashing::Impact`, `Vehicles.World.CrashSite::ReinforcementsArrived`.
- Отдельно: `SubEffecter`-ы модов (например `VEF.Graphics.SubEffecter_SlideTowardsTarget`) не изолируются, потому что
  `EffectRandIsolation` берёт подклассы только из сборки игры.

### B. Камера или текущая карта решают, что произойдёт в игре

| Где | Что делает | Насколько проверено |
|---|---|---|
| `VFEProps.Building_SubstractsSilver` (SpawnSetup) | списывает серебро на карте, которую смотрит игрок | подтверждено по IL |
| `GeneticRim.CompRandomItemSpawner::CompTickInterval` | выдаёт предмет, только если на **открытой** карте есть колонисты | подтверждено по IL |
| `Vehicles.World.CrashSite::ReinforcementsArrived` | читает текущую карту рядом со случайностью | кандидат |
| `VFEEmpire.Honor::get_ExamplePawn` (из тика) | берёт пешку с текущей карты | кандидат |
| `Vehicles.Rendering.RenderHelper::ShouldShow` (из `CompFueledTravel`) | камера в тике | кандидат, вероятно только эффект |

Чтения `Find.Selector` в прыжках и стенах замка и тряска камеры (`Hediff_BlizzardSource`) похожи на безвредные, но
по одному не проверялись.

### C. Vehicle Framework ищет путь в фоновом потоке

`VehiclePathFollower::RequestNewPath` отдаёт расчёт в `SmashTools.TaskManager`, а `WorldVehiclePathGrid` считает
стоимости задачами. На каком тике придёт путь, зависит от компьютера. Это тот же класс ошибки, что RimCoop уже
исправлял для ванильных путей (`DeterministicPathfinding`). Подтверждено по IL, что задачи запускаются; есть ли
настройка, отключающая потоки, не проверялось. Vehicle Framework и Vanilla Vehicles не заявляют 1.7.

### D. Ползунки и переключатели не из кнопок

`GizmoSettingsEditPatch` синхронизирует только ползунки игры и DLC. Изменение у одного игрока остаётся у него.

- Нет и в MP Compat: `VEF.Buildings.Gizmo_SetSecondaryFuelLevel` (второй вид топлива), `Vehicles.Rendering.Gizmo_RefuelableFuelTravel`.
- В MP Compat упомянуты: пси-фокус `PsychicStatusGizmo` (в кооп-прогоне эта часть модуля падала), `Gizmo_OxygenProvider`,
  `VFEInsectoids.Gizmo_Hive`.
- Проверить, пишут ли что-то: гены-ресурсы Insector и Phytokin, `PuppetBandwidthGizmo`.

### E. Multiplayer Compatibility не весь работает с нынешними версиями

- Vanilla Fishing: 3 из 4 типов, на которые ссылается модуль, в моде больше нет. Модуль мёртв.
- В прогоне `QA/results/runs/20261127-162849` (RimWorld **1.6**): падали часть модуля VEF (стройка без навыка
  строительства), общие данные Psycasts, поздние патчи Vehicle Framework, весь модуль Fishing. На 1.7 не перепроверялось.
- Без MP Compat пропадает всё, что он закрывает, а предупреждения об этом игрок не видит.

### F. Окна, которые меняют игру напрямую, без модуля MP Compat

Это не тихий рассинхрон: `ModWindowWatch` замечает изменение, перезагружает гостей и делает окно для них только
просмотром. Играть так неудобно.

- **Vanilla Trading Expanded** (модуля нет совсем): банк, контракты, биржа, сделки.
- **Vehicle Framework:** вкладки груза, улучшений, аирдропа и летательных аппаратов, окна стоянки и выбора техники.
- Другое: `VEF.Storyteller.Window_Contracts`, генные линии Insector, `Window_ArchiteInjection` (Quests - Ancients),
  выбор роста Aspirations, `Window_DesignateGrowthCell` (Genetics), настройка идеологии Splits and Schisms.

### G. Данные создаются при открытии окна (только у открывшего)

Вкладка титулов Empire (`GetTitheInfo`, `ShouldRemoveFromTitleHolders`), сеть дезертиров (`EnsureQuestListFilled`),
квесты сенаторов Classical, `VFEInsectoids.WaveActivity` из `GameComponentOnGUI`. Часть этих методов MP Compat
упоминает. Кандидаты, поведение не проверялось.

### H. Состояние в статических полях, не попадающее в сохранение

Гость после загрузки начинает с пустым, хост с прежним. Кандидаты, каждый надо прочитать:
`StaticCollectionsClass` (Fungoid: настроение; Phytokin; Royal Animals: журавли), Gravship (`GravEngineTracker.Cached`,
`GravshipHelper.cached*`), `Cryptofreeze.fireCount`, `GeneticRim.ArchotechCountdown.timeLeft`, Drone Factory
`Utils.lastMapTransmitters`, `VEF.AestheticScaling.CachedPawnDataSlowUpdate`, `VFEMech.VFEMWorldComponent.cachedIncidents`.

## План доработки коннектора

Каждый этап: отдельный коммит, сначала мини-тест, который падает без исправления
([DESYNC-ANALYSIS.md](DESYNC-ANALYSIS.md)).

| Этап | Что сделать | Закрывает | Объём |
|---|---|---|---|
| 0 | Фикстура QA с VEF и зависимыми модами, где **хост и гость смотрят на разные карты**. Дождаться 21 мода и прогнать по ним `modscan` | основа для проверки | малый |
| 1 ✔ | `ModViewIsolation` по образцу `ModDeterminism`: при старте найти в сборках модов методы с `ShouldSpawnMotesAt` и `Rand` и изолировать их случайность (push/pop). Методы, где есть и игровая логика (`KCSG_Skyfaller::Tick`, `CrashSite`), не оборачивать целиком, а разбирать по одному. Туда же `SubEffecter`-ы модов | A, и для будущих модов без MP Compat | средний |
| 2 ✔ | Точечные исправления: карта здания вместо `Find.CurrentMap` в Props и Genetics; разобрать кандидатов из таблицы B | B | малый |
| 3 ✔ | Синхронизация чужих ползунков: расширить `GizmoSettingsEditPatch` списком из коннектора | D | малый–средний |
| 4 ✔ | Поиск пути техники в главном потоке | C | средний, нужен прогон с техникой |
| 5 ◐ | Перепроверить MP Compat на 1.7; заменить мёртвый модуль Fishing и упавшие части своими; в лобби предупреждать, что стоят моды Vanilla Expanded без MP Compat | E | средний |
| 6 ◐ | Генерацию данных из окон перенести в общий шаг (после загрузки или в тике); очищать статические кэши в `Game.FinalizeInit`, как для Smarter Construction | G, H | средний |
| 7 ✘ | Синхронизация окон: сначала Trading Expanded, затем техника, затем остальные из F (объявлением методов через `MpBridge.SyncMethod`) | F | большой |
| 8 | Пройти MOD-CHECK по модам (настройки VEF и ModSettingsFramework, кооп-прогон), проставить статусы в `ModCompat.xml` и `MODS.md` | отметки для игроков | большой |

**Сделано 11.12.2026 (0.63.0, по коду, в игре не проверялось):**
- Этап 1 сделан иначе, чем задумано: вместо оборачивания методов `ModDeterminism` теперь подменяет вызовы
  `GenView.ShouldSpawnMotesAt` в коде модов (внутри хода «все смотрят»), а `SubEffecter`-ы модов изолированы
  (`ModEffects.cs`). Оборачивание целиком опасно для методов с игровой логикой. Остаток: счётчик насыщения эффектов карты.
- Этап 2: карта самого объекта в Props and Decor (серебро), Genetics (случайный предмет) и в Vehicle Framework
  (`CrashSite.ReinforcementsArrived`, найдено при проверке). Не менялись: `Honor.ExamplePawn`, `RenderHelper.ShouldShow`.
- Этап 3: хук `ModHooks.EditedGizmos`, ползунки второго топлива (VEF) и топлива техники; гизмо модов, наследующие
  ползунки игры. Пси-фокус и кислород оставлены Multiplayer Compatibility.
- Этап 4: `VehicleFrameworkFixes.cs`, `TaskManager.Run` внутри хода выполняется сразу.
- Этап 5 (частично): плашка «нужен Multiplayer Compatibility» в окне коопа и лобби (`NoMpCompat.*`). Не сделано: перепроверка
  модулей на 1.7 и замена мёртвого модуля Fishing — нужны журналы игры под 1.7.
- Этап 6 (разобрано, кода нет): кандидаты из H прочитаны. Fungoid сам хранит состояние в сохранении (`xenotypesAndMood_backup`),
  кэш передатчиков Drone Factory сбрасывается самим модом при изменении, обратный отсчёт `ArchotechCountdown` идёт по
  реальному времени и вызывается кнопкой. Слепо сбрасывать эти поля не стали: можно сломать исправный мод. Остальные из H
  (Gravship, Cryptofreeze, `CachedPawnDataSlowUpdate`, `cachedIncidents`) и данные из окон (G) надо смотреть по журналам
  расхождения в игре, а не по коду.
- Этап 7 (не сделан): окна Trading Expanded открываются заданием `JobDriver_Open*::DoAction`, а часть действий
  (принятие контракта в `Window_Contracts`, расчёт в `Window_Perform*`) выполняется прямо в `DoWindowContents`, без своего
  метода. Для синхронизации нужно выделить эти действия транспилером и объявить их через `MpBridge.SyncMethod`
  (`Bank.DepositSilver`, `WithdrawSilver`, `TakeLoan`, `TryRepayFromBalance`, `TransactionProcess.PerformTransaction`).
  Без прогона в игре это угадывание, поэтому отложено до проверки.
- Первым делом на очереди проверка в игре: две камеры на разных картах возле гейзера Helixien или стрелка с VEF-дымом.

Этапы 1–3 дают больше всего за наименьший объём: они убирают рассинхроны, которые случаются сами по себе, без нажатий.

## Сводка по модам

Числа — найденные кандидаты, а не доказанные ошибки. «—» значит, что инструмент ничего не нашёл; это не отметка
совместимости.

| Мод | Steam ID | MP Compat | Эффект по камере | Камера/выделение в тике | Ползунки | Окна и вкладки | Записи в статику |
|---|---|---|---|---|---|---|---|
| Vanilla Animals Expanded — Endangered | 2366589898 | есть | — | — | — | — | — |
| Vanilla Animals Expanded — Royal Animals | 2858079457 | нет | — | — | — | — | 1 |
| Vanilla Animals Expanded — Waste Animals | 2962126499 | есть | — | — | — | — | — |
| Vanilla Anomaly Expanded - Insanity | 3342412435 | нет | — | — | — | — | — |
| Vanilla Apparel Expanded — Accessories | 2521176396 | нет | — | — | — | — | — |
| Vanilla Aspirations Expanded | 3268401022 | есть | — | — | — | 1 | — |
| Vanilla Books Expanded | 2193152410 | нет | — | — | — | — | — |
| Vanilla Brewing Expanded | 2186560858 | есть | — | — | — | — | — |
| Vanilla Chemfuel Expanded | 2792917473 | нет | — | — | — | — | — |
| Vanilla Events Expanded | 1938420742 | есть | 1 | — | — | — | — |
| Vanilla Expanded Framework | 2023507013 | есть | 8 | 5 | 3 | 16 | 164 |
| Vanilla Factions Expanded - Classical | 2787850474 | есть | — | — | — | 2 | 2 |
| Vanilla Factions Expanded - Deserters | 3025493377 | есть | — | — | — | 1 | 15 |
| Vanilla Factions Expanded - Empire | 2938820380 | есть | — | 1 | — | 1 | 5 |
| Vanilla Factions Expanded - Insectoids 2 | 3309003431 | есть | — | 1 | 1 | — | 11 |
| Vanilla Factions Expanded - Mechanoids (заявлена до 1.5) | 2329011599 | есть | — | 1 | — | — | 8 |
| Vanilla Factions Expanded - Medieval 2 | 3444347874 | есть | — | 4 | — | 1 | 12 |
| Vanilla Factions Expanded - Pirates | 2723801948 | есть | 1 | 1 | — | 2 | 17 |
| Vanilla Factions Expanded - Settlers | 2052918119 | есть | — | — | — | — | 1 |
| Vanilla Factions Expanded - Tribals | 3079786283 | есть | — | — | — | 4 | 2 |
| Vanilla Fishing Expanded | 1914064942 | есть | — | — | — | — | — |
| Vanilla Furniture Expanded - Architect | 2608762624 | нет | — | — | — | — | — |
| Vanilla Furniture Expanded - Factory | 3686924415 | есть | — | — | — | — | 6 |
| Vanilla Furniture Expanded - Medical Module | 1718191613 | нет | — | — | — | — | — |
| Vanilla Furniture Expanded - Power | 2062943477 | есть | — | — | — | — | 1 |
| Vanilla Furniture Expanded - Props and Decor | 2102143149 | нет | — | 2 | — | — | — |
| Vanilla Genetics Expanded | 2801160906 | есть | — | 1 | — | 1 | 15 |
| Vanilla Gravship Expanded - Chapter 1 | 3609835606 | есть | 1 | 1 | 1 | 5 | 38 |
| Vanilla Helixien Gas Expanded | 2877699803 | есть | 1 | — | — | — | — |
| Vanilla Ideology Expanded - Anima Theme | 2666998627 | нет | — | — | — | — | — |
| Vanilla Ideology Expanded - Dryads | 2720631512 | есть | — | — | — | — | — |
| Vanilla Ideology Expanded - Memes and Structures | 2636329500 | есть | — | — | — | — | 18 |
| Vanilla Ideology Expanded - Splits and Schisms | 2573138902 | нет | — | — | — | 1 | — |
| Vanilla Landmarks Expanded | 3656316229 | есть | 4 | — | — | — | — |
| Vanilla Nutrient Paste Expanded | 2920385763 | есть | — | — | — | — | — |
| Vanilla Outposts Expanded | 2688941031 | есть | — | — | — | — | — |
| Vanilla Persona Weapons Expanded | 2826922787 | есть | — | — | — | 1 | — |
| Vanilla Plants Expanded | 2134308522 | нет | — | — | — | — | — |
| Vanilla Plants Expanded - More Plants | 2748889667 | есть | — | — | — | — | — |
| Vanilla Plants Expanded - Mushrooms | 3006389281 | есть | — | — | — | — | — |
| Vanilla Psycasts Expanded | 2842502659 | есть | 2 | 1 | 1 | 3 | 11 |
| Vanilla Psycasts Expanded - Hemosage | 2990596478 | есть | 1 | — | — | — | — |
| Vanilla Psycasts Expanded - Puppeteer | 3033779606 | есть | 1 | — | 1 | — | 4 |
| Vanilla Quests Expanded - Ancients | 3618306875 | нет | — | 1 | — | 2 | 1 |
| Vanilla Quests Expanded - Cryptoforge | 3461526070 | нет | 1 | 1 | 1 | — | 5 |
| Vanilla Quests Expanded - Deadlife | 3497226454 | нет | 1 | 1 | — | — | 2 |
| Vanilla Quests Expanded - Drone Factory | 3733951755 | нет | — | — | — | — | 8 |
| Vanilla Quests Expanded - The Generator | 3411401573 | есть | 3 | 1 | — | 2 | 2 |
| Vanilla Races Expanded - Android | 2975771801 | есть | — | — | — | 3 | 16 |
| Vanilla Races Expanded - Archon | 3067715093 | нет | — | 1 | — | — | — |
| Vanilla Races Expanded - Fungoid | 3042690053 | есть | — | — | — | — | 7 |
| Vanilla Races Expanded - Genie | 2901424072 | нет | — | — | — | — | — |
| Vanilla Races Expanded - Highmate | 2995385834 | нет | — | — | — | — | — |
| Vanilla Races Expanded - Hussar | 2893586390 | есть | — | — | — | — | 1 |
| Vanilla Races Expanded - Insector | 3260509684 | есть | 1 | 1 | 1 | 2 | 6 |
| Vanilla Races Expanded - Lycanthrope | 3114453100 | есть | — | — | — | — | 3 |
| Vanilla Races Expanded - Phytokin | 2927323805 | есть | — | — | 1 | — | 1 |
| Vanilla Races Expanded - Pigskin | 3164798809 | нет | — | — | — | — | — |
| Vanilla Races Expanded - Sanguophage | 2963116383 | есть | — | — | — | — | 6 |
| Vanilla Races Expanded - Saurid | 2880990495 | есть | — | — | — | — | 4 |
| Vanilla Races Expanded - Starjack | 3531912428 | нет | — | — | — | — | — |
| Vanilla Races Expanded - Waster | 2983471725 | нет | — | — | — | — | — |
| Vanilla Recycling Expanded | 3155781848 | есть | — | — | — | — | — |
| Vanilla Skills Expanded | 3400246558 | есть | — | — | — | — | — |
| Vanilla Temperature Expanded | 3202046258 | есть | — | — | — | — | — |
| Vanilla Textures Expanded | 2016436324 | нет | — | — | — | — | — |
| Vanilla Trading Expanded | 2785616901 | нет | — | — | — | 7 | 8 |
| Vanilla Vehicles Expanded (заявлена до 1.6) | 3014906877 | есть | — | 1 | — | — | 9 |
| Vanilla Vehicles Expanded - Tier 3 (заявлена до 1.6) | 3047892432 | нет | — | — | — | — | — |
| Vanilla Weapons Expanded - Bioferrite | 3287469135 | нет | — | — | — | — | — |
| Vanilla Weapons Expanded - Non-Lethal | 2454918354 | нет | — | — | — | — | — |
| Vehicle Framework (заявлена до 1.6) | 3014915404 | есть | 5 | 11 | 1 | 15 | 34 |

**Без своих сборок (24), по коду кандидатов нет:** Vanilla Animals Expanded, Vanilla Apparel Expanded, Vanilla Armour Expanded, Vanilla Backstories Expanded, Vanilla Base Generation Expanded, Vanilla Brewing Expanded - Coffees and Teas, Vanilla Fishing Expanded - Fishing Treasures AddOn, Vanilla Furniture Expanded - Production, Vanilla Ideology Expanded - Hats and Rags, Vanilla Ideology Expanded - Icons and Symbols, Vanilla Ideology Expanded - Relics and Artifacts, Vanilla Ideology Expanded - Sophian Style, Vanilla Plants Expanded - Succulents, Vanilla Storytellers Expanded - Perry Persistent, Vanilla Vehicles Expanded - Upgrades, Vanilla Weapons Expanded, Vanilla Weapons Expanded - Coilguns, Vanilla Weapons Expanded - Frontier, Vanilla Weapons Expanded - Grenades, Vanilla Weapons Expanded - Heavy Weapons, Vanilla Weapons Expanded - Laser, Vanilla Weapons Expanded - Makeshift, Vanilla Weapons Expanded - Quickdraw, Vanilla Weapons Expanded - Tribal.


## Отказ от Multiplayer Compatibility (решение 12.12.2026)

Владелец проекта решил не использовать Multiplayer Compatibility: поддержку модов ведём сами. Оценка объёма: около 590
регистраций в 73 модулях (простые методы ~190, лямбды и делегаты ~350, обработчики сериализации ~150, замены Rand).

**Порядок.**
1. Готово (код): `MpCatalog.cs`. Каталог `MpApi/sync-catalog.txt` (встроенный ресурс) загружается при старте, если
   Multiplayer Compatibility не установлен. Регистрации методов (`M`), делегатов-лямбд (`D`) и полей (`F`) читаются по ключу
   `Тип::метод(типы)`; нет типа — мод не стоит, молча пропускаем; нет метода при наличии типа — один раз пишем в журнал.
2. Сделать один раз: запустить игру с Multiplayer Compatibility и модами и переменной `RIMCOOP_DUMP_SYNC=/путь/файл`. Файл
   со всеми регистрациями (строки `#code` несут код: преобразователи, обработчики, их пишем руками) положить в `sync-catalog.txt`.
   Так каталог точно совпадает с тем, что делают модули, без угадывания по IL (формы IL слишком разные).
3. Руками: `RegisterSyncWorker` (~150), преобразователи, пред/пост-вызовы, замены Rand (`PatchPushPopRand` и др. в
   `ModDeterminism`/`ModEffects`), диалоги и сессии.
4. После этого убрать плашку «нужен Multiplayer Compatibility» (`NoMpCompat.*`).

**Результат первой выгрузки (12.12.2026).** Игра с 97 модами коллекции и Multiplayer Compatibility на 1.7 до конца не
загружается (зависла на значках построек; много 1.6-модов ломаются), поэтому выгрузка делается сразу после того, как модули
зарегистрировались (в `ClearCaches`). Получено 246 строк: 215 в каталог, 5 с кодом (`#code`) ждут ручного переноса:
`Outposts.WITab_Outpost_Gear.TryEquipDraggedItem_Equipment`, `VFETribals.GameComponent_Tribals.AddCornerstone`,
`VREAndroids.Window_AndroidCreation/Modification.AcceptInner`, лямбда `Outposts.Outpost.GetGizmos`. Модули, которые на 1.7
не успели (часть VEF, Psycasts, Vehicle Framework и др.), в каталог не попали: их нужно выгрузить отдельными запусками с
меньшим набором модов или перенести руками. Сырой файл: `QA/results/sync-dump/sync.txt`.

**Проверка загрузчика (12.12.2026).** Игра на 1.7 без Multiplayer Compatibility, моды: Framework, Outposts, Insector, The Generator, Recycling, Genetics. Журнал: «Sync catalogue: 93 registrations», затем «71 sync methods, 4 sync fields, 18 sync delegates»; ненайденных нет. Что из этого синхронизируется по-настоящему между двумя игроками, не проверялось.

## Повторный разбор 12.12.2026 (IL всех 117 модов)

Сборки модов в `workshop-mods` отстали от Steam (Framework, Psycasts, Empire, Vehicles Expanded, Gravship): разбирать по
копии из Steam. Исправлено в `ViewFixes.cs` и `ModDeterminism.cs` (см. CHANGELOG). Все записи каталога, кроме четырёх
записей Fishing, находятся в нынешних сборках.

Осталось без исправления:
- Fishing: четыре лямбды каталога и модуль не подходят к нынешней версии мода, список рыб не синхронизируется.
- Лямбды каталога записаны по порядковым номерам компилятора: после обновления мода номер может указать на другую
  лямбду того же класса, и загрузчик этого не заметит. Нужна сверка при обновлениях.
- Окна без синхронизации: Trading Expanded, Winston Waves (награды, счётчик), Hair Expanded, патрули и сервисы
  Deserters; перетаскиваемая полоска корыта Ranching.
- Отладочные действия Genetics (`SuperItemSpawner`, `SpawnPawnWithQuality`) берут карту в камере.
