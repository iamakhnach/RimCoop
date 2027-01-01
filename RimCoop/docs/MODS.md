# Совместимость модов с RimCoop

Список составлен по встроенному в мод файлу совместимости [`RimCoopConnector/Mod/Compat/ModCompat.xml`](../../RimCoopConnector/Mod/Compat/ModCompat.xml).
Поддержка сторонних модов и эти отметки — в отдельном моде **RimCoop Connector**: без него всё ниже не действует.
Это те же отметки, что видны в окне модов игры в конце строки каждого мода.

**Как проверялось.** Статусы поставлены по разбору кода каждого мода под RimWorld 1.6: общая проверка
30 октября 2026 (RimCoop 0.18), отдельные моды пересмотрены в 0.24 (инструмент `tools/modinspect`). В 0.24 появился
кооп-прогон QA с модами (`QA_MODS` в `tests/Integration/run.sh`): хост и гость на одном компьютере проходят общий сценарий
(приказы, стройка, зоны, политики, диалоги, сохранение, переподключение) со сверкой состояния игры. Пометка
«кооп-прогон» ниже значит: мод загружается, патчи RimCoop встают, общий сценарий идёт без рассинхрона — но
собственные кнопки мода в нём не нажимаются. «Работает» значит «по коду не найдено ничего, что ломает
синхронизацию», а не «проверено в долгой партии».

**Общее правило для всех модов:** у всех игроков одинаковые моды, в том же порядке и с теми же настройками.
Это проверяется при подключении: если что-то отличается, гость увидит, что именно.

## Работают как есть

| Мод | Steam ID | Замечание |
|---|---|---|
| Harmony | 2009463077 | Библиотека, нужна и самому RimCoop |
| HugsLib | 818773962 | Библиотека |
| Allow Tool | 761421485 | Поддержан полностью: все инструменты и кнопки синхронизированы |
| Smart Speed | 1504723424 | Скорость задаёт хост, гости тоже могут ускорять (до 60×) |
| RimHUD | 1508850027 | Интерфейс; настройки мода должны совпадать |
| Camera+ | 867467808 | Интерфейс; настройки мода должны совпадать |
| Quality Colors (Continued) | 3513846773 | Только цвета; настройки должны совпадать |
| Bionic icons | 1677616980 | Только значки |
| [FSF] Filth Vanishes With Rain And Time | 1508341791 | Только XML |
| Pawn Target Fix | 2014789938 | Настройки должны совпадать |
| Dubs Break Mod | 1722398508 | Настройки должны совпадать |
| Undraft After Tucking | 2157495459 | Маленький патч |
| Pick Up And Haul - Continued | 3526273433 | Стоит проверить в долгой игре |
| No Pseudo Translate | 2808842065 | Меняет только текст режима разработчика |
| Smarter Deconstruction and Mining | 2398365712 | Сборки мода есть только для 1.2–1.4, может не загрузиться в 1.6 |
| Smarter Construction | 2202185773 | Случайность из общего потока с 0.20, статические кэши очищаются при загрузке с 0.24; кооп-прогон |
| Smart Meditation | 2800676538 | Случайность берётся из общего потока с 0.20; кооп-прогон |
| Common Sense | 1561769193 | Случайность исправлена с 0.20, отметки «выгрузить» синхронизированы с 0.24; кооп-прогон |
| Non uno Pinata | 1778821244 | Отметки «снять» синхронизированы с 0.24; кооп-прогон |
| Inventory Management | 3690087113 | Отметки и «выбросить часть» синхронизированы с 0.24; кооп-прогон |
| Nice Inventory Tab | 3609897594 | Все действия вкладки синхронизированы с 0.24; кооп-прогон |
| RPG Style Inventory Revamped | 2478833213 | «Выбросить» и приказы идут через синхронизацию игры; кооп-прогон |
| Non uno Pinata rus | 2782016838 | Перевод; работает так же, как сам Non uno Pinata (см. ниже) |
| Adaptive Storage Framework | 3033901359 | «Выбросить» во вкладке содержимого синхронизировано с 0.24 (сам ASF тоже объявляет его через Multiplayer API); кооп-прогон |
| [sbz] Neat Storage | 3416243474 | Как Adaptive Storage Framework; кооп-прогон |
| [sbz] Gravship Storage | 3537905298 | Как Adaptive Storage Framework |
| [sbz] Fridge | 3486264784 | Как Adaptive Storage Framework; порядок товаров для торговли выровнен |

