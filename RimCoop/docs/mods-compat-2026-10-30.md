# RimCoop — совместимость базового набора модов (30.10.2026)

Проверено по файлам модов из Steam Workshop (`workshop-mods/`, сборки для 1.6) и по исходникам RimCoop (протокол 42).
Метод: разбор IL каждой DLL — Harmony-патчи, классы окон/дезигнаторов/кнопок, вызовы недетерминированных API
(`UnityEngine.Random`, `System.Random`, `Time.*`, `DateTime.Now`, `Find.CurrentMap` в симуляции), прямые записи в
состояние игры из интерфейса. В игре ничего не запускалось — выводы нужно подтвердить QA-прогоном.

Как RimCoop уже покрывает моды «бесплатно»:
- кнопки (gizmo) любых модов — повтор по типу кнопки и методу действия (`NativeGizmoInput`);
- дезигнаторы любых модов — общий мост (`NativeDesignatorInputPatch`);
- пункты ПКМ-меню на карте — по индексу (`NativeFloatMenuInput`);
- приказы пешкам (`TryTakeOrderedJob`), запрет вещей, политики еды/одежды/зон, расписание, приоритеты работ;
- одинаковые файлы модов и их `Mod_*.xml` настройки проверяются отпечатком при подключении.

Не покрыто: собственные окна модов, кнопки во вкладках, которые пишут поля напрямую, ПКМ-меню на кнопках
архитектора, случайность не через `Verse.Rand`, симуляция, читающая `Find.CurrentMap`.

---

## 1. Работают нативно (ничего делать не нужно)

| Мод | Почему |
|---|---|
| [FSF] Filth Vanishes With Rain And Time (1508341791) | Только XML-патчи. |
| Bionic icons (1677616980) | Текстуры и дефы для интерфейса. |
| No Pseudo Translate (2808842065) | Влияет только на текст в dev-режиме, а он в коопе выключен. В папке есть только сборка для 1.3. |
| Non uno Pinata rus (2782016838) | Перевод. |
| Quality Colors (3513846773) | Только цвета в интерфейсе. Кэш с `DateTime.Now` используется только для отрисовки. |
| Pawn Target Fix (2014789938) | Патч выбора цели в симуляции. Кэш сбрасывается каждый тик, ключ — ID вещей. Детерминирован. |
| Smarter Deconstruction and Mining (2398365712) | Только проверка крыш в `MakeNewToils`, детерминирована. **Но:** в папке есть сборки только для 1.2–1.4, а в 1.6 загрузится сборка 1.4 — проверь, обновлён ли мод в Workshop. |
| Camera+ (867467808) | Камера и маркеры — только интерфейс. Правила маркеров хранятся в мире (`WorldComponent`), поэтому после ресинка у гостя будут правила хоста. Это косметика. |
| RimHUD (1508850027) | Интерфейс. Выбор еды/одежды/зоны/расписания идёт через сеттеры, которые RimCoop уже перехватывает (`set_CurrentFoodPolicy`, `set_CurrentApparelPolicy`, `set_AreaRestrictionInPawnCurrentMap`, `SetAssignment`). Подтвердить в игре. |
| HugsLib (818773962) | Библиотека для Allow Tool. Сама по себе безопасна. Проблема её настроек — в разделе 3. |
| [sbz] Neat Storage (3416243474), [sbz] Gravship Storage (3537905298) | Только XML поверх Adaptive Storage Framework. Работают, когда работает ASF (см. ниже). |

**Smart Speed (1504723424)** — работает у хоста. Скорость меняется через `TickRateMultiplier`, а темп задаёт хост.
Два мелких ограничения:
- гость не может включить ультраскорость: `NativeTimeInputPatch` отбрасывает скорость > 3. Нужно пропускать значение 4
  (`ApplyLockCommand` уже принимает 0..4);
- RimCoop ограничивает темп до 15× (`LockstepSession`, `Math.Min(15f, …)`). Если в настройках Smart Speed множитель
  выше, он будет обрезан.

## 2. Почти работают — одна точечная правка

**Adaptive Storage Framework (3033901359)** — зависимость Neat Storage и Gravship Storage.
Для Multiplayer мод синхронизирует только один метод: `AdaptiveStorage.ContentsITab.EjectThing(Thing, int, IntVec3)`
(кнопка «выбросить» во вкладке содержимого). Остальное — `ITab_Storage` и кнопки — RimCoop уже покрывает.
→ Добавить его в `CallSync.Specs` (статический метод, аргументы Thing/int/IntVec3). Типы моды нужно разрешать
через `AccessTools.TypeByName` и пропускать, если мода нет.

