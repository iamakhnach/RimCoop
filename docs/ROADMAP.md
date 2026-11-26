# План разработки RimCoop

Обновлено после lockstep-раунда: ядро общей симуляции работает, но продукт ещё не полный.
Порядок фаз — приоритет; внутри фазы задачи можно вести параллельно.

## Phase 0 — Стабилизация lockstep (P0)

- [x] Хост и гости стартуют с одного checkpoint (хост тоже перезагружает его).
- [x] Автоматический resync по несовпадению digest.
- [x] `VisualRandIsolation` и `NormalizeTransients`.
- [x] Гарантированный тик клиента от загруженного сейва.
- [x] `ResyncRequest` при Step gap (гость → хост).
- [x] Таймаут ack: 30 секунд без движения окна → resync.
- [x] Подавление autosave у гостя.
- [ ] `ForcePaused`/модальные диалоги хоста останавливают lockstep-часы.
- [ ] Права по умолчанию выключены (сейчас `Host()` включает все три).
- [ ] Клиент не может менять локальный `Game` через ванильный UI (Phase 1).

Критерий: 10 000 тиков без DESYNC, потеря батча и остановка гостя восстанавливаются
автоматически, гость не сохраняет игру.

## Phase 1 — Полное покрытие нативного UI (P0)

- [ ] Аудит всех ванильных мутаторов: research, bills, assign, policies, areas, prisoners,
      ideology, biotech, anomaly, quests, trade.
- [ ] Для каждого — либо Harmony-перехват в `ActionKind`, либо блокировка вкладки в lockstep.
- [ ] Расширить float-menu провайдеры: arrest/capture/release/recruit, train/tame/slaughter,
      milk/shear, feed/administer, rituals, mech/deathrest/hemogen, reading/study, childcare.
- [ ] Заблокировать прямые локальные изменения и показывать причину игроку.

Критерий: на клиенте нет ни одного пути изменения игрового состояния в обход очереди команд.

## Phase 2 — Проверить уже реализованные системы в lockstep (P1)

- [ ] Work priorities + 24h schedule.
- [ ] Research.
- [ ] Bills/production (очередь, repeat, worker, radius, ingredients).
- [ ] Zones + advanced storage filters.
- [ ] Areas.
- [ ] Pawn policies + policy editor.
- [ ] Pawn care: inventory, drop/eat, operations, dialogs.
- [ ] Building settings.
- [ ] Colony info/alerts/letters.
- [ ] Planet: caravans, trade, quests (включая несколько карт).
- [ ] Native pawn interactions: equip/wear/ingest/pickup/tend/rescue/workgivers/surgery.

Критерий: каждая система имеет двухпроцессный сценарий с командой, результатом и 1 000+ тиков
без DESYNC.

## Phase 3 — Недостающий геймплей (P1/P2)

- [ ] Пленники: capture/arrest/recruit/release, допросы.
- [ ] Социальные взаимодействия: romance/marriage/convert.
- [ ] Ideology: ритуалы, роли, прецепты, алтари.
- [ ] Biotech: genes/xenotypes, mechanitor/mechs, deathrest, hemogen, дети.
- [ ] Anomaly: сущности, containment, исследования, психические ритуалы.
- [ ] Животные: tame/train/slaughter/milk/shear.
- [ ] Art/meditation/reading/study.
- [ ] Несколько колоний/поселений, переходы между картами.

Критерий: для каждой подсистемы есть команда, проверка на двух процессах и запись в VALIDATION.

## Phase 4 — Инфраструктура сессии (P2)

- [ ] In-game чат, список игроков, имена/цвета.
- [ ] Ready-check, kick/ban, per-player permissions.
- [ ] Автоматический reconnect из Play (сейчас `Stop()` очищает `joinTarget`).
- [ ] Host migration / восстановление сессии после падения хоста.
- [ ] Сжатие checkpoint, инкрементальный resync, прогресс загрузки.
- [ ] RTT/ping/тикрейт в UI.
- [ ] NAT traversal/relay, шифрование, защита комнаты.
- [ ] Dedicated server/headless.
- [ ] Локализация.

## Phase 5 — Детерминизм и покрытие digest (P1)

- [ ] Расширить digest: нужды, настроение, инвентарь/экипировка, designations, bills,
      research, policies, areas, zones, компоненты карты, температура, погода, мир, квесты.
- [ ] Детерминированный pathfinder или синхронизация результатов путей.
- [ ] Нормализация порядка комнат/регионов/лордов/designations/мира.
- [ ] Проверка load-time Rand/time-зависимостей.
- [ ] Адаптеры/чёрный список сторонних модов.

## Phase 6 — Производительность и приёмка (P2)

- [ ] Отключить legacy observer-трафик в native lockstep (снимки карты/visual assets).
- [ ] Dirty-учёт digest вместо полного обхода.
- [ ] Адаптивный размер батча и динамическое окно.
- [ ] Профилирование поздней колонии (CPU/память/сеть).
- [ ] Soak: 10k+ тиков, 2+ гостя, потеря пакетов, медленный гость, бой/пожар/смерть.
- [ ] CI: автоматический двухпроцессный smoke.

## Definition of done

1. Ни один клиентский UI-путь не меняет локальный `Game` в обход общей очереди.
2. 10 000+ тиков с двумя гостями без DESYNC; потеря батча/остановка гостя восстанавливаются.
3. Все основные игровые действия доступны из клиентского UI и проверены в lockstep.
4. Save/load, reconnect, host restart и несколько карт проверены.
5. Release собирается, тесты и QA-прогоны зелёные, границы совместимости зафиксированы.