## Работают с ограничениями

Моды, поддержка которых сделана по коду и ещё не проверялась в кооп-игре, в окне модов помечены зелёной «✓?».

| Мод | Steam ID | Ограничение |
|---|---|---|
| Yet Another Research Tree (YART) | 3745434121 | Отладочные кнопки не синхронизированы; в игре не запускалось |
| Almost There! Fork | 3515165298 | В игре не запускалось |
| No Sympathy For Prisoners | 3533769253 | В игре не запускалось |
| Readable Numbers | 3762441264 | Только отображение; в игре не запускалось |
| Worksites Expanded | 3687071198 | Переговоры, орбитальные услуги и перестрелку ведёт только хост (игра стоит, после закрытия все получают его результат); постройка обороны и торговля с аванпостом синхронизированы. В игре не запускалось |
| Blood Animations | 3228047321 | Пятна от летящих брызг и обломков решает общая симуляция в момент броска, у всех игроков они одинаковы. В игре не проверялось |
| Choose Where To Land | 3537970831 | Место посадки выбирает хост, остальные видят призрак; в игре не запускалось |
| Prisoner Management Panel | 3523828989 | Окна мода у гостей только для просмотра |
| Character Editor | 1874644848 | На создании колонии правит только хост; в игре любой игрок правит черновик пешки, по «Готово» пауза и перенос отличий у всех без загрузки. В игре черновики ещё не проверялись |
| Triumphant Research | 3647618250 | Откладывание окон общее; в игре не запускалось |
| Smart Medicine - Continued | 3526251680 | Запас, лекарство на рану и операции без ограничений синхронизированы; в игре не запускалось |
| Blueprints Forked - 1.6 (1.6) | 3525001145 | Чертежи личные, размещение синхронизировано; в игре не запускалось |
| Alpha Prefabs | 3070780021 | Заказ заготовки из окна синхронизирован, цена и ограничения берутся из настроек заказавшего. В игре не запускалось |
| Universal Trade Hub (continued) | 3511009023 | Подписка и заказы синхронизированы; настройки мода должны быть одинаковы у всех. В игре не запускалось |
| The News | 3734955637 | Действия из окон и настройки подписок синхронизированы. В игре не запускалось |
| Performance Optimizer | 2664723367 | Все оптимизации работают; настройки мода должны совпадать. В игре не запускалось |
| GTG Trader Core | 3682209120 | Цена наёмников в сделке считается по самой сделке. В игре не запускалось |
| RunAndGun - Continued | 3562365100 | Проверено вдвоём только на одном Mac; кнопка мышью, бегство своих колонистов, Combat Extended и Dual Wield не проверены |

## Моды из каталога синхронизации Connector и без отдельной поддержки

Multiplayer Compatibility не нужна: списки того, что синхронизировать, перенесены в RimCoop Connector. То, что она
делала своим кодом, перенесено не было. Ни один мод этой таблицы в кооп-игре после переноса не проверялся.

