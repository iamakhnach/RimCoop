# Инструкция по тестированию RimCoop

Все команды ниже приведены для запуска из корня репозитория RimCoop. Для расследования отдельного расхождения используйте [процедуру разбора рассинхронов](../docs/DESYNC-ANALYSIS.md). Для проверки стороннего мода используйте [протокол совместимости](../docs/MOD-CHECK.md).

## Выбор проверки

| Что изменилось | С чего начать | Что подтверждает проверка |
| --- | --- | --- |
| Кодеки, рамки протокола, отпечатки сборок, модели команд | `dotnet run -c Release --project tests/RimCoop.Checks` | Контракты Core, обработку некорректных данных и целостность ресурсов |
| Номера пакетов, порядок команд, пауза, подтверждения и checkpoint | `dotnet run -c Release --project tests/RimCoop.LockstepTests` | Логику Core; для поведения движка добавьте парный сценарий в игре |
| Изменение симуляции, игрового патча или работы стороннего мода | Один сценарий из `--simulation --scenarios` либо мини-тест | Поведение выбранной операции у двух клиентов |
| Гизмо, меню или окно | Один сценарий `--features` или ручная проверка двумя клиентами | Какие действия локальны и какие повторяются в общей симуляции |
| Настройка новой колонии | `--setup` | Зеркалирование создания колонии в лобби |
| Сборка перед выпуском | Выбранные сценарии, затем широкая проверка и отдельный `--soak` | Покрытие перечисленных сценариев и длительность сверенного интервала |

Оба проекта Core запускаются целиком. Встроенного выбора отдельных проверок по имени у них нет. Полный каталог имён приведён ниже.

Проверки `queued order flag roundtrip`, `cursor frames do not fill the queue of a busy game`, `a large dragged area is one command` и дополненная `settings files with keys are not handed out` (команда `dotnet run -c Release --project tests/RimCoop.Checks`, данные заданы в самих проверках, без игры): PASS, когда флаг очереди приказов переживает кодирование; 400 сообщений курсора при незанятом читателе не обрывают соединение и не вытесняют команду; область 200×200 клеток помещается в одну команду; ключи под разными именами распознаются, а привязки клавиш нет.

Проверка `draft operations are cut to the size of a command and read back` (та же команда, данные заданы в проверке, без игры): PASS, когда список действий черновика делится на части не больше команды и читается обратно без потерь, а гостю такую команду слать нельзя.

Проверки `command RNG report: …` (4 штуки; команда `dotnet run -c Release --project tests/RimCoop.Checks`, трассы заданы в самих проверках, без игры): PASS, когда равные потоки не дают виновника, разное число обращений к RNG называет первую такую команду с её определением, поток, разошедшийся ещё до команды, винит предыдущие тики, а сравниваются только команды из обеих трасс по порядку.

Проверка `a pawn draft travels and only its changes are read` (команда `dotnet run -c Release --project tests/RimCoop.Checks`, данные заданы в проверке, без игры): PASS, когда черновик пешки переживает кодирование, называются только изменившиеся разделы и записи списков, а слишком длинный текст отклоняется.

Проверка `a settings file without values counts as no file` (команда `dotnet run -c Release --project tests/RimCoop.Checks`, данные заданы в проверке, без игры): PASS, когда пустой блок `ModSettings` не участвует в сравнении, а блок со значением или с очищенным списком участвует.

Проверка `sync backs up guest-only settings and the next join is accepted` запускается командой `dotnet run -c Release --project tests/RimCoop.Checks`. Она использует временный XML гостя и локальный TCP-хост без этого файла. PASS означает, что исходный отпечаток блокирует вход, XML сохраняется в резервной копии и после пересчёта отпечатка следующее подключение принимается. Проверка также проверяет повторное применение сброса и сохранность XML при недоступном содержимом файла хоста. RimWorld для неё не нужен.

Проверка `mod search: fields, typos, layout, initials, exclusions` (та же команда, описание мода задано в самой проверке, без игры): PASS, когда поиск называет поле, в котором нашёл слово, принимает инициалы, опечатку, другую раскладку и «ё» вместо «е», а лишнее слово, чужое поле и `-слово` мод не показывают.

Проверка `mod list history: undo, redo and unsaved changes` (та же команда, списки заданы в самой проверке, без игры): PASS, когда отмена и повтор возвращают прежние списки по шагам, новое изменение убирает повтор, а перенос одного мода называется одним перемещением.

Снимки окна модов: `QA_WIDTH=1440 QA_HEIGHT=900 QA_HOST_ARGS="-rimcoopuitourmods" tests/Integration/run.sh --ui` держит по 45 секунд три вида окна (обычный, с превью и тремя выделенными модами, поиск по автору) и пишет в `ui-ru.log` строки `QA UITOUR] mods …` с числом выделенных и показанных модов. Снимки `tour-ru-1*.png` появляются, только пока окно игры видно на экране.

Проверка `taking the host's settings keeps a backup of the player's file` (та же команда, временный каталог): PASS, когда после замены файл содержит настройки хоста, прежний файл гостя лежит в `.bak`, а запись на пустое место копию не создаёт.

Проверка `the mod list and settings go only to a player with the code or the host's approval` (та же команда, локальный TCP-хост): PASS, когда без кода, с неверным кодом и после отказа хоста список модов и настройки не приходят, а с верным кодом или после разрешения приходят.

Проверка `word lists of a translation change the fingerprint, documentation does not` (та же команда, временный мод): PASS, когда `Languages/*/Strings/*.txt` меняют отпечаток, переводы строк Windows и прочие `.txt` не меняют.

Проверка `players with the same name get different names` (та же команда): PASS, когда совпавшее имя получает номер и остаётся не длиннее предела.

Проверка `a full or stopped host says so, after checking the code` (та же команда, локальный TCP-хост): PASS, когда гость получает причину отказа, а с неверным кодом видит только отказ по коду.

Проверка `the size of a command's text is counted in bytes` (та же команда): PASS, когда русский текст на пределе в байтах кодируется, а на букву длиннее отклоняется до отправки.

Проверка `a command cannot name library types with side effects` (та же команда): PASS, когда значения и коллекции разрешены, а файлы, процессы и коллекции из них отклоняются.

## Игровой раннер

Нужны macOS, .NET SDK, изолированная копия RimWorld в `QA/games` и одинаковый набор модов у двух клиентов. Мод компилируется против библиотек этой копии (`QA/games/RimWorld17`). Версию фактически запущенной игры берите из строки запуска в журнале.

