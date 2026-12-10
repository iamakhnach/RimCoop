#!/usr/bin/env python3
"""Собирает docs/CHEATS.md из журналов тестовых игр.

    tools/cheats-doc.py <guest.log с выгрузкой, все DLC> <host.log прогона s-dev-cheats> [ещё host.log ...]

Выгрузка: строки "QA DOC]" (DevTools.QaDumpCheats), прогон: строки "QA CHEAT] N trying".
"""
import pathlib, re, sys

root = pathlib.Path(__file__).resolve().parent.parent
ansi = re.compile(r'\x1b\[[0-9;]*m')


def normal(label):
    label = label[3:] if label.startswith('T: ') else label
    return ''.join(label.split()).lower().rstrip('.…')


def lines(path):
    return ansi.sub('', pathlib.Path(path).read_text(encoding='utf-8', errors='replace')).split('\n')


def table(path):
    out = {}
    for line in pathlib.Path(path).read_text(encoding='utf-8-sig').split('\n'):
        if '=' in line and not line.startswith('#'):
            key, value = line.split('=', 1)
            out[normal(key)] = value.strip()
    return out


tips = table(root / 'Mod/Cheats/Russian.tips.txt')
cheats, seen = [], set()
for line in lines(sys.argv[1]):
    if 'QA DOC] ' in line:
        verdict, category, spot, label, shown, name = line.split('QA DOC] ', 1)[1].rstrip().split('\t')
        if (label, category) not in seen:
            seen.add((label, category))
            cheats.append(dict(verdict=verdict, category=category, spot=spot, label=label, shown=shown, name=name))
if not cheats:
    sys.exit('в первом журнале нет строк QA DOC')
tried = set()
for line in (line for log in sys.argv[2:] for line in lines(log)):
    found = re.search(r'QA CHEAT\] \d+ trying (.*) \(\w+\)', line)
    if found:
        tried.add(normal(found[1].split(' > ')[0]))

PAGES = [
    ('things', 'Вещи'), ('pawns', 'Пешки (создание)'), ('effects', 'Эффекты'),
    ('pawn.0', 'Пешки: здоровье и возраст'), ('pawn.1', 'Пешки: навыки и черты'), ('pawn.2', 'Пешки: отношения'),
    ('pawn.3', 'Пешки: статус и фракция'), ('pawn.4', 'Пешки: поведение и внешность'), ('objects', 'Объекты'),
    ('map.0', 'Карта: местность'), ('map.1', 'Карта: условия и время'), ('map.2', 'Карта: бой'), ('map.3', 'Карта: генерация'),
    ('events', 'События'), ('world.0', 'Мир: фракции и торговля'), ('world.1', 'Мир: идеология и аномалии'),
    ('research', 'Исследования'), ('minds', 'Разум'),
]

FAILING = {
    'addtechprinttoproject': 'заканчивался окном, которое нельзя передать другим, и не работал',
    'applytechprintonproject': 'заканчивается выбором, который нельзя передать другим',
    'removemutatorfromcurrentmaptile': 'заканчивается выбором, который нельзя передать другим',
    'changestyle': 'открывал окно стилиста у всех игроков, правки оставались только у себя',
    'forcereformincurrentmap': 'открывал окно каравана у всех; в прогоне после него не стало карты колонии',
    'visitorgift': 'ошибка в коде игры, когда на карте нет гостей',
    'activatehediffgiver': 'ошибка в коде игры (проверено без DLC)',
    'addinfectionpathway': 'ошибка в коде игры (проверено без DLC)',
    'donextgenstep': 'ошибка шага генерации карты',
    'generatepocketmap': 'ошибка генерации на всех трёх проверенных вариантах',
    'regeneratemapwithlandmark': 'у двух игроков получились разные карты (рассинхрон)',
    'spawnstatuecraftedby': 'ошибка в коде игры',
}

OWN = {
    'spawnpawn': 'вкладка «Пешки»', 'spawnthing': 'вкладка «Вещи»', 'spawnfullthingstack': 'вкладка «Вещи»',
    'explosion': 'вкладка «Эффекты»', 'lightningstrike': 'вкладка «Эффекты»', 'addgas': 'вкладка «Эффекты»',
    'mentalstate': 'вкладка «Разум»', 'inspiration': 'вкладка «Разум»', 'doincident': 'вкладка «События»',
    'finishallresearch': 'вкладка «Исследования»',
}


def reason(c):
    v = c['verdict']
    if v == 'own':
        return 'Уже есть своим инструментом окна' + (': ' + OWN[c['name']] if c['name'] in OWN else '')
    if v == 'failing':
        return 'Убран: ' + FAILING.get(c['name'], 'давал ошибку в прогоне')
    return {
        'clock': 'Убран в кооперативе: переводит игровое время, сессия вставала',
        'local': 'Не передаётся: отладочный инструмент (окно, замер, запись в журнал, показ на своём экране); отсеян по названию',
        'world': 'Не передаётся: действие кликом по карте мира',
        'category': 'Не показывается: служебный раздел игры или только смотрит и ничего не меняет',
        'hidden': 'Игра сама его скрывала при выгрузке: нужна подходящая ситуация. В окне появится, когда игра разрешит; не проверялся',
        'empty': 'Нечего выполнять',
    }[v]