| Мод | Steam ID | Замечание |
|---|---|---|
| Vanilla Expanded Framework | 2023507013 | Часть действий в каталоге Connector |
| Vanilla Races Expanded — Android, Sanguophage | 2975771801, 2963116383 | Часть действий в каталоге Connector |
| Vanilla Genetics Expanded | 2801160906 | Часть действий в каталоге Connector |
| Vanilla Events Expanded | 1938420742 | Часть действий в каталоге Connector |
| Vanilla Recycling Expanded | 3155781848 | Часть действий в каталоге Connector |
| Vanilla Fishing Expanded | 1914064942 | Часть действий в каталоге; возможен рассинхрон |
| Vanilla Ideology Expanded — Dryads, Memes and Structures | 2720631512, 2636329500 | Часть действий в каталоге Connector |
| Vanilla Plants Expanded — More Plants, Mushrooms | 2748889667, 3006389281 | Часть действий в каталоге Connector |
| Vanilla Psycasts Expanded, Hemosage | 2842502659, 2990596478 | Часть действий в каталоге Connector |
| Vanilla Persona Weapons Expanded | 2826922787 | Часть действий в каталоге Connector |
| Vanilla Animals Expanded — Endangered | 2366589898 | Часть действий в каталоге Connector |
| Vehicle Framework | 3014915404 | Поиск пути исправлен; сброс груза и улучшения со вкладок не синхронизированы |
| Simple sidearms | 927155256 | Поддерживается с 0.66: панель оружия, память, режим; в игре не запускалось |
| LightsOut | 2584269293 | Кнопка синхронизируется; очередь выключения не сохраняется; в игре не запускалось |
| QualityBuilder Unofficial 1.6 | 3512466087 | Кнопка и designator идут общей синхронизацией; в игре не запускалось |
| Romance On The Rim | 2654432921 | Начало свадьбы и ответ на дипломатический брак синхронизированы; в игре не запускалось |
| Alpha Genes | 2891845502 | Отдельной поддержки нет, возможен рассинхрон |
| Alpha Memes | 2661356814 | Отдельной поддержки нет, возможен рассинхрон |
| Humanoid Alien Races | 839005762 | Отдельной поддержки нет, возможен рассинхрон |
| Dubs Mint Menus | 1446523594 | Синхронизированы исследования и «Off» энергосети; в игре не запускалось |
| Dubs Mint Minimap | 1662119905 | Метка на карте видна всем; остальное без отдельной поддержки, возможен рассинхрон |
| Vanilla Psycasts Expanded — Puppeteer | 3033779606 | Отдельной поддержки нет, возможен рассинхрон |
| Vanilla Landmarks Expanded | 3656316229 | Отдельной поддержки нет, возможен рассинхрон |
| Vanilla Brewing Expanded | 2186560858 | Отдельной поддержки нет, возможен рассинхрон |
| Vanilla Animals Expanded — Waste Animals | 2962126499 | Отдельной поддержки нет, возможен рассинхрон |
| Fortifications - Industrial | 2561619583 | Отдельной поддержки нет, возможен рассинхрон |

## Моды Андромеды (разбор кода, RimWorld 1.7, в кооп-игре не запускались)

| Мод | Что с синхронизацией |
|---|---|
| Nice Bill Tab | Connector 0.63: правки, новые заказы, перетаскивание и вставка (вставленный заказ встаёт в конец) |
| Nice Health Tab | Connector 0.63: пауза и порядок операций; меню разработчика мода не синхронизировано |
| Help me build | Connector 0.63: кнопка отправляет общую команду |
| Useful Marks, Stack gap, Packable Containers, Nice Research Tab | объявляют синхронизацию сами (Multiplayer API) |
| Nice Inventory Tab | поддержан с 0.24, см. таблицу выше |
| Nice Plants Menu | идёт через общую синхронизацию игры |
| No more weapons bloat, Fragile Armor, Unburned | симуляция; настройки должны совпадать |
| Pawn quick info, Legendary Boss, Busywork, Ammo Readout, Milky Way | только интерфейс и отрисовка |
| Nice Facial Animation, Nice Hands Retexture, Nice Short Female Hairs | без своего кода |

## Разбор 16.12.2026: моды, которых раньше не касались

Только чтение кода (`tools/modscan` и IL), в игре ничего не запускалось; кооп-прогон и проверка настроек на двух профилях
(пункты 5 и 6 проверки мода) не проходились. «1.6» — сборки под 1.7 у мода нет.

### Выключить: будут расхождения

| Мод | Steam ID | Что именно |
|---|---|---|
| Combat Extended (1.6) | 2890901044 | Лазерный луч появляется только у того, чья камера видит стрелка (номера вещей расходятся); ответный артобстрел по карте мира берёт открытую игроком карту для налёта. Синхронизация из папки Multiplayer не загружается: она включается только вместе с модом Multiplayer. |

### С ограничениями