| Команда после `bash tests/Integration/run.sh` | Назначение и признак завершения |
| --- | --- |
| Без аргументов | Два процесса, общий сценарий приказов, интерфейса, сохранения и повторного подключения. См. ожидаемые проверки ниже. |
| `--simulation` | Сокращённый парный прогон без тура интерфейса. Проверяет паузу, групповые приказы, автосохранение, переподключение и остановку сессии. |
| `--simulation --scenarios` или `--scenarios` | Сценарии симуляции. `QA_SCENARIOS` выбирает имена через запятую. Раннер также выполняет соответствующую базовую часть. |
| `--features` | Парные проверки игровых действий. `QA_ONLY` выбирает имена `f-…` через запятую; если во время проверки часы стоят на паузе, тест включает обычную скорость (строка `the clock is paused during the check`); `QA_IDLE_TICKS=N` после проверок гонит колонию N тиков на максимальной скорости без команд (проверка `idle`: расхождений нет) — так ловятся рассинхроны, которые проявляются только после того, как действия закончились. Раннер также выполняет базовую часть. |
| `--monkey` | Автоматический обход окон и кнопок гостя. `QA_MONKEY=tab-Work,world` сужает обход. Смотрите `ui-monkey` и результаты конкретных состояний. Окно гостя должно быть видимым, иначе кнопки не нажимаются и проверка падает. |
| `--soak [N]` | Продолжительная симуляция после базового сценария, по умолчанию 12 000 тиков. Пример для выпускной цели — `--simulation --soak 1000000`. Указывайте фактически сверенный интервал и конфигурацию. |
| `--gravship` | Отдельный сценарий Odyssey. Проверяет ограничения гостя, запуск, ритуал, прибытие, посадку двух кораблей, повторную готовность, конкуренцию и отмену. Состояния этапов сравниваются в двух журналах. |
| `--takeover` | Хост принудительно завершается посреди игры. Гость должен показать окно «Связь с хостом потеряна» (снимок `takeover.png` в папке прогона), стать хостом, загрузить свою копию и прогнать 120 тиков. PASS — строка `QA TAKEOVER] PASS` в журнале гостя. |
| `--setup` | Зеркало шагов создания колонии и совпадение состава пешек. Хост также открывает меню и окно сообщения: в журнале гостя должны быть две строки `Showing what the host has open as text` (`menu|QA menu one…` и `window|QA window text…`; строка окна после перехода на чтение полей сообщения ещё не проверялась прогоном). `QA_SETUP_PREVIEW=1` включает проверку предпросмотра, `QA_SETUP_HOLDSITE=1` оставляет время на экран выбора места, `QA_SETUP_START=1` добавляет запуск колонии. `QA_HOST_ARGS="-rimcoopqashot=<абсолютный путь>.png"` сохраняет снимок экрана хоста с панелью кооп-лобби на странице пешек; `QA_WIDTH`/`QA_HEIGHT` задают размер окна (по умолчанию 1024×720, действует и для других режимов). |
| `--chareditor` | Character Editor на странице стартовых пешек (нужен мод в мастерской, workshop 1874644848; по умолчанию `QA_MODS="brrainz.harmony void.charactereditor"`). Гость открывает редактор, все окна панели и все вкладки, жмёт Enter в каждом; хост меняет цвет волос первой пешки. PASS: все окна открылись (`opened=True`), `pawns unchanged=True` и строка `QA CE] PASS` в журнале гостя. Нажатия мышью и окна Biotech не проверяются. |
| `--chareditor-edit` | Черновик Character Editor в идущей игре (те же моды). Гость открывает редактор на поселенце, меняет цвет волос копии, проверяет, что поселенец не изменился, и нажимает «Готово». PASS: в журнале гостя `separate=True real unchanged=True`, затем `paused=True` и строки `QA CE] PASS host` и `PASS guest` (цвет есть у обоих, игра после паузы прошла 900 тиков), без `DESYNC` и `Lockstep fault`, без перезагрузки колонии и без строки `differently after the draft`. С `QA_CE_ARGS=-rimcoopqacecancel` гость отменяет черновик: PASS, если изменения нет ни у кого. Окна редактора и кнопки панели не нажимаются; сценарий после перехода на черновики ещё не прогонялся. |
| `--ui` | Один клиент, русский интерфейс, открытие экранов в главном меню. Завершение отмечено `QA UITOUR DONE`. |
| `--manual` | Запускает два клиента и открывает лобби. Итог ручного сценария записывает проверяющий. |
| `--selftest` | Проверяет распознавание хороших и заведомо плохих синтетических журналов оценщиком. Игра не запускается. |
| `--score DIR` | Повторно оценивает существующие `host.log` и `guest.log`. Для сценария укажите те же режим и фильтры, что в исходном запуске. Игра не запускается. |
| `--no-build` | Последний аргумент запуска. Использует уже собранную QA-версию из `src/RimCoop.Mod/bin/QA/net9.0`. Проверьте происхождение этой сборки. |

Пример узкого запуска и разбора уже записанной пары журналов.

```bash
QA_PACKS=core QA_SCENARIOS=s-install-race QA_TRACE=off \
  bash tests/Integration/run.sh --simulation --scenarios

QA_PACKS=core QA_SCENARIOS=s-install-race \
  bash tests/Integration/run.sh --simulation --scenarios --score "/абсолютный/путь/к/прогону"
```

| Переменная | Значение |
| --- | --- |
| `QA_ROOT`, `QA_PORT` | Корень тестовой среды и локальный порт, по умолчанию 30513. Отдельный `QA_ROOT` меняет только место результатов и профилей: игра всегда одна, общая копия `QA/games` (`QA_GAMES` переопределяет путь), в ней запускаются оба экземпляра. Для параллельных запусков нужны отдельные корни и порты. |
| `QA_FOCUSED=1` | Только один сценарий из `QA_SCENARIOS` с `--scenarios`. Запускается сразу после общего checkpoint. Фоновая проверка автосохранения отключена. Раннер проверяет результат сценария, совместные дайджесты и состояние обеих сторон. |
| `QA_DLC`, `QA_PACKS` | Подключить DLC в базовом режиме и выбрать их набор. `core` оставляет базовую игру при запуске режима, который обычно включает DLC. |
| `QA_MODS` | Пакеты дополнительных модов через пробел, в нужном порядке. В 1.7 Harmony подключается раннером. |
| `QA_CONNECTOR` | RimCoop Connector в тестовой игре (отдельный мод сразу после RimCoop). По умолчанию ставится, когда в `QA_MODS` есть что-то кроме Harmony; `1` или `0` задаёт явно. |
| `QA_SAVE` | Абсолютный путь к стартовому `.rws` для базового, сценарного и длительного прогонов. Копия сохраняется в каталоге прогона и загружается в тестовом профиле хоста. |
| `QA_TIMEOUT` | Лимит ожидания сценария в секундах. Имеет смысл отличать лимит ожидания от зависания симуляции. |
| `QA_STALL_SECONDS` | По умолчанию 240, `0` выключает. Если лог игры не растёт или тик lockstep не меняется столько секунд при живом процессе, прогон сразу заканчивается как `RESULT: FAIL (stalled: ...)`. В папке прогона остаются `stall.txt` (последний тик и строка лога каждой игры) и `stall-sample-<pid>.txt` (стеки процессов от `sample`). |
| `QA_KEEP_RUNS` | По умолчанию 10, `0` отключает очистку. В прогонах старше последних N удаляются профили и сохранения (журналы рассинхрона `RimCoop/Logs` остаются), логи больше 1 МБ сжимаются gzip. Кэши шейдеров и текстур удаляются сразу после любого прогона. |
| `QA_TRACE`, `QA_UIWRITES` | `off` оставляет периодические дайджесты, `rand` пишет только места вызовов Rand по тикам (мини-тест рассинхрона), `full` включает подробные игровые трассы (на полном обходе упирается в лимит журнала игры, 10 000 сообщений). `QA_UIWRITES=1` добавляет поиск записей в игровое состояние из интерфейса. |
| `QA_HOST_ARGS`, `QA_GUEST_ARGS` | Дополнительные аргументы только указанного процесса. Трасса рассинхрона по умолчанию включена настройкой мода; `-rimcoopdesynctrace` включает её независимо от настройки профиля. |

## Каталог интеграционных проверок

Полный сценарий проверяет следующие группы. Точные имена совпадают со строками `QA CHECK` и `QA HOSTCHECK`.

