# Сборка дополнительных модов

## RimCoop Connector

Поддержка сторонних модов в RimCoop. Собирается вместе с RimCoop, использует его внутренние типы и должен иметь ту же версию.

| Папка | Что внутри |
|---|---|
| `src/RimCoop.Connector` | проверка версии и места в списке модов |
| `src/RimCoop.Connector.Support` | поддержка сторонних модов |
| `src/Multiplayer.Bridge` | сборка, по которой моды находят Multiplayer API |
| `Mod` | файлы мода: `About`, `Languages`, `Compat`; DLL в `Assemblies` появляются при сборке |

Из корня репозитория:

```bash
dotnet build RimCoopConnector/src/RimCoop.Connector/RimCoop.Connector.csproj -c Release
RimCoop/tools/build-and-install.sh --connector   # собрать и установить вместе с RimCoop
```

Библиотека Multiplayer API в `RimCoop/lib`.

Как автору сделать свой мод кооперативным: [`ExampleCoopMod`](../../ExampleCoopMod/src/README.md).

## Mod Window Redux

Новое окно модов игры, отдельный мод. От RimCoop не зависит. Включить можно оба: при включённом RimCoop этот мод ничего не делает. Описание: [`MOD-WINDOW.md`](MOD-WINDOW.md).

| Папка | Что внутри |
|---|---|
| `src/ModWindowRedux` | код мода |
| `Mod` | файлы мода: `About`, `Languages`; DLL в `Assemblies` появляется при сборке |

Из корня репозитория:

```bash
dotnet build ModWindowRedux/src/ModWindowRedux/ModWindowRedux.csproj -c Release
RimCoop/tools/build-and-install.sh --window   # ставит и RimCoop
```

Окно — копия кода из RimCoop (`RimCoop/src/RimCoop.Mod/Mod*.cs`): правки нужно вносить в оба места.