| Мод | Steam ID | Что именно |
|---|---|---|
| HostageTaker | 3711584147 | Переговоры, выкуп и обмен пленными идут в окнах мода: открывает и ведёт их только хост, общее время на это время стоит, после закрытия гости продолжают с игры хоста. Гость вместо окна видит сообщение. |
| Trade UI Revised | 2683622537 | Перерисовывает окно торговли; совместная торговля с ним в игре не проверялась. |
| A Brave New Frontier | 2987595541 | Выбор в окне украшений пешки отправляется всем по кнопке принятия, предпросмотр виден только выбирающему. В игре не запускалось |
| Customize Weapon | 3550585103 | Окно настройки оружия у каждого игрока своё: модули, краска, облик, имя оружия, боеприпас подствольника и шаблоны сборок передаются всем. |
| The Borg Collective | 3704848468 | Окно реконструктора и назначение в алькове пишут поля напрямую; тип тела дрона меняется при отрисовке пешки (на расчёты почти не влияет). |
| 幻想乡物流服务 | 3701968323 | Настройки мода применяются к пешкам из окна настроек — менять их только до игры. Способности и эффекты в игре не проверялись. |
| [AV] Mechanoid Skins | 3667667489 | Окна и вкладки смены облика механоидов пишут поля напрямую; лучше пользоваться хосту. |
| Memory album | 3715148609 | Снимки и альбом у каждого игрока свои; автоснимок по письму меняет масштаб камеры и записывает снимок в сохранение не одновременно. |
| Vanilla Research Panel - Queue | 3194207768 | Очередь исследований хранится в игре, правки из окна идут через общий наблюдатель окон; в игре не проверено. |

### По коду замечаний нет («✓?»)

[ARY] Automatic Stump Chopping [1.5 to 1.7], [RH2] CPERS: Arrest Here! (1.6), Achtung!, Auto-Cut Blight - 1.6 (1.6), Auto-repair On, Automatic Night Owl, Compact Work Tab (Continued), DragSelect, Easy Upgrades (Continued), Holsters, Mad Skills (1.6), Outfit Stands Plus, Snap Out! (1.6), Sun Lamp Auto-Basins (1.6), Work History (1.6), Biotech for Gravship, Food Poisoning Stack Fix (Continued), Gas Traps And Shells (1.6), Need Bar Overflow, Real Goblin Patches (1.6), Realistic Rooms Rewritten (1.6), Rim-Gnoblins (1.6), RimWeed (1.6), Superhero Genes - Base, Vanilla Outposts Expanded - Factory Add-On (1.6), Wolfein Race, [NL] Facial Animation - WIP, [Og] Immersive Filter, Architect Icons, Battery Indicator (1.6), Damage Indicators [1.7], Dev In Your Language (1.6), FSharp.Core (1.6), Graphics Settings, Health Display, Letter stack cleaner, Mod Error Checker (1.6), Muzzle Flash, Research Icons, Show Me Your Hands, Trait Rarity Colors, Yayo's Animation (Continued) (1.6), Save Our Ship - Translation & Addons (1.6).

Старый Damage Indicators (942369931) без `packageId` отметки не получил: берите Damage Indicators [1.7].

### Не разобраны до конца (отметки нет)

- **Save Our Ship 2** (1909914131): много состояния в статических полях, свои окна и миры; доказанного расхождения не найдено, но и чистым считать нельзя.
- **Melee Animation** (2944488802): считает позы в фоновых задачах внутри тика; влияет ли это на игру, не установлено.
- **InterRim Ballistic Missile** (3682304832): наведение ракет и спутников идёт своими кнопками и целеуказанием; в коопе не проверено.

Моды только с XML и текстурами отметок не получают: игра помечает их сама.

## Поддерживают Multiplayer API сами

Combat Extended сюда не входит: его сборка `MultiplayerCompat` грузится только вместе с модом Multiplayer.

Эти моды объявляют свою синхронизацию сами, RimCoop её выполняет (метка `MP` в окне модов): Fortified Features Framework, Packable Containers, Adaptive Storage
Framework. В совместной игре с RimCoop не проверялись (кроме Adaptive Storage — кооп-прогон).

## Точечные исправления RimCoop без полной проверки мода