| Группа | Проверки |
| --- | --- |
| Сессия | `paused-order`, `resume-after-pause`, `session-alive`, `session-alive-after-ui`, `guest-reconnect`, `guest-pause-notice`, `stop-resumes-clock`. Хост проверяет `host-autosave` и `join-pause-notice`. |
| Карта и приказы | `map-reroll`, `map-preview-button`, `dev-tools`, `grouped-designation`, `grouped-build`, `zone-designator`, `float-order`, `rejected-order-notice`, `job-order`. |
| Исследования и настройки | `research-intercepted`, `research-tab`, `apparel-policy`, `medical-field`, `native-storage-edit`, `native-rename`, `native-policy-new`, `native-gizmo`. |
| Диалоги, способности, караван и кровать | `dialog-pending`, `dialog-open`, `dialog-tree-choice`, `dialog-letter-choice`, `dialog-name`, `dialog-name-both`, `dialog-quest-accept`, `ability-cast`, `caravan-form`, `call-bed-owner`. Хост проверяет `dialog-host-pending`, `dialog-host-presence`, `dialog-host-resolved`, `dialog-host-name`, `dialog-host-name-both`. |

`--simulation` ожидает `paused-order`, `resume-after-pause`, `grouped-designation`, `grouped-build`, `session-alive`, `guest-reconnect`, `guest-pause-notice`, `stop-resumes-clock` и две проверки хоста `host-autosave`, `join-pause-notice`.

### Сценарии симуляции

| Сценарий | Что воспроизводит |
| --- | --- |
| `s-fire`, `s-explosion`, `s-lightning` | Пожар, взрыв и удар молнии, их воздействие на клетки и объекты. |
| `s-blood`, `s-filth` | Появление крови, распространение и изменение состояния загрязнений. |
| `s-raid`, `s-predator`, `s-disease`, `s-mental` | Рейд, хищника, болезнь и психический срыв. |
| `s-crops`, `s-tame-hunt` | Посевы и растительность, приручение и охоту. |
| `s-mechanitor`, `s-babies`, `s-slaves` | Действия механитора, младенцев и рабов с соответствующими DLC. |
| `s-install-race` | Конкурирующие команды установки одного объекта. Проверяет единственный чертёж, его отмену и повторную установку. |
| `s-beam-target` | Один залп Beam Graser по движущейся пешке. Требует Biotech. |
| `s-roof-collapse` | Один взрыв убирает опору крыши 3×3. Проверяет фактическое обрушение и итоговый щебень. |
| `s-dev-cheats` | Все читы игры из окна разработчика по очереди общими командами (меню: первые два и последний пункт, в списках первый вариант). Только по имени. |
| `s-step-recovery` | Один общий тик намеренно бросает исключение: все должны перезагрузиться один раз и играть дальше. Только по имени. |
| `s-step-loop` | Ошибка в каждом тике: после трёх восстановлений сессия должна остановиться. Только по имени. |
| `s-dev-droppod` | Чит игры «Drop pod raid at location» общей командой с клеткой отправителя. Прицел не должен остаться ни у кого, капсулы появляются у клетки. |
| `s-hauling` | Конкуренцию двух пешек за перенос стали, древесины и блоков. Проверяет фактическую доставку на склад и согласованность состояния. |
| `s-<пакет>-<группа>` | Обход определений. Пакеты `core`, `royalty`, `ideology`, `biotech`, `anomaly`, `odyssey`. Группы `incidents`, `conditions`, `creatures`, `buildings`, `items`, `abilities`. Выбирайте пакет, который действительно загружен. |

Узкие парные проверки на RimWorld 1.7. При сравнении сборок передайте обеим командам одинаковый `QA_SAVE` с копией тестового сейва и совпадающим набором модов.

```bash
QA_PACKS=core QA_FOCUSED=1 QA_SCENARIOS=s-hauling \
  QA_MODS=Memegoddess.PickUpAndHaul QA_TRACE=off bash tests/Integration/run.sh --scenarios

QA_PACKS=core QA_FOCUSED=1 QA_SCENARIOS=s-install-race \
  QA_TRACE=off bash tests/Integration/run.sh --scenarios
```

