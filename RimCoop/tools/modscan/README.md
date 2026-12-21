# modscan: поиск кандидатов на рассинхрон в сборках модов

Статический разбор без запуска игры. Находки — кандидаты: каждую проверять по IL (`tools/modinspect`) и в игре.
Результат по коллекции Vanilla Expanded: [docs/VANILLA-EXPANDED-PLAN.md](../../docs/VANILLA-EXPANDED-PLAN.md).

Запускать из пустого рабочего каталога (`$T` — эта папка, `$W` — копии модов, `$G` — папка с `Assembly-CSharp.dll`):

```bash
python3 -I $T/resolve.py $T/vanilla-expanded.txt $W > mods.tsv
dotnet run -c Release --project $T -- mods.tsv $G > scan.tsv
```

Сверка с Multiplayer Compatibility (`$MI` — собранный `modinspect.dll`, `$C` — `1.6` мода 1629973374):

```bash
for d in $C/Assemblies/Multiplayer_Compat.dll $C/Referenced/Multiplayer_Compat_Referenced.dll; do dotnet $MI il $d "" "*"; done > mpc_il.txt
python3 -I $T/cover.py
```

`stale.py` дополнительно ждёт `types.txt` и `fields.txt` (вывод `modinspect types` и `fields` по всем сборкам из `mods.tsv`).

Harmony-патчи модов разбираются отдельно (виды `PATCH_*`), нажатия в интерфейсе — `UI_CLICK_CALLS`, запомненные между тактами значения — `STATE`, файлы и настройки компьютера — `MACHINE`, хэши объектов — `OBJ_HASH`. Ограничения:
порядковые номера лямбд в регистрациях Multiplayer Compatibility не сверяются.