| Мод | Steam ID | Что исправлено |
|---|---|---|
| Ariandel Library | 3665997350 | Счётчик варп-рейдов (Wolfein) выравнивается у всех при загрузке (0.24); погода, псионика, особые пешки и ситуации синхронизированы, диалоги ведёт хост (0.66, в игре не проверено) |
| Ancot Library | 2988801276 | Ползунки, турели и дроны синхронизированы; окна доставки и обмена открывает хост (0.66, в игре не проверено) |
| Medical Expansion – Vaccines | — | Проверено: статический счётчик холодильников расхождения не даёт |

## Рискованные моды из большого списка (не разобраны)

- **Save Our Ship 2** — своя логика кораблей и космоса, поддержки совместной игры нет.
- **Melee Animation** — своя система ближнего боя и анимаций, поддержки совместной игры нет.
- **Торговля**: Vanilla Trading Expanded, Universal Trade Hub, GTG Trader Core — окна торговли и рынков; изменения в
  окнах модов ловит общий наблюдатель RimCoop (в худшем случае окна у гостей только для просмотра).
- **InterRim Ballistic Missile** — ракеты и цели на карте мира.

## Лучше не ставить: будут рассинхронизации

Сейчас таких модов в списке нет.

## Нельзя ставить вместе с RimCoop

| Мод | Steam ID | Почему |
|---|---|---|
| Multiplayer | 1752864297 | Другой мод совместной игры: хост не откроется. Он не нужен, моды с поддержкой Multiplayer RimCoop синхронизирует сам. Prepatcher нужен только ему |

Дублирует функции кооператива (выключите): Map Preview, превью карты есть в самом RimCoop.

Не поддерживаются (выключите): Multiplayer Compatibility — с ним хост
не открывается; Atmosphere Overhaul — погода и воздух считаются в фоне, игры расходятся (проверено по коду); Interstellar Framework — перелёты не синхронизированы; Biomes! Core — в проверенной копии нет кода мода.

## Моды без своего кода (внесены 24.12.2026)

У этих модов нет ни одной сборки. Дефы, патчи и тексты не читались, в кооп-игре не запускались. В окне модов они помечены «✓?». Переводы в список не вносились.

| Мод | Steam ID |
|---|---|
| [GTG]Traders Accept All Junk Gear | 3729570505 |
| [NL] Facial Animation - Experimentals | 2581693737 |
| [NL] Realistic Body | 2820615654 |
| Actually Vanilla Music Expansion 2 | 3850654299 |
| Anomaly for Gravship | 3558784993 |
| Fortification - Ballistic | 3853723758 |
| Fortification Industrial - Citadel | 2887532326 |
| Fortifications - Neolithic | 2385960678 |
| Gerrymon's Cannibal Style | 3432956417 |
| Increased Max Gods in Theist Religions | 2991154934 |
| Increased Stack | 798158924 |
| Nice Facial Animation | 3302079637 |
| Nice Hands Retexture | 3302328100 |
| Nice Short Female Hairs | 3316363751 |
| No Sympathy for Prisoners | 2167490674 |
| P-Music | 725130005 |
| Realistic Rooms | 848972794 |
| Simple Cape and Hood Retexture | 3543386604 |
| Smeshariki Music | 3368068528 |
| Smeshariki Music Anomaly | 3368078883 |
| Smeshariki Music Odyssey | 3525599856 |
| Superhero Genes - Hero Organization | 3321596781 |
| Superhero Genes - Villains and Stereotypes | 3088653906 |
| Tech Tattoos | 2789726696 |
| Tilled Soil | 725747149 |
| Vanilla Animals Expanded | 2871933948 |
| Vanilla Apparel Expanded | 1814987817 |
| Vanilla Armour Expanded | 1814988282 |
| Vanilla Backstories Expanded | 2861806869 |
| Vanilla Base Generation Expanded | 3209927822 |
| Vanilla Brewing Expanded - Coffees and Teas | 2275449762 |
| Vanilla Cooking Expanded - Stews | 2134312965 |
| Vanilla Fishing Expanded - Fishing Treasures AddOn | 2468543398 |
| Vanilla Furniture Expanded - Art | 1968134023 |
| Vanilla Furniture Expanded - Production | 1880253632 |
| Vanilla Ideology Expanded - Hats and Rags | 2567387768 |
| Vanilla Ideology Expanded - Icons and Symbols | 2552609458 |
| Vanilla Ideology Expanded - Relics and Artifacts | 2564895018 |
| Vanilla Ideology Expanded - Sophian Style | 3194606539 |
| Vanilla Plants Expanded - Succulents | 2198652536 |
| Vanilla Races Expanded - Custom Icons | 2917311689 |
| Vanilla Storytellers Expanded - Perry Persistent | 2149702069 |
| Vanilla Textures Expanded - Variations | 2493234474 |
| Vanilla Vehicles Expanded - Upgrades | 3302208420 |
| Vanilla Weapons Expanded | 1814383360 |
| Vanilla Weapons Expanded - Coilguns | 2375692535 |
| Vanilla Weapons Expanded - Frontier | 2454918139 |
| Vanilla Weapons Expanded - Grenades | 2194472657 |
| Vanilla Weapons Expanded - Heavy Weapons | 2329126791 |
| Vanilla Weapons Expanded - Laser | 1989352844 |
| Vanilla Weapons Expanded - Makeshift | 2419690698 |
| Vanilla Weapons Expanded - Quickdraw | 1906780517 |
| Vanilla Weapons Expanded - Tribal | 2454918552 |