- `s-hauling` подготавливает двух грузчиков и 24 стопки по 5 единиц с критическим складом. За 6 000 тиков до склада должны дойти минимум 30 единиц. Проверьте `s-hauling delivered`, одинаковый `SCENSTATE` и отсутствие рассинхронов. Для проверки конкретного патча Pick Up And Haul задайте `QA_HOST_ARGS=-rimcoophaultrace QA_GUEST_ARGS=-rimcoophaultrace`. В этом режиме первый грузчик получает задание от нативного WorkGiver мода для первой стопки. Записи `QA HAUL` отмечают выбор кандидата, выгрузку и укладку для ID подготовленных стопок. При слиянии запись укладки показывает ID итоговой стопки. Отсутствие этапа для исходного ID оставляет путь этой стопки непроверенным.
- `s-install-race` проверяет установку обогревателя в двух разных клетках, отказ дубликата, отмену и успешную повторную установку. Узкий режим дополнительно загружает новый checkpoint и требует одинаковые строки `QA INSTALL ... loaded=True` у хоста и гостя с ID того же обогревателя и чертежа. QA запрашивает checkpoint на паузе сразу после повторной установки, пока строитель не выполнил чертёж. Любой `DESYNC at tick` остаётся FAIL.
- Для `s-camp-wander` задайте `QA_PACKS=odyssey QA_SCENARIOS=s-camp-wander`. Один караван разбивает лагерь на соседней клетке. В `QA CAMP` сверяются два первых диких животных по ID, их задания, цели, Toil и маршрут до и после 600 тиков. Для трассы только этих животных добавьте `QA_HOST_ARGS='-rimcoopjobtrace -rimcooppathtrace' QA_GUEST_ARGS='-rimcoopjobtrace -rimcooppathtrace'`. PASS требует появления лагеря, двух животных и наблюдаемого изменения хотя бы одного состояния, при совпадающем состоянии и отсутствии рассинхронов.
- Для `s-wild-spawn` задайте `QA_SCENARIOS=s-wild-spawn` с `QA_PACKS=core`. После загрузки общего checkpoint фикстура очищает участок в радиусе четырёх клеток и один раз вызывает нативную проверку спавна на плодородной клетке. Ищите совпадающие `QA PLANT` с `ok=1` и `QA WILD` с ID, координатами и видом растения. FAIL, если растение не появилось либо состояния разошлись.
- Для `s-beam-target` задайте `QA_PACKS=biotech QA_SCENARIOS=s-beam-target` в той же команде. Фикстура ставит стрелка и муффало на открытой площадке, задаёт муффало маршрут и делает один залп. Ищите `QA BEAM` с координатами прицела и попадания, `hits` больше нуля, `movedTarget=True`, совпадающие состояния и отсутствие рассинхронов.
- Для `s-roof-collapse` используйте ту же команду с `QA_SCENARIOS=s-roof-collapse`. Фикстура выбирает изолированное место, ставит деревянную опору и девять клеток крыши, затем запускает один взрыв. За 1 500 тиков в `QA ROOF` должны появиться `roofs=0` и список щебня с ID, клетками и толщиной сразу после обрушения, а `SCENSTATE` должен совпасть у обеих сторон. `-rimcooprooftrace` на обеих сторонах пишет в `QA BLAST` порядок вызовов обработки целей этого взрыва и очередь обрушений до её обработки.
- Для `s-dev-cheats`: `QA_PACKS=core QA_FOCUSED=1 QA_SCENARIOS=s-dev-cheats QA_TRACE=off bash tests/Integration/run.sh --simulation --scenarios`, около 15 минут. Перед каждым читом пишется `QA CHEAT] N trying …`, поэтому зависание или падение называет виновника; только названные читы: `-rimcoopqacheatonly=<файл с названиями из игры, по одному в строке>` (путь без пробелов); продолжить с него можно через `QA_GUEST_ARGS=-rimcoopqacheatfrom=N`, пропустить через `-rimcoopqacheatskip=N,M`. Смотрите `Lockstep fault`, `DESYNC`, `CRASH` и `done … LEFT` (оставшееся окно или прицел). Раннер не замечает вставшую сессию: если новых `trying` нет несколько минут, проверьте журнал. Исключения самих читов на неподходящей цели помечают проверку FAIL, это не ошибка мода. Читы, уничтожающие карту колонии, обрывают прогон (`no map left`): продолжайте со следующего номера.
- Для `s-step-recovery`: `QA_PACKS=core QA_FOCUSED=1 QA_SCENARIOS=s-step-recovery bash tests/Integration/run.sh --simulation --scenarios`. PASS: ровно одна пересинхронизация на первом шаге, ни одной на втором. В журналах `Step … failed: … QA tick fault`, затем `Resync scheduled` и `Lockstep resumed`.
- Для `s-step-loop`: та же команда с `QA_SCENARIOS=s-step-loop QA_TIMEOUT=240`. Раннер завершается `TIMEOUT`, это ожидаемо: сессия стоит. Успех: в `host.log` три `Resync scheduled: Step …`, затем `Lockstep fault` со словами `came back after 3 resyncs`.
- Список читов [docs/CHEATS.md](../docs/CHEATS.md): сценарий `s-dev-cheats` при старте пишет строки `QA DOC]`. Только выгрузка со всеми DLC: `QA_FOCUSED=1 QA_SCENARIOS=s-dev-cheats QA_GUEST_ARGS=-rimcoopqacheatfrom=9999 bash tests/Integration/run.sh --simulation --scenarios` (раннер пишет `FAIL`, потому что шагов нет, это ожидаемо). Затем `tools/cheats-doc.py <guest.log выгрузки> <host.log полного прогона без DLC>`.
- Расхождение карт при генерации в общей игре: файл из одной строки `Regenerate Map With Landmark...`, затем `QA_FOCUSED=1 QA_SCENARIOS=s-dev-cheats QA_TIMEOUT=300 QA_GUEST_ARGS=-rimcoopqacheatonly=<файл без пробелов в пути> bash tests/Integration/run.sh --simulation --scenarios` (все DLC). Создаются три карты. `PASS`: нет `DESYNC`. Расхождение проявлялось не каждый раз (5 прогонов из 9), поэтому повторить не меньше 6 раз. Первый разошедшийся шаг видно по строкам `QA MAPGEN` в `host.log` и `guest.log`.
- Для `s-dev-droppod`: `QA_PACKS=core QA_FOCUSED=1 QA_SCENARIOS=s-dev-droppod bash tests/Integration/run.sh --simulation --scenarios`. Радиус в команде 1 клетка, это заодно проверяет защиту от бесконечного поиска. PASS: в строке `QA SCEN] s-dev-droppod cell …` у обеих сторон `pods` больше нуля и `targeting False`, рассинхронов нет. FAIL: остался прицел, нет капсул или прогон встал (`STALL`).
- `-rimcoopplanttrace -rimcoopplantfrom=93660 -rimcoopplantto=93720` на обеих сторонах ограничивает записи `QA PLANT` заданным диапазоном тиков. Сверяйте checkpoint, пакет, карту, клетку, курсор, состояние RNG на входе и выходе, состояние клетки до проверки и растение после проверки. Для старого случая нужен сейв перед событием с тем же игровым состоянием.
- Для `s-id-deathrest` задайте `QA_PACKS=biotech QA_SCENARIOS=s-id-deathrest` в той же команде. Однократно выполняется первый шаг старого прогона `sweep:biotech:items:0`: создать колониста и подать ему Deathrest Capacity Serum. Отказ от применения допустим. За 600 тиков последовательность `QA THINGID` из диапазона, начинающегося со счётчика фикстуры, должна совпасть по checkpoint, тику, ID и признаку общей симуляции. Стек нужен для расследования несовпадения, поскольку JIT может встраивать разные вызовы у хоста и гостя. `QA ID FIXTURE` содержит счётчик до и после команды.
- `-rimcoopthingids=152960:153000` на обеих сторонах пишет `QA THINGID` с тиком, checkpoint, пакетом, выданным ID, признаком общей симуляции и стеком вызова. Максимум 256 последовательных ID. При повторе на другой фикстуре подставьте диапазон её счетчика. В этих двух режимах включайте только нужную пробу через `QA_HOST_ARGS` и `QA_GUEST_ARGS`.

### Сценарии игровых действий

| Область | Имена для `QA_ONLY` |
| --- | --- |
| Заключённые, животные, рассказчик и режим разработчика | `f-prisoner-mode`, `f-animal-training`, `f-animal-master`, `f-storyteller`, `f-devmode-off` |
| Идеология и ритуалы | `f-ideo-role`, `f-ritual-start`, `f-dryad-caste`, `f-ideo-reform`, `f-psychic-ritual` |
| Развитие, гены, королевские возможности | `f-growth-moment`, `f-gene-assembler`, `f-royal-permit` |
| Медицина и задания | `f-surgery`, `f-bill-on-pawn`, `f-bill-reorder`, `f-bill-paste` |
| Карта и инвентарь | `f-gizmo-selection`, `f-gear-drop`, `f-gear-eat`, `f-fire-at-ground`, `f-storage-group`, `f-mod-filter`, `f-place-designator` |
| Мир, транспорт и караваны | `f-world-target-menu`, `f-caravan-policy`, `f-world-menu`, `f-arrival-action`, `f-shuttle-launch`, `f-caravan-camp` |

Дополнительно `QaFeatures` определяет сценарии ниже. Для обязательной оценки отдельного действия
укажите его явно в `QA_ONLY`. Список обязательных проверок по умолчанию в раннере уже списка сценариев в коде.

| Область | Дополнительные имена |
| --- | --- |
| События, социальные действия и торговля | `f-irbm-assembly`, `f-chat`, `f-trade`, `f-ping`, `f-reward-prefs`, `f-host-only-window` |
| Цвет, стиль и внешний вид | `f-eyedropper`, `f-light-color`, `f-area-color`, `f-styling`, `f-mech-color`, `f-building-style` |
| Allow Tool | `f-at-drag`, `f-at-context`, `f-at-allowall`, `f-at-stripmine`, `f-at-hunt`. Требуется активный мод и его зависимости. |
| Моды Андромеды (RimCoop Connector) | `f-andromeda-bill-paste`, `f-andromeda-bill-new` (Nice Bill Tab), `f-andromeda-health` (Nice Health Tab), `f-andromeda-help-me-build` (Help me build). Гость вызывает те же методы, что кнопки модов; PASS: результат есть у гостя и состояние совпадает у хоста. Команда: `QA_PACKS=core QA_TRACE=off QA_ONLY=f-andromeda-bill-paste,f-andromeda-bill-new,f-andromeda-health,f-andromeda-help-me-build QA_MODS="brrainz.harmony andromeda.milkyway Andromeda.NiceHealthTab Andromeda.NiceBillTab Andromeda.HelpMeBuild Andromeda.UsefulMarks" bash tests/Integration/run.sh --features`. Моды должны стоять в мастерской. Не охвачено: отрисовка вкладки заказов (правки полей, перетаскивание), порядок операций Nice Health Tab, меню разработчика, Useful Marks. |

`f-vaccines-history` проверяет чтение карточки эпидемиологии гостем. Нужны Harmony,
RimCoop Connector, Medical Expansion — Vaccines и сейв тестовой колонии с этим модом,
где у первой по `defName` кампании ещё нет истории. Один и тот же сейв используется до и после исправления.

```bash
QA_PACKS=core QA_TRACE=off QA_ONLY=f-vaccines-history \
  QA_MODS=onofre150.me.vaccines QA_SAVE=/абсолютный/путь/к/fixture.rws \
  bash tests/Integration/run.sh --features
```