## 3. Не работают — будет рассинхрон

### Common Sense (1561769193)
- `JobGiver_Wander_TryGiveJob_CommonSensePatch.Postfix` вызывает `UnityEngine.Random.Range` в симуляции (укрытие от
  погоды при блуждании) → **рассинхрон** в дождь/снег.
  → Транспайлер: заменить `UnityEngine.Random.Range(int,int)` на `Verse.Rand.RangeInclusive`/`Range`.
- Кнопка «выгрузить» во вкладке снаряжения (`ITab_Pawn_Gear.DrawThingRow`) пишет `CompUnloadChecker` напрямую → у других
  игроков отметки нет. → `EditWatch` вокруг `DrawThingRow` с корнем = comp вещи в строке (адрес `comp:` уже есть).
- Кнопка «Убрать перед работой» (`CleanCommand_Toggle`) — обычный `Command_Toggle`, повторяется автоматически.

### Smarter Construction (2202185773)
- `Patch_WorkGiver_Scanner_GetPriority.PriorityPostfix` использует статический `System.Random` → разные приоритеты
  строительства у игроков → **рассинхрон**. → Транспайлер `System.Random.Next` → `Verse.Rand.Range`
  (или префикс, который подменяет поле Random на детерминированную обёртку).

### RunAndGun — Continued (3562365100)
- `MentalStateHandler_TryStartMentalState.shouldRunAndGun` — `UnityEngine.Random.Range` при бегстве врагов →
  **рассинхрон** в каждом бою с отступлением. → Та же замена на `Verse.Rand`.
- Переключатель «стрелять на ходу» — `Command_Toggle`, повторяется автоматически.

### Blood Animations (3228047321)
- `Verb_TryCastNextBurstShot.ThrowCasing`/`ThrowCasingTurret` сначала проверяют `GenView.ShouldSpawnMotesAt` (зависит
  от камеры и текущей карты игрока), потом берут `Rand.Range` → поток `Rand` расходится у того, кто смотрит на бой →
  **рассинхрон**.
- Свой класс `BloodAnimations.FleckMaker` (и `FleckThrownBlood`, `MoteThrowCasing..ctor`) тоже берёт `Rand`, но в
  `VisualRandIsolation` его нет.
→ Добавить эти типы/методы в `VisualRandIsolation.VisualTypes` (обернуть в push/pop `Rand`). Проверить, что дайджест
  не считает моты (гильзы появляются только у того, кто смотрит). Временное решение — выключить гильзы
  (`bulletCasingToggle`) в настройках у всех.

### Non uno Pinata (1778821244)
- Кнопки во вкладке снаряжения (что снимать с трупа/пленника) пишут `CompStripChecker.ShouldStrip` напрямую →
  **рассинхрон**. → Та же правка, что у Common Sense: `EditWatch` вокруг `ITab_Pawn_Gear.DrawThingRow`.
- Остальное — патчи симуляции (выпадение, раздевание, кремация), детерминированы.

### Allow Tool (761421485) + HugsLib
1. **ПКМ по кнопкам приказов** (`Command_GizmoOnGUI_Patch` → `MenuEntry_*`: «разрешить всё видимое», «срочно унести всё»,
   «собрать урожай в доме», «срубить всё», «отменить чертежи», «добить всех» и т.п.) и **горячие клавиши**
   (`HotKeyHandler`) напрямую ставят/снимают обозначения через `DesignationManager` → **рассинхрон**.
   → Общая правка (раздел 4, п. B): перехватывать `DesignationManager.AddDesignation/RemoveDesignation` вне тика
   из ввода игрока.
2. `Designator_SelectSimilar` (и `…Reverse`) только выделяет вещи, но мост дезигнаторов превратит это в команду и
   **выделит вещи у всех игроков**. → Исключить, как `Designator_Eyedropper`.
3. `WorkGiver_HaulUrgently.GetHaulablesForPawn` / `HaulUrgentlyCacheHandler` обновляют кэш по `Time.unscaledTime`
   (реальное время) → у игроков разные списки вещей «срочно унести» → **рассинхрон**.
   → Префикс: обновлять кэш по `TicksGame` (или сбрасывать каждый тик).
4. Настройки Allow Tool лежат в общем файле HugsLib (`Config/HugsLib/ModSettings.xml`), а не в `Mod_*.xml` → **не
   попадают в отпечаток**. Если настройки у игроков разные (например, шанс черепа при «добить»), будет тихий
   рассинхрон. → Добавить этот файл (или разделы общих модов) в `Fingerprint()`.
