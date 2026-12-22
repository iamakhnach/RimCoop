# Mod Window Redux

Новое окно модов игры, отдельный мод. От RimCoop не зависит. Включить можно оба: при включённом RimCoop этот мод ничего не делает. Описание: [`MOD-WINDOW.md`](../RimCoop/docs/MOD-WINDOW.md).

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