Проба вызывает настоящий метод карточки до чтения истории, пропуская графические команды.
Ожидаются `f-vaccines-history PASS` в журнале гостя и `saved history=False` в строках
`QA FSTATE` обоих игроков. Создание записи при чтении выдаёт FAIL и разные значения
у хоста и гостя. Отрисовка виджетов и установка русского перевода в эту пробу не входят.

### Встроенные проверки и диагностика

Проверка `desync class: a local notification does not block a policy repair` запускается командой
`dotnet run -c Release --project tests/RimCoop.Checks`. Она использует два текстовых снимка с разными
настройками политики одежды и одним дополнительным локальным уведомлением. Тест проходит, если
доступно тихое исправление настроек, а при добавлении разницы в счётчике заданий оно блокируется.

| Где | Назначение и запуск |
| --- | --- |
| `Session/QaLockstepSmoke`, `Session/QaSetupMirror`, `Scenarios/LockstepCommandProbe` | Запуск хоста и гостя, шаги настройки и основной сценарий. Управляются обычными режимами раннера. `-rimcoopsaveprobe` на QA-хосте включает отдельный снимок сохранения. |
| `Session/GameSmoke`, `Session/ClientSmoke`, `Fixtures/*` | Прежний smoke с обменом файлами: приказы, ближний и дальний бой, работа, зоны, назначения, исследования и сохранение. В QA-сборке хост запускает игру с `-quicktest -rimcoopqa -rimcoopqacase=/абсолютный/путь/case`, гость использует `-rimcoopqaclient` и тот же `-rimcoopqacase`. Используйте два чистых тестовых профиля, новую папку обмена и порт 30513. `GameSmoke` поддерживает одиночный запуск `-quicktest -rimcoopqa` со своим тестовым соединением. |
| `Scenarios/Points12Smoke` | Добыча, области, расписание, исследования, готовка и сохранение заданий и счетов. Два тестовых профиля используют новый общий `-rimcoopqacase=…` и порт 30514. Хост получает `-quicktest -rimcoopqapoints12`, гость получает `-rimcoopqapoints12client`. Ожидаются совпадение сохранённых настроек и итоговые строки `RimCoop POINTS12` с PASS. |
| `Scenarios/DevCheck`, `UI/PreviewCheck` | `-rimcoopqadevcheck` запускает отдельную проверку инструментов разработчика. `-rimcoopqadeveveryone` на хосте и `-rimcoopqadevexpect` на госте проверяют гостевые права. `-quicktest -rimcoopqapreviewcheck` в QA-сборке сверяет предпросмотр с настоящей картой на тайлах рядом с колонией (до пяти). PASS: в журнале `[RimCoop QA PREVIEW DONE] PASS`; для каждого тайла состояние игры не изменилось, скалы совпали не меньше чем на 97 %, почва на 90 %, вид камня на 99 %, руда на 95 %. Строка `hidden:` показывает, сколько саркофагов попало в ожидаемое место древней опасности и сколько ульев стоит в отмеченных пещерах; на итог она не влияет, места примерные. Места загрязнения не сверяются: они примерные. |
| `UI/UiTour`, `UI/QaUiMonkey`, `Session/QaNoLinks` | Тур окон, обход действий и блокировка внешних ссылок при QA. Используются `--ui` и `--monkey`. |
| `Scenarios/QaScenarios`, `QaFeatures`, `QaGravship`, `QaDialogs` | Сценарии симуляции, действия, полёт и диалоги. Встроены в соответствующие режимы раннера. |
| `Diagnostics/JobTrace`, `PathTrace`, `PlantTrace`, `MoodTrace`, `RandCallTrace` | `QA_TRACE=full` для подробных трасс или отдельные флаги `-rimcoopjobtrace`, `-rimcooppathtrace`, `-rimcoopplanttrace`, `-rimcoopmoodtrace`, `-rimcooprandsitesfull` для выбранной подсистемы. |
| `Diagnostics/FilthTrace`, `PawnGenTrace`, `ModScanReport` | Отдельные флаги `-rimcoopfilthtrace`, `-rimcooppawngentrace`, `-rimcoopqamodscan` для загрязнений, генерации пешек и отчёта сканера модов. |
| `Diagnostics/UiWriteProbe`, `UiWriteTargets`, `UiLeakProbe`, `MapGenTrace`, `PathGridGuard`, `QaPatchCoverage`, `QaPageTrace`, `QaTendProbe` | Служебные пробы записей интерфейса, генерации карты, сетки путей, покрытия патчей, навигации и лечения. Условия срабатывания определены в исходниках. `QA_UIWRITES=1` включает подробную трассу записей интерфейса. |
| Потеря пакета и принудительная сверка | QA-гость с `-rimcoopdropstep` пропускает один пакет с тиками. `-rimcoopforcedesync` подменяет один дайджест. Эти флаги передаются через `QA_GUEST_ARGS` по одному. Ожидаемые свидетельства восстановления описаны в [протоколе расследования](../docs/DESYNC-ANALYSIS.md). `QA_EXPECT_LOCKSTEP_FAULT=digest tests/Integration/run.sh --simulation` добавляет `-rimcoopforcedesync` гостю: PASS, когда хост записал `Resync scheduled: State mismatch at tick`, оба файла `Last desync` созданы, а хост сравнил трассу гостя и вывел строку `First command with different RNG use` (раньше скорер ждал остановки хоста, а рассинхрон теперь лечится ресинком). В режиме `QA_EXPECT_LOCKSTEP_FAULT=repair QA_INJECT=pawn` PASS тоже требует этой строки. `QA_EXPECT_LOCKSTEP_FAULT=gap tests/Integration/run.sh` сам добавляет `-rimcoopdropstep`: PASS, когда гость сообщил `Step gap`, хост записал `Resync scheduled: Step gap` и гость после этого снова дошёл до `Lockstep client ready`. |
| Тихое исправление рассинхрона | `QA_EXPECT_LOCKSTEP_FAULT=repair QA_INJECT=research tests/Integration/run.sh`: QA-гость с `-rimcoopinject=<часть>` на тике от 600 один раз по-настоящему меняет своё состояние. Части: `research`, `filth` (нужна карта с колонистом), `settings` (первый склад, а без складов пищевая политика), `area`, `pawn`. PASS: в `host.log` есть `Silent repair confirmed` и нет `Resync scheduled`; для `pawn` наоборот: `Resync scheduled: State mismatch`. Свидетельства: `guest.log` (`injected a desync`, `Applied a silent repair`), `Desync stats.tsv` в логах хоста. |

### Проверки инструментов разработчика

Отдельный `DevCheck` ожидает активную тестовую колонию и флаг `-rimcoopqadevcheck`. Сравнивайте итоги только для той роли и уровня доступа, с которыми выполнен сценарий. Именованные проверки из исходника:

После проверок `DevCheck` открывает окно и снимает каждую страницу в `<профиль>/dev-screenshots/` (файлы по именам страниц). Запуск изолированной копии: `-savedatafolder=<профиль> -logFile <журнал> -quicktest -rimcoopqadevcheck`, журнал берётся из stdout. Строки `QA CHEATNAME` в журнале называют действия игры без русского названия. На 2026-12-09 `area-limit` и `journal-area` дают FAIL: они ждут предел области, убранный в 0.30.0.

`god-on`, `god-build`, `repair`, `god-off`, `last-tab`, `spawn-thing`, `spawn-limit`, `spawn-pawn`, `kill`, `resurrect`, `wound`, `tend`, `heal`, `disease`, `needs`, `ignite`, `grow`, `area-grow`, `area-limit`, `journal-area`, `weather`, `extinguish`, `teleport`, `destroy`, `research`, `research-specific`, `incident`.

## Что покрыто и что нет

Покрыто автоматическими проверками:

- **Без игры:** `RimCoop.Checks` (протокол, кодеки, отпечатки сборок, общая математика, ресурсы и переводы) и `RimCoop.LockstepTests` (порядок пакетов, пауза, подтверждения, checkpoint).
- **Сессия двух клиентов:** приказы на паузе и без, групповые приказы, постройка, зоны, исследования, политики, хранилище, переименование, диалоги и названия, квест, способность, караван, кровать, автосейв хоста, переподключение гостя, остановка сессии.
- **Игровые действия:** сценарии `f-…` из таблиц выше (заключённые, животные, идеология, гены, медицина, счета, инвентарь, мир и караваны, торговля, стиль и цвета).
- **Симуляция:** сценарии `s-…` (пожар, взрыв, молния, кровь, рейд, болезнь, посевы, охота, обрушение крыши, перенос вещей и другие) и обход определений по DLC.
- **Отдельно:** гравикорабль (`--gravship`), создание колонии (`--setup`), долгий прогон (`--soak`), обход окон и кнопок (`--ui`, `--monkey`).

Не покрыто:

- Windows и Linux/Steam Deck, игра по сети между разными машинами: раннер запускает два клиента на одном Mac.
- RimWorld 1.6 с версии 0.37.0 не поддерживается.
- Наведение друг друга (контуры построек, зон и приказов), общая музыка.
- Не все патчи мода исполняются за прогон: строка `PATCHCOV` в логе хоста показывает, сколько вызывалось (в полных прогонах около трети).
- `--monkey` и всё, что требует перерисовки, нужно запускать с видимым окном гостя.
- `f-shuttle-launch` проходит нестабильно, причина не найдена.

## Оценка результата

| Оценка | Что записать |
| --- | --- |
| **PASS** | Ожидаемое действие произошло, проверены оба клиента и все заявленные условия выполнены. Для сценария с намеренной поломкой укажите ожидаемую ошибку и подтверждение восстановления. |
| **FAIL** | Есть конкретное нарушенное условие, различие состояния, неожиданное исключение или нарушение порядка. Приложите первую различающуюся операцию, а при её отсутствии первый отличающийся дайджест. |
| **TIMEOUT** | Сценарий не завершился в заданный срок. Запишите последний этап, последний общий тик и место остановки. |
| **BLOCKED** | Не хватает нужной сборки, DLC, мода, платформы или тестовых данных. |
| **SKIP / NOT RUN** | Проверка пропущена по указанной причине либо не запускалась. Строка раннера с `PASS skipped` не подтверждает покрытие самой механики. |

Для каждого прогона укажите версии игры, RimCoop, протокола и модов, платформы клиентов, режим, исходный сейв и seed, ожидаемый результат и фактические свидетельства. В `QA/results/runs/<запуск>` лежат вердикт, журналы и собственные профили. Для тиков указывайте шаг сверки, первый и последний совпавшие тики и разрывы наблюдения. При периодической сверке интервал между совпавшими контрольными точками не доказывает совпадение каждого промежуточного тика.

## Мини-тесты запрета предметов, связи складов и номеров вещей

```bash
QA_MODS="brrainz.harmony …" QA_ONLY=f-gizmo-selection,f-forbid-button,f-forbid-group,f-storage-link \
  bash tests/Integration/run.sh --features
```

- `f-forbid-button`, `f-forbid-group` — гость нажимает кнопку запрета у одной вещи и у двух выделенных; PASS: запрет виден у гостя и так же описан хостом.
- `f-storage-link` — гость выделяет две полки и нажимает «Связать настройки»; PASS: `linked:2` у обоих.
- Запускайте вместе с `f-gizmo-selection` (он идёт первым): без него первая проверка может не дождаться подготовки и упасть с `setup did not run`.
- Номера вещей: хост и гость должны давать одинаковые `itemA=… Thing=…` в строках `QA FSTATE] setup:forbid`. Если расходятся, повторите с `QA_HOST_ARGS="-rimcoopqathingids" QA_GUEST_ARGS="-rimcoopqathingids"`: строки `[RimCoop QA THINGID]` покажут стеки, которые создают вещи вне общей симуляции.

## Как добавить тест

1. Выберите проект по уровню проверки. Игровые проверки размещайте в подходящей папке `Integration/`.
2. Задайте воспроизводимую исходную ситуацию, одно проверяемое условие или связанный набор условий и наблюдаемый критерий завершения. Для исправления ошибки опишите, как тест обнаруживает её на исходной сборке.
3. Для интеграционного сценария добавьте стабильное имя в код сценария и ожидаемые проверки раннера, если он управляет запуском. Проверьте, как обрабатываются отсутствующие зависимости, тайм-аут и пропуск проверки.
4. В том же изменении обновите эту инструкцию. Укажите назначение, точную команду и аргументы, зависимости, fixture, критерий PASS/FAIL и признаки в журналах. Для нового теста Core внесите его точное имя в каталог ниже.

## Полный список RimCoop.Checks