5. Режим охоты отряда (`Command_PartyHunt`) — `Command_Toggle`, повторится. Сам режим хранится в `WorldSettings`
   (WorldComponent). Проверить в игре.

### Choose Where To Land (3537970831)
- При прилёте (`PawnsArrivalModeWorker_ChooseWhereToLand.TravellingTransportersArrived`, это код симуляции) мод ставит
  игру на паузу и открывает `Find.Targeter` **у всех игроков**. Выбранная клетка сразу высаживает капсулы локально →
  **рассинхрон** (и прицел появляется у всех).
  → Сделать по образцу посадки гравикорабля (`NativeGravship`): прицел только у игрока, который отправил капсулы
  (или у хоста). Клетка → команда, капсулы высаживаются у всех в одном тике, у остальных часы на паузе
  (`Decisions.HoldsClock`). Временное решение — выключить `useCustomLandingSpot` в настройках.

### Prisoner Management Panel (3523828989)
- Своя вкладка (`MainTabWindow_PrisonersTab`) пишет напрямую в `Pawn_GuestTracker` (режим общения, кровь, гемоген)
  и в свои `GameComponent` (политики операций, настройки по умолчанию, расписание извлечения генов) → **рассинхрон**.
- Столбец «раздеть» (`PawnColumnWorker_Strip`) напрямую добавляет обозначение Strip (покрывается п. B).
- **Опасно:** `GeneExtractionScheduler.GameComponentTick` → `GeneAllocator.ExecuteGeneExtraction…` использует
  `Find.CurrentMap` прямо в тике. Если игроки смотрят на разные карты — **рассинхрон даже без кликов**.
  → Префикс на `GameComponentTick`/`ExecuteGeneExtractionByPawns`: выполнять для каждой карты игрока через
  `MapContext.Run` (или для карты хоста по фиксированному правилу).
- Правки: адрес `gcomp:<Тип>` для `GameComponent` в `EditAddress` (раздел 4, п. C); `EditWatch` вокруг
  `MainTabWindow_PrisonersTab.DoWindowContents` и трёх окон (`Dialog_ManageSurgeryPolicies`,
  `Dialog_ManagePrisonerInteraction`, `Dialog_ManageGeneExtract`) с корнями = трекеры пленников + 4 GameComponent мода.
  Либо `CallSync` на `SetAllowBloodfeed`, `SetAllowHemogenHarvest`, `SetPrisonerInteractionModeForPawn`.

### Character Editor (1874644848) — «если есть возможность»
- Сотни прямых правок пешек, предметов, фракций и генов плюс `System.Random`. Синхронизировать каждое действие
  нереально.
  → Добавить окна редактора (`CharacterEditor.CEditor` + его диалоги) в `HostOnlyWindows`: открыть может только хост,
  после закрытия — ресинк гостей. Механизм уже есть, правка небольшая.

### Map Preview (2800857642)
- Автор сам пишет, что мод несовместим с Multiplayer.
- Перегенерация сида тайла (`SeedRerollData`, WorldComponent) у гостя меняет только его мир → новая карта
  сгенерируется по-разному → **рассинхрон**. → Перегенерацию разрешить только хосту (окно `MapSeedRerollWindow` в
  `HostOnlyWindows` + ресинк) или сделать командой.
- Мод патчит `Verse.Rand` (`Seed/Value/Int/PushState/PopState`, начальное значение из `DateTime.Now`), чтобы поток
  превью не трогал основной `Rand`. Логически это изолировано, но рискованно для lockstep.
  → QA: открыть превью у гостя во время игры и проверить дайджест на несколько тысяч тиков.
- Само превью (окно на карте мира) — интерфейс.

## 4. Общие правки в RimCoop (закрывают большую часть списка)

A. **Личные и общие настройки модов.** Сейчас `Fingerprint()` требует одинаковые `Mod_*.xml` у **всех** модов.
   Тогда Camera+, RimHUD, Quality Colors, Map Preview (интерфейс) и Smart Speed заставят игроков копировать чужие
   настройки интерфейса. Нужен список «только интерфейс»: их настройки не сравниваются. И наоборот, добавить
   `HugsLib/ModSettings.xml` для Allow Tool.
B. **Ловушка для прямых обозначений.** Патч на `DesignationManager.AddDesignation`/`RemoveDesignation`
   (и `RemoveAllDesignationsOn`) вне тика из ввода игрока → команда, как `CompForbiddable.set_Forbidden`.
   Закрывает ПКМ-меню и горячие клавиши Allow Tool, столбец «раздеть» и похожие кнопки в других модах.