## Прочитаны целиком (22–24.12.2026, в кооп-игре не запускались)

| Мод | Steam ID | Статус |
|---|---|---|
| [DG]Lovly Animal Cuddling | 3823442009 | CodeOnly |
| [sbz] Workbench Shelf | 3484671309 | CodeOnly |
| Alpha Animals | 1541721856 | CodeOnly |
| Animals Logic | 1098354593 | CodeOnly |
| Camping Tent | 2407128339 | CodeOnly |
| Concord | 3758333473 | CodeOnly |
| Harvest Organs Post Mortem Continued | 1204502413 | CodeOnly |
| Level Up! | 1701592470 | CodeOnly |
| Misc. Training | 717575199 | CodeOnly |
| Performance - Slower Pawn Tick Rate | 3524116050 | CodeOnly |
| Realistic Human Sounds (Continued) | 3829689122 | CodeOnly |
| RimLogging | 3733484696 | CodeOnly |
| Search and Destroy (Continued) | 3232242247 | CodeOnly |
| What's That Mod | 2258431182 | CodeOnly |
| XML Extensions | 2574315206 | Limited |
| Medical Expansion - Vaccines | 3705179186 | CodeOnly |
| Vanilla Temperature Expanded | 3202046258 | CodeOnly |
| Vanilla Races Expanded - Phytokin | 2927323805 | CodeOnly |
| Vanilla Races Expanded - Highmate | 2995385834 | CodeOnly |
| Vanilla Furniture Expanded | 1718190143 | CodeOnly |
| Vanilla Ideology Expanded - Splits and Schisms | 2573138902 | CodeOnly |
| Vanilla Outposts Expanded | 2688941031 | CodeOnly |
| Vanilla Cooking Expanded - Sushi | 2158539170 | CodeOnly |
| Vanilla Races Expanded - Starjack | 3531912428 | CodeOnly |
| Character Editor - Facial Animation EyePatch | 3793726292 | CodeOnly |
| Vanilla Races Expanded - Pigskin | 3164798809 | CodeOnly |
| Butchery Work Scales With Body Size | 3809027243 | CodeOnly |
| Fortified Features Framework | 3498575851 | Limited |
| Zombieland | 928376710 | CodeOnly |
| Medieval Overhaul | 3219596926 | CodeOnly |
| RimWorld: Waves | 3831078430 | CodeOnly |
| Vanilla Trading Expanded | 2785616901 | CodeOnly |
| Vanilla Furniture Expanded - Factory | 3686924415 | CodeOnly |
| Vanilla Quests Expanded - Drone Factory | 3733951755 | CodeOnly |
| Vanilla Factions Expanded - Tribals | 3079786283 | CodeOnly |
| Vanilla Ranching Expanded | 3850550231 | CodeOnly |
| Vanilla Christmas Expanded | 3380695249 | CodeOnly |
| Dev In Your Language - Russian Translation | 3761376861 | CodeOnly |
| Vanilla Races Expanded - Lycanthrope | 3114453100 | CodeOnly |
| SimpleCameraSetting | 3232415388 | CodeOnly |
| Simple HD Face Replace 2 | 3826564397 | CodeOnly |
| Vanilla Plants Expanded | 2134308522 | CodeOnly |
| Stack XXL | 826366050 | CodeOnly |
| Vanilla Books Expanded | 2193152410 | CodeOnly |
| Vanilla Races Expanded - Genie | 2901424072 | CodeOnly |
| Geological Landforms | 2773943594 | Limited |
| Weathering | 3850358035 | Limited |
| More Shader Visuals | 3835938747 | CodeOnly |
| Vanilla Gravship Expanded - Chapter 1 | 3609835606 | Limited |
| Dubs Rimatomics | 1127530465 | CodeOnly |
| NewRatkinPlus | 1578693166 | CodeOnly |
| Vanilla Factions Expanded - Insectoids 2 | 3309003431 | CodeOnly |
| Vanilla Factions Expanded - Medieval 2 | 3444347874 | CodeOnly |
| Vanilla Factions Expanded - Pirates | 2723801948 | CodeOnly |
| Vanilla Races Expanded - Insector | 3260509684 | CodeOnly |
| [SYR] Processor Framework - Legacy Edition | 3818640415 | CodeOnly |
| Vanilla Anomaly Expanded - Insanity | 3342412435 | CodeOnly |
| Vanilla Quests Expanded - Deadlife | 3497226454 | CodeOnly |
| Vanilla Backgrounds Expanded | 2775017012 | CodeOnly |
| Layered Wall Destruction Fork | 3832512386 | CodeOnly |
| Vanilla Nutrient Paste Expanded | 2920385763 | CodeOnly |
| Interaction Bubbles | 1516158345 | CodeOnly |
| Vanilla Races Expanded - Hussar | 2893586390 | CodeOnly |
| Vanilla Cooking Expanded | 2134308519 | CodeOnly |
| Vanilla Furniture Expanded - Architect | 2608762624 | CodeOnly |
| Vanilla Genetics Expanded - More Lab Stuff | 2810324444 | CodeOnly |
| Vanilla Chemfuel Expanded | 2792917473 | CodeOnly |
| A RimWorld of Magic | 1201382956 | CodeOnly |
| RimCities | 1775170117 | CodeOnly |
| Vanilla Hair Expanded | 1888705256 | CodeOnly |
| Vanilla Furniture Expanded - Farming | 1957158779 | CodeOnly |
| Vanilla Textures Expanded | 2016436324 | CodeOnly |
| Vanilla Factions Expanded - Settlers | 2052918119 | CodeOnly |
| Vanilla Traits Expanded | 2296404655 | CodeOnly |
| Vanilla Factions Expanded - Mechanoids | 2329011599 | CodeOnly |
| Vanilla Ideology Expanded - Anima Theme | 2666998627 | CodeOnly |
| Vanilla Animals Expanded — Royal Animals | 2858079457 | CodeOnly |
| BetterInfoCard | 2890920739 | CodeOnly |
| Vanilla Weapons Expanded - Bioferrite | 3287469135 | CodeOnly |
| JecsLite - A RimWorld of Magic | 3312959701 | CodeOnly |
| Vanilla Skills Expanded | 3400246558 | CodeOnly |
| [DG]More Door Variants | 3832293718 | CodeOnly |
| Dubs Skylights | 833899765 | CodeOnly |
| Melee Animation | 2944488802 | CodeOnly |
| InterRim Ballistic Missile | 3682304832 | CodeOnly |
| Vanilla Factions Expanded - Deserters | 3025493377 | CodeOnly |
| Vanilla Social Interactions Expanded | 2439736083 | CodeOnly |
| More Faction Interaction (Continued) | 2379076640 | CodeOnly |
| Alpha Biomes | 1841354677 | CodeOnly |
| Vanilla Storytellers Expanded - Winston Waves | 3215569151 | CodeOnly |
| Vanilla Factions Expanded - Classical | 2787850474 | CodeOnly |
| Dub's Paint Shop | 1579516669 | CodeOnly |
| Defensive Positions | 761219125 | CodeOnly |
| Vanilla Aspirations Expanded | 3268401022 | CodeOnly |
| Vanilla Furniture Expanded - Props and Decor | 2102143149 | CodeOnly |
| Vanilla Races Expanded - Fungoid | 3042690053 | CodeOnly |
| Vanilla Races Expanded - Saurid | 2880990495 | CodeOnly |
| Vanilla Plants Expanded - Flowers | 3748351639 | CodeOnly |
| MinifyEverything | 872762753 | CodeOnly |
| Vanilla Races Expanded - Waster | 2983471725 | CodeOnly |
| Damage Indicators | 942369931 | Unsupported |
| Vanilla Vehicles Expanded - Tier 3 | 3047892432 | CodeOnly |
| Vanilla Furniture Expanded - Medical Module | 1718191613 | CodeOnly |
| Save Our Ship 2 | 1909914131 | CodeOnly |
| World Map in Motion | 3852466589 | CodeOnly |
| Dubs Bad Hygiene | 836308268 | CodeOnly |
| Vanilla Factions Expanded - Empire | 2938820380 | CodeOnly |
| Vanilla Gravship Expanded - Chapter 2 | 3799737423 | CodeOnly |
| Rimefeller | 1321849735 | CodeOnly |
| Vanilla Quests Expanded - The Generator | 3411401573 | CodeOnly |
| Vanilla Quests Expanded - Ancients | 3618306875 | CodeOnly |
| Prepatcher | 2934420800 | CodeOnly |
| Vanilla Quests Expanded - Cryptoforge | 3461526070 | CodeOnly |
| Vanilla Vehicles Expanded | 3014906877 | CodeOnly |
| Vanilla Furniture Expanded - Security | 1845154007 | CodeOnly |
| Vanilla Furniture Expanded - Power | 2062943477 | CodeOnly |
| Vanilla Races Expanded - Archon | 3067715093 | CodeOnly |
| Vanilla Food Variety Expanded | 3334272487 | CodeOnly |
| Vanilla Helixien Gas Expanded | 2877699803 | CodeOnly |
| Vanilla Cooking Expanded - Haute | 3455694362 | CodeOnly |
| Vanilla Furniture Expanded - Spacer Module | 2028381079 | CodeOnly |
| Vanilla Weapons Expanded - Non-Lethal | 2454918354 | CodeOnly |
| Shadow Fix | 3797651319 | CodeOnly |
| Vanilla Apparel Expanded — Accessories | 2521176396 | CodeOnly |

