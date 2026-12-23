# RimCoop и связанные моды

Моды для RimWorld 1.7. Каждый лежит в своей папке: код в `src`, файлы мода (`About`, `Languages`, собранные DLL) в `Mod`.

| Папка | Мод |
|---|---|
| [`RimCoop`](RimCoop/README.md) | кооператив: одна колония на несколько игроков |
| [`RimCoopConnector`](RimCoopConnector/README.md) | поддержка сторонних модов в RimCoop, работает только вместе с ним |
| [`ModWindowRedux`](ModWindowRedux/README.md) | новое окно модов, отдельный мод без кооператива |
| [`ExampleCoopMod`](ExampleCoopMod/README.md) | пример для авторов модов: как сделать свой мод кооперативным |

Тесты, инструменты сборки и документы общие и лежат в `RimCoop`: [`tests`](RimCoop/tests/README.md), `tools`, `docs`.
Собрать и установить: `RimCoop/tools/build-and-install.sh`, для коннектора с `--connector`, для окна модов с `--window`.

Что осталось сделать: [`ROADMAP.md`](RimCoop/docs/ROADMAP.md), история изменений: [`CHANGELOG.md`](RimCoop/CHANGELOG.md),
правила работы: [`CLAUDE.md`](CLAUDE.md).