C. **Адреса компонентов.** `gcomp:<Тип>`, `wcomp-world:<Тип>`, `mcomp:<map>:<Тип>` в `EditAddress`. Тогда
   `EditWatch` подойдёт и для окон модов, которые хранят данные в своих `GameComponent`/`WorldComponent`/`MapComponent`.
D. **`CallSync.Specs` для модов** — необязательные записи (тип ищется по имени, нет мода — пропуск):
   ASF `ContentsITab.EjectThing`, методы Prisoner Management Panel.
E. **Детерминизм в чужом коде.** Небольшой набор транспайлеров `UnityEngine.Random`/`System.Random` → `Verse.Rand` для
   конкретных методов (Common Sense, Smarter Construction, RunAndGun). Полезно сделать и общий «аудит модов» при старте:
   пройти IL методов, которые патчат симуляцию, и записать в журнал хоста предупреждение о `UnityEngine.Random`,
   `System.Random`, `Time.*`, `DateTime.Now`, `Find.CurrentMap`. Как D-24, только для модов.
F. **`VisualRandIsolation`** — добавить визуальные типы Blood Animations.
G. **Исключения моста дезигнаторов** — `AllowTool.Designator_SelectSimilar*`.
H. **`HostOnlyWindows`** — окна Character Editor и `MapSeedRerollWindow`.
I. **Прицел, открытый симуляцией** (Choose Where To Land) — общий шаблон «решение одного игрока, остальные ждут»,
   как у посадки гравикорабля.
J. **`EditWatch` для `ITab_Pawn_Gear.DrawThingRow`** — Common Sense, Non uno Pinata и Smart Medicine.

Порядок: A → B → E → F → J → G → H → D → C → I (по соотношению пользы и трудозатрат).

## 5. Ещё шесть модов (нашлись на ноутбуке позже)

| Мод | Вердикт | Почему |
|---|---|---|
| Dubs Break Mod (1722398508) | Работает | Один патч `MentalBreaker.CurrentPossibleMoodBreaks`, результат у всех одинаковый. |
| Undraft After Tucking (2157495459) | Работает | Один патч `JobDriver_TakeToBed`. |
| Pick Up And Haul — Continued (3526273433) | Работает (проверить в долгой игре) | Ручные патчи переноски. Случайности не через Rand и реального времени нет. `HashSet<Thing>` упорядочен по `thingIDNumber` (`Thing.GetHashCode`), поэтому одинаков у всех. |
| [sbz] Fridge (3486264784) | С ограничениями | ASF + `WallFridgeMapComponent` и патчи проходимости, результат у всех одинаковый. Ограничение как у ASF (`EjectThing`). |
| Smart Meditation (2800676538) | **Рассинхрон** | `TryGiveJobFromJoyGiverDefDirectPatch.Prefix` использует статический `System.Random` при выборе отдыха. → Транспайлер на `Verse.Rand`. |
| Smart Medicine — Continued (3526251680) | **Рассинхрон** | Не синхронизированы: запас лекарств (`ITab_Pawn_Gear.DrawThingRow` и `Dialog_StockUp`), лекарство на отдельную рану (ПКМ, `PriorityCareComp`, это GameComponent), «операции без ограничений» (столбец и `Dialog_MedicalDefaults`). → Правки J и C из раздела 4 и `CallSync` на сеттеры мода. Само лечение работает. |

## 6. Метка совместимости в окне «Моды» (0.18.1)

- В конце каждой строки списка модов — метка, при наведении — подсказка с пояснением (`src/RimCoop.Mod/ModCompatBadges.cs`).
- Оценки проверенных модов — в `Mod/Compat/ModCompat.xml` (31 мод, ru/en). Статусы: `Native` → `OK`,
  `Limited` → `OK*`, `NeedsWork` → `!`, `Unsupported` → `X`.
- Моды не из списка оцениваются автоматически: без DLL → `OK?`; есть код → `?`; найдены `UnityEngine.Random`,
  `System.Random`, `Time.*`, `DateTime.Now`, потоки → `?!`. Код сканируется только у модов, включённых при запуске
  игры (по одному моду за кадр). Сканер также считает патчи Harmony и собственные окна.
- Когда RimCoop начнёт поддерживать мод, достаточно поменять его `status` в `ModCompat.xml`.
- Логика (разбор списка, правила оценки, классификация вызовов) — в `RimCoop.Core/ModCompat.cs`, покрыта 7 проверками
  в `RimCoop.Checks`.