## Моды, которых нет в списке

- Моды с поддержкой **Multiplayer API** обычно работают: RimCoop подхватывает их синхронизацию сам. Авторам: пример [`ExampleCoopMod`](../../ExampleCoopMod/src/README.md).
- Моды, где есть только перевод (`Languages/*/Keyed`, `DefInjected`, `Strings`), сразу получают «OK».
- Для остальных включённых модов с кодом RimCoop сам проверяет код. Он находит точки входа мода в общую
  симуляцию (тики, задания, события, патчи игровой логики, действия кнопок и пунктов меню) и проходит по всем
  вызовам оттуда. На этих путях ищется то, что у разных игроков даёт разный результат: своё состояние игрока
  (карта на экране, выделение, настройки, ввод, номер кадра), потоки и корутины, чтение файлов, хеши ссылок,
  случайность и время мимо RimCoop. Ничего не найдено — «OK», найдено — «?!» со списком мест в подсказке.
  Логику, которая зависит от данных сохранения, проверка не моделирует, а интерфейс модов (их окна) RimCoop
  синхронизирует отдельно. Оценка из списка выше главнее автоматической.
- Если мод вызывает расхождения, хост увидит в журнале RimCoop, что именно разошлось. Пришлите журнал, и мод
  можно будет добавить в список или поддержать.
