# Проверка детерминизма RimWorld 1.6 для lockstep (27.10.2026)

Цель: найти всё, что может сделать симуляцию хоста и гостя разной при одинаковом сохранении и
одинаковых командах. Источник: полный IL Assembly-CSharp (RimWorld 1.6.4871), граф вызовов от
`TickManager.DoSingleTick` (≈36 600 достижимых методов) и от точек входа интерфейса (окна, оповещения,
кнопки, подсказки, панель осмотра). Инструменты анализа лежат в облачной сессии (/tmp/claude-0/ui:
parse.py, an.py, sim.py, nd.py, hash.py); проверка во время игры — qa/UiWriteProbe.cs.

## Классы проблем и что с ними сделано

| Класс | Что искали | Найдено и исправлено | Осталось |
|---|---|---|---|
| Камера управляет симуляцией | вызовы CameraDriver, GenView, Find.CurrentMap, WorldRendererUtility из тиков | D-23: частота TickInterval (Thing/Projectile/WorldObject.UpdateRateTicks), эффекты и звуки тянули Rand только когда видны; D-24: камера-тряска PitGate, эффекты UndercaveMapComponent, UnnaturalCorpse.IsOutsideView / UnnaturalCorpseTracker / AnomalyUtility.TryGetNearbyUnseenCell (в симуляции «никто не смотрит») | — |
| Реальное время в тике | Time.deltaTime/realtime/frameCount, DateTime, Stopwatch из тиков | D-24: GameConditionManager.MapBrightnessTracker.Tick, CompSkyfallerRandomizeDirection.CompTick теперь 1/60 с за тик | Mote с realTime (только визуал) |
| Хеш объекта вместо id | object.GetHashCode() на типах без переопределения | D-24: WindManager (сид ветра от Map → разная выработка ветряков), WorldComponent_LocationGenerator (фаза 90 000-тикового цикла от PlanetLayer) | ItemAvailability: ключ кэша с хешем фракции (только коллизии ключа, редкость) |
| Порядок Dictionary/HashSet | перебор коллекций с ключами без GetHashCode | не проблема: в Mono порядок перебора — порядок вставки, одинаковый при одинаковых операциях | — |
| Настройки машины (Prefs) | Prefs.* из тиков | D-24: Prefs.PreferredNames при создании пешек (имена и Rand) — в симуляции пустой список | AutomaticPauseMode / PauseOnLoad пауза у хоста — ожидаемо |
| Общие настройки колонии, меняемые напрямую | Find.PlaySettings | D-24: autoHomeArea, autoRebuild и все defaultCareFor* теперь идут командой WorkMode с именем поля (раньше менялись только у нажавшего) | — |
| Интерфейс пишет состояние | runtime-зонд UiWriteProbe (≈5 000 методов) | D-18, D-19, D-21, D-22 | окна, которые сценарий не открывает (отношения, здоровье, навыки, торговля) — прогнать зонд вручную |
| Кэши с временем жизни | геттеры «TicksGame < last + N → старое, иначе пересчитать» | D-24: DangerWatcher.DangerRating (101 тик; рассказчик, праздники, свадьбы; музыка спрашивает каждый кадр), Zone_Fishing (2), Hediff_Deathrest.Paused, IncidentWorker.CanFireNow — вне симуляции поля восстанавливаются | per-tick кэши (CurInstantLevel и т. п.) безопасны |
| Обновления раз в кадр | Map.MapUpdate, Game.UpdatePlay, TickManagerUpdate | D-16 (электросети, регионы, свет), D-20 (небо) | WeatherManager/Area/Lord/Signal Update — только визуал или счётчики кадра |
| Потоки | Parallel, ThreadPool, Tasks, GenThreading | D-15 (пути); FastTileFinder пишет по индексу — детерминирован | Burst-задачи поиска тайлов: одинаковы на одном типе процессора |
| Сохранение мутирует игру | ExposeData при записи | D-17 (SaveSync) | — |

## Риски, которые так не закрыть

- **Разные платформы.** Mathf/Math (sin, pow, exp) вызывают системную libm; Windows и macOS, x86 и ARM
  могут давать разные последние биты float. Сверка каждые 60 тиков это поймает, пересинхронизация
  вылечит, но при игре Windows ↔ Mac пересинхронизации могут быть частыми. Проверить живой игрой.
- **Диалоги из симуляции.** Торговля, имя колонии/пешки, события с выбором открываются на всех узлах;
  выбор игрока пока не синхронизируется командой.
- **Моды.** Анализ покрывает только ванильную сборку и DLC.