- `RimCoop Connector has RimCoop's version and its texts in both languages` — читает `Mod/About` и `RimCoopConnector/Mod/About`; FAIL, если версии разные или тексты коннектора есть не на обоих языках
- `Linux battery is read from sysfs and device batteries are skipped`
- `battery state is read from pmset, Windows and sysfs`
- `mod search: fields, typos, layout, initials, exclusions`
- `mod list history: undo, redo and unsaved changes`
- `a last message is written before the connection closes` — PASS: причина отключения целиком записана до закрытия, позднее сообщение не уходит
- `chat, pings and presence need no host permission` — PASS: чат, пинги и отметки окон разрешены без прав, другие диалоги нет
- `settings files with keys are not handed out` — PASS: XML с непустым ключом или вебхуком распознаётся, обычные настройки нет
- `a small frame cannot unpack without limit` — PASS: слишком большой распакованный список модов отклоняется
- `a report line loses addresses and ids` — PASS: имя хоста, IPv4, IPv6 и номер Steam заменены, время и `::` в коде не тронуты
- `older colony copies are moved aside, not deleted` — PASS: во временной папке остаются пять копий колонии, старые в `RimCoopBackups`, чужие файлы на месте
- `snapshot roundtrip with Unicode and identities`
- `pawn digest is order-independent and detects gameplay state changes`
- `diagnostic journal bounds work per tick and preserves chronological order`
- `snapshot carries and validates pawn digest`
- `lobby setup UI and world mirror state roundtrip`
- `native game checkpoint transfers in bounded ordered chunks`
- `native game checkpoint rejects reordered chunks`
- `native game checkpoint rejects checksum mismatch`
- `fragmented TCP reads`
- `oversized frame rejected before allocation`
- `negative frame length rejected`
- `truncated frame rejected`
- `unknown message rejected`
- `wrong protocol rejected`
- `wrong token rejected`
- `different build rejected`
- `a mods refusal carries the guest's mod list`
- `trailing command payload rejected`
- `duplicate pawn IDs rejected`
- `NaN health rejected`
- `loopback handshake, snapshot, command, reconnect`
- `a mods refusal brings the host's settings, one frame per mod`
- `admission rule: known players, right code, no code, wrong code`
- `hello carries the player's key and name; an older hello reads without them`
- `host decides at the door: waiting, let in, known without code, refused`
- `a listener without TCP opens no port`
- `network duplicate sequence disconnects sender`
- `host denies control without permission`
- `host rejects invalid speed`
- `host executes permitted pause`
- `map terrain, fog, roof and rotated footprint roundtrip`
- `partial transfer never replaces visible map`
- `missing tile chunk prevents commit`
- `duplicate tile chunk rejected`
- `stale map revision rejected`
- `wrong revision chunk rejected`
- `entity removal and map switch replace prior state`
- `duplicate entity identities rejected`
- `entity outside map rejected`
- `terrain palette overflow rejected`
- `invalid chunk alignment rejected`
- `receiver reset permits reconnect from revision 1`
- `maximum map fits individual bounded frames`
- `multi-batch entity snapshot`
- `map snapshot over real TCP with backpressure`
- `intent and result roundtrip`
- `same command retry executes once`
- `command ID cannot be reused for another destination`
- `denied command stays denied on retry after permission changes`
- `expired connection scope never executes`
- `evicted ID never executes twice`
- `out of order command rejected`
- `new command ID executes after a denial`
- `separate connections have independent command IDs`
- `execution rejection is returned and cached`
- `unknown order and invalid ID rejected by decoder`
- `control permissions and draft state snapshot roundtrip`
- `dense colony supports more than previous 32768 entity limit`
- `delta atomically updates terrain flags and entities`
- `delta tombstone removes entity`
- `unchanged map delta contains only begin and end`
- `palette or topology change requires full snapshot`
- `baseline mismatch triggers explicit recovery`
- `duplicate delta chunk rejected without publishing`
- `missing delta chunk prevents commit`
- `unknown tombstone rejected`
- `stale or wrong delta revision rejected`
- `publisher sends delta only after exact ACK`
- `publisher recovery forces full snapshot`
- `recovery replaces invalid high local revision`
- `map switch uses full snapshot after acknowledged baseline`
- `one-object delta greatly reduces payload`
- `ACK pipeline over TCP applies delta and confirms baseline`
- `building catalogue roundtrip with material costs`
- `duplicate building defs rejected`
- `duplicate building materials rejected`
- `build command definition and material roundtrip`
- `retry cannot change building material`
- `building permission is separate from command acceptance`
- `combat target and style roundtrip`
- `retry cannot change attack target`
- `relation and downed state roundtrip`
- `invalid faction relation rejected`
- `corpse identity survives full and delta transfer`
- `invalid corpse self identity rejected`
- `entity faction change is replicated in delta`
- `invalid entity relation rejected`
- `colony task and target roundtrip`
- `task marks survive full and delta transfer`
- `mining cell marker survives delta without revealing terrain`
- `unknown work flag rejected`
- `pawn hunting mark roundtrip`
- `task retry cannot change work type`
- `outdated rendered map is preserved in command envelope`
- `busy consumer resumes bounded incoming queue without disconnect`
- `zone intent rectangle and target roundtrip`
- `stockpile metadata and membership full roundtrip`
- `growing toggles and crop roundtrip`
- `zone settings delta preserves old map until commit`
- `zone creation and deletion through deltas`
- `zone expansion updates membership delta`
- `missing full zone frame rejected`
- `missing delta zone frame retains previous revision`
- `duplicate zone frame rejected`
- `unknown zone membership rejected`
- `invalid zone priority and duplicate filter rejected`
- `zone rectangle retry cannot change corner`
- `zone catalogue roundtrip`
- `world busy/resume envelope roundtrip`
- `invalid world scope rejected`
- `result scope identifies retired command channel`
- `retired ACK cannot establish old world baseline`
- `retired ACK must match known map and revision`
- `rotated scope denies old ID and allows fresh order`
- `world reset abandons partial map and allows reused entity ID`
- `work priority and schedule state roundtrip`
- `disabled work remains disabled after roundtrip`
- `disabled work with active priority rejected`
- `out of range priority rejected`
- `unknown timetable assignment rejected`
- `incomplete timetable rejected`
- `duplicate worker identity rejected`
- `duplicate work definition rejected`
- `work column length mismatch rejected`
- `work state scope and map required`
- `work and schedule intent roundtrip`
- `schedule retry cannot change assigned hour`
- `work mode is permission guarded and deduplicated`
- `null native assignment label is rejected cleanly`
- `work decoder bounds worker count before allocation`
- `research catalogue and fractional progress roundtrip`
- `unknown current research rejected`
- `duplicate research definitions rejected`
- `research nonfinite progress rejected`
- `research invalid cost rejected`
- `finished research cannot remain active`
- `finished research cannot be available`
- `research count bounded before decoding`
- `research trailing bytes rejected`
- `research state requires valid scope`
- `research intent roundtrip and conflicting retry`
- `research permission rejection is cached`
- `production queue and native bill identity roundtrip`
- `production queue order preserved`
- `duplicate native bill identity rejected across tables`
- `duplicate table identity rejected`
- `duplicate recipe rejected`
- `production scopes cannot be empty`
- `production map cannot be empty`
- `production mode bounds rejected`
- `production store bounds rejected`
- `negative native repeat count rejected`
- `production invalid skill ranges rejected`
- `nonfinite ingredient search radius rejected`
- `native bill limit enforced`
- `production table count bounded before allocation`
- `production trailing bytes rejected`
- `production bill survives unavailable recipe catalogue`
- `production Unicode table labels preserved`
- `bill identity and table target in intent roundtrip`
- `bill retry cannot select a different native bill`
- `bill permission denial cannot execute on retry`
- `storage quality and hit points survive full snapshot`
- `storage filter ranges update atomically through delta`
- `reversed storage quality rejected`
- `unknown storage quality rejected`
- `reversed storage hit points rejected`
- `nonfinite storage hit points rejected`
- `storage hit points outside normalized range rejected`
- `storage range intent carries both endpoints`
- `bill ingredient filter roundtrip`
- `unknown bill ingredient selection rejected`
- `duplicate bill ingredient definition rejected`
- `duplicate allowed bill ingredient rejected`
- `content fingerprints preserve active load order`
- `content fingerprint changes for mod XML`
- `content fingerprint changes for mod DLL`
- `content fingerprint changes for game assembly`
- `content fingerprint includes saved mod settings`
- `content fingerprint excludes RimCoop's own settings (player name, last address)`
- `content fingerprint excludes ModsConfig (version and DLC list per computer)`
- `content fingerprint excludes Finder and Explorer files`
- `a mod installed twice (id_steam) matches the same mod with the plain id`
- `official content identified by id only`
- `explicit settings list ignores other files and folder names`
- `game version text replaces the assembly digest`
- `content fingerprint excludes personal preferences`
- `content fingerprint excludes mod documentation`
- `content fingerprint independent of installation path`
- `content fingerprint detects added definition files`
- `player list carries the host's cheat access for guests`
- `cursor frames round-trip and reject broken numbers`
- `cursor frames carry the world map and the selection`
- `desync report carries a packed breakdown and stays readable without one`
- `desync breakdown names only the differing entries`
- `desync cause names the first object event that happened on one side only`
- `xml line endings and byte-order mark do not change the fingerprint`
- `report names each file of a small mod`
- `content fingerprint rejects missing content pack`
- `forced native pause is distinct from requested speed`
- `pause reason length bounded`
- `allowed area bitset and assignment roundtrip`
- `home area is explicitly read only`
- `unrestricted pawn assignment survives roundtrip`
- `temporarily ignored area remains assigned`
- `unknown assigned area rejected`
- `duplicate allowed area identity rejected`
- `duplicate area pawn identity rejected`
- `area cell payload length checked`
- `area padding bits cannot contain phantom cells`
- `area dimensions bounded before allocation`
- `area scope required`
- `allowed area maximum map fits network budget`
- `area truncated bitset rejected`
- `area trailing bytes rejected`
- `area rectangle endpoints preserved in command`
- `area retry cannot replace its target`
- `area assignment needs pawn permission`
- `area painting needs colony permission`
- `time permissions cannot edit colony or pawns`
- `unknown future command is denied by default`
- `pawn policy state roundtrip preserves all settings`
- `unavailable policy tracker encoded explicitly`
- `unknown assigned policy rejected`
- `food cannot reference an apparel policy`
- `drug cannot reference a food policy`
- `duplicate opaque policy key rejected`
- `unknown policy kind rejected`
- `invalid medical care category rejected`
- `invalid hostility response rejected`
- `duplicate pawn policy row rejected`
- `pawn policy catalogue bounded before allocation`
- `pawn policy scope is required`
- `pawn policy trailing bytes rejected`
- `policy assignment intent preserves opaque identity`
- `pawn policies require pawn permission`
- `opaque identity is stable for live object`
- `opaque identity does not alias equal native values`
- `deleted policy key cannot resolve recreated policy`
- `world reset retires all opaque policy references`
- `catalogue refresh preserves only live reference keys`
- `forced apparel count preserved in policy snapshot`
- `forced apparel count bounds rejected`
- `release forced apparel uses pawn permission`
- `research categories can have simultaneous active projects`
- `same research category cannot have two active projects`
- `completed project cannot remain active in any category`
- `bill advanced options survive full snapshot`
- `bill cannot refer to deleted storage token`
- `bill storage and counting groups preserved independently`
- `recipe style variants retain distinct keys`
- `bill invalid advanced ranges rejected`
- `bill invalid worker group rejected`
- `duplicate special ingredient filters rejected`
- `command option participates in retry identity`
- `transport RTT works while neither game polls frames`
- `burst of 600 commands does not disconnect the sender`
- `grouped designation targets fit one command envelope`
- `mod compatibility list parses entries, notes and paragraphs`
- `mod compatibility lookup ignores case, duplicate suffixes and falls back to the Workshop id`
- `mod compatibility list rejects unknown status, automatic status, duplicates and wrong root`
- `only translation packages get automatic OK`
- `mod compatibility verdict: official, listed, no code, scanned`
- `mod lists roundtrip and their differences are named`
- `refusals name their reason and carry the host's mod list`
- `lobby busy state and overlay fields roundtrip and are bounded`
- `lobby setup state and setup pieces roundtrip and are bounded`
- `lobby screen frames, acknowledgements and pointers roundtrip and are bounded`
- `mod scan finds player-local state and knows interface code by name`
- `mod scan flags randomness outside Rand, wall-clock time and threads only`
- `shipped mod compatibility list is valid and has Russian and English notes for every mod`
- `minimap view stays on the map and maps points both ways`
- `mod compatibility texts exist in both languages`
- `settings values without a file of their own change the compatibility fingerprint, independent of order`
- `a connection by address is encrypted and an altered record ends it`
- `a host of this version answers an unencrypted older guest with its version`