def cell(text):
    return text.replace('|', '\\|')


added = [c for c in cheats if c['verdict'] == 'yes']
missing = [c for c in cheats if c['verdict'] != 'yes']
untested = [c for c in added if normal(c['label']) not in tried]

out = ['# Читы игры в окне разработчика RimCoop', '',
       'Все действия вкладки «Actions» режима разработчика RimWorld 1.7 со всеми пятью DLC и что с каждым делает мод.',
       'Файл собран из самой игры: `tools/cheats-doc.py` (порядок запуска в [tests/README.md](../tests/README.md)).', '',
       '| | Количество |', '|---|---|',
       f'| Всего действий в игре | {len(cheats)} |',
       f'| ✅ Есть в окне мода | {len(added)} |',
       f'| ✅ из них запускались в прогоне на двух копиях | {len(added) - len(untested)} |',
       f'| ⚠️ из них не запускались | {len(untested)} |',
       f'| ❌ Нет среди читов игры в окне | {len(missing)} |', '',
       '**Про проверку.** Читы прогонялись на базовой игре, а те, что там не показывались, со всеми DLC. На Windows',
       'не проверялось. «✅ прогнан» значит: чит',
       'выполнялся общей командой, и игры не разошлись; из подменю брались первые два и последний пункт, из списков первый.',
       'Результат каждого чита глазами не проверялся. Читы базовой игры со всеми DLC повторно не прогонялись.', '',
       'Многие читы действуют только на подходящую цель (раба, мутанта, животное); прогон целился в колониста,',
       'и на подходящей цели такие читы не проверялись.', '',
       '`Spawn Bossgroup`: чит вызывает группу, даже когда игра помечает её как сейчас недоступную; окно об этом предупреждает.',
       '`Spawn Complex`: нужен прямоугольник примерно 40×40 или больше, окно об этом предупреждает.', '',
       '## ✅ Добавлены', '']

for spot, title in PAGES:
    rows = sorted((c for c in added if c['spot'] == spot), key=lambda c: c['shown'].lower())
    if not rows:
        continue
    out += [f'### {title}', '', '| В окне | В игре | Что делает | Проверка |', '|---|---|---|---|']
    for c in rows:
        check = '✅ прогнан' if normal(c['label']) in tried else '⚠️ не запускался'
        out.append(f"| {cell(c['shown'])} | `{cell(c['label'])}` | {cell(tips.get(c['name'], ''))} | {check} |")
    out.append('')
left = [c for c in added if c['spot'] not in dict(PAGES)]
if left:
    sys.exit('нет названия страницы для: ' + ', '.join(sorted({c['spot'] for c in left})))

out += ['## ❌ Не добавлены', '']
for verdict, title in [('failing', 'Убраны из-за сбоев'), ('clock', 'Игровое время'), ('own', 'Заменены инструментами окна'),
                       ('world', 'Карта мира'), ('local', 'Отладка только для себя'), ('category', 'Служебные'),
                       ('hidden', 'Скрыты самой игрой'), ('empty', 'Пустые')]:
    rows = [c for c in missing if c['verdict'] == verdict]
    if not rows:
        continue
    out += [f'### {title} ({len(rows)})', '', '| Название | В игре | Раздел игры | Почему |', '|---|---|---|---|']
    for c in sorted(rows, key=lambda c: (c['category'], c['label'].lower())):
        out.append(f"| {cell(c['shown'])} | `{cell(c['label'])}` | {c['category']} | {reason(c)} |")
    out.append('')

out += ['## Убраны отдельные пункты подменю', '',
        'Сам чит в окне есть, но эти варианты скрыты.', '',
        '| Чит | Скрытый пункт | Почему |', '|---|---|---|',
        '| BaseGen | `ship_populate` | ошибка: нет корабля для заполнения |',
        '| SketchGen → Monument | `1` | ошибка в коде игры |',
        '| Use Gen Step | `GenStep_RandomSelector` | ошибка в коде игры |',
        '| Use Scatterer | `GenStep_ScatterGroup`, `GenStep_ScatterGroupPrefabs`, `GenStep_ScatterLayout` | ошибка в коде игры |',
        '| Spawn fill area | все существа | заполнение площади работает только с предметами |',
        '| Spawn Child | все животные | игра не может подобрать возраст и пишет ошибку |',
        '| Add Sand, Remove Sand | целиком без Odyssey | без этого DLC ошибка |',
        '| Spawn Shuttle | `Incoming` без нужного DLC | без DLC ошибка |', '',
        '## Что ещё стоит знать', '',
        '- `Destroy Map` оставлен: игру он больше не роняет, но выбранную карту удаляет по-настоящему, даже колонию.',
        '- Квесты `EndGame_ShipEscape` с некоторыми очками отвечают «сейчас недоступно», это не сбой.',
        '- Остальные вкладки режима разработчика (Outputs, TweakValues, Settings) читами не являются и сюда не входят.', '']

(root / 'docs/CHEATS.md').write_text('\n'.join(out), encoding='utf-8')
print(f'всего {len(cheats)}, добавлено {len(added)} (не запускались {len(untested)}), нет {len(missing)}')