## Полный список RimCoop.LockstepTests

- `step batch round-trips header and command order`
- `step batch rejects invalid tick counts`
- `step batch rejects trailing payload`
- `ready, rand, desync and lock messages round-trip`
- `desync rejects an invalid digest`
- `resync request round-trips and validates`
- `host advances its tick when issuing a batch`
- `host refuses to issue while paused`
- `host applies backpressure for a slow peer`
- `host ignores stale and future acknowledgements`
- `client accepts sequential batches`
- `client rejects a batch that skips ticks`
- `paused batches cannot be replayed or skipped at the same tick`
- `digest schedule fires every interval`
- `filth snapshot round-trips`
- `pather snapshot round-trips`
- `zero-tick command batch round-trips and keeps the clock`
- `host issues paused commands even with a full window`
- `routing queues, answers or rejects each command kind`
- `command retries return the final execution outcome`
- `target list round-trips cells and things`
- `target list rejects malformed input`
- `stable object keys match across instances and keep the wire format`
- `idle peer keeps the connection alive from its writer thread`
- `guests can never send the host-only save sync`
- `checkpoints travel compressed and survive the round trip`
- `checkpoint revisions advance within one connection and reset on reconnect`
- `a guest queue that stays slows the host, a draining one does not` — непроигранные тики гостя, не убывающие дольше 0,4 с, снижают скорость хоста, убывающие — нет. PASS без игры, `dotnet run -c Release --project tests/RimCoop.LockstepTests`.
- `a lag that stops growing still slows the host` — отставание, которое держится без роста, снижает скорость; кратчайший замер пинга не заменяется замерами из очереди и со временем устаревает. PASS без игры, та же команда.
- `a guest behind on x3 spends more of the frame and catches up` — бюджет кадра гостя растёт с отставанием и ограничен; модель (тик 1,75 мс, остальной кадр 10 мс, 360 тиков в секунду, без игры): PASS, когда с постоянными 8 мс очередь растёт больше 5 с, а с переменным бюджетом держится меньше 0,5 с. Команда `dotnet run -c Release --project tests/RimCoop.LockstepTests`.
- `cursor frames carry the building being placed and reject a broken one` — передача выбранной постройки, материала, поворота и протягиваемых клеток; ограничение числа клеток, прямоугольник зоны двумя углами и отказ на неверный поворот или неполный прямоугольник. Отрисовку в игре не проверяет.
- `cursor frames carry the host's music` — передача композиции хоста и места в ней, отказ на неверное время. Воспроизведение звука не проверяет.
- `shared math agrees with the system math, is exact on whole powers and gives the recorded bits` — сравнивает `DeterministicMath` с системной математикой (допуск 1e-11), проверяет особые значения и точные степени и сверяет отпечаток результатов с записанным на Mac ARM (`SharedMathFingerprint`). На Windows тот же запуск должен дать тот же отпечаток; там пока не запускался.

## Расчёты на разных архитектурах

Гость парной симуляции под Rosetta (`QA_GUEST_ARCH=x86_64`), хост обычный:

```bash
QA_GUEST_ARCH=x86_64 bash tests/Integration/run.sh --simulation
```

Нужна Rosetta. PASS: контрольные суммы совпадают, а в строках `[RimCoop] Shared math:` логов хоста и гостя совпадают `shared` и все векторные значения, включая `matrix`. `system` может различаться. FAIL: расхождение сумм или этих значений, либо `failed` больше 0. Windows этим не проверяется: сравните ту же строку в логах обоих игроков.

Команда с `--simulation` и `QA_GUEST_ARCH` целиком пока не проходила: проверка 9 декабря делалась отдельным стендом `QA/results/isolated/desync-hunt.BUDnaT/hunt.py`.

## Статический поиск источников рассинхронов

Анализатор `~/Projects/RimCoop/QA/tools/audit` (вне репозитория, нужен локальный `Mono.Cecil.dll`, игры не запускает). Режимы: `caches` — значения с привязкой к тику, читаемые и интерфейсом, и симуляцией; `uses` — чтения заданных членов из тиков; `body`, `sig` — тело и сигнатуры методов.

```bash
cd ~/Projects/RimCoop/QA/tools/audit && dotnet build -c Release && dotnet bin/Release/net9.0/audit.dll caches ~/Projects/RimCoop/QA/games/RimWorld17/RimWorld.app/Contents/MacOS/Assembly-CSharp.dll ~/Projects/RimCoop/Моды/RimCoop/src/RimCoop.Mod
```

PASS/FAIL нет: вывод — список кандидатов (`NEW` — тип не упомянут в исходниках мода), каждый разбирается вручную.

## Проба переноса постройки (`-rimcoopqamoveprobe`)

Только QA-сборка, обе копии с этим флагом (`tests/Integration/Session/QaMovePreview.cs`). Гость берёт переносимую постройку инструментом переноса и водит «мышью» по клеткам рядом, обе стороны пишут в журнал `QA MOVE`, что отправлено и получено; хост наводит камеру и просит игру сделать снимок (в 1.7 на Mac файл не появляется). Прогон 2026-12-09: хост получает постройку, материал и новую клетку на каждом шаге; саму картинку призрака проба не проверяет.
