#!/usr/bin/env python3
"""Дымовой тест собранного сервера по tz-admin-fixes.md: force-end, остановка/запуск воркера,
миграция в выпадающем списке, дамп и восстановление, страницы.

Поднимает сервер на порту 5098 из собранного SpaceBattle.Server.dll, прогоняет сценарий
и гасит его. Нужен только Python 3 (стандартная библиотека).
Usage: python scripts/v6_smoke.py SpaceBattle.Server/bin/Release/net10.0
Путь к dotnet берётся из переменной DOTNET (по умолчанию `dotnet` из PATH)."""
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

dll_dir = Path(sys.argv[1]).resolve()
dotnet = os.environ.get('DOTNET', 'dotnet')
base = 'http://127.0.0.1:5098'
log = open(os.path.join(os.environ.get('TEMP', '.'), 'spacebattle_v6_smoke.log'),
           'w', encoding='utf-8')
if not (dll_dir / 'SpaceBattle.Server.dll').exists():
    raise SystemExit(f'нет SpaceBattle.Server.dll в {dll_dir}: сначала dotnet build Project.sln')
# Как при `dotnet run`: контент-корень — каталог проекта (там физический wwwroot), Development
# (иначе wwwroot раздаётся только из манифеста статических файлов).
project_dir = dll_dir.parents[2]
proc = subprocess.Popen(
    [dotnet, str(dll_dir / 'SpaceBattle.Server.dll'), '--Server:Http:Port=5098', '--Server:Workers:WorkerCount=3',
     f'--contentRoot={project_dir}'],
    cwd=dll_dir, stdout=log, stderr=subprocess.STDOUT,
    env={**os.environ, 'ASPNETCORE_ENVIRONMENT': 'Development'})
results = []


def call(method, path, body=None, raw_body=None, headers=None):
    """-> (статус, байты тела, заголовки). body — JSON; raw_body — тело как есть (без Content-Type)."""
    if body is not None:
        data, send_headers = json.dumps(body).encode(), {'Content-Type': 'application/json'}
    else:
        data, send_headers = raw_body, {}
    req = urllib.request.Request(base + path, data=data, method=method, headers={**send_headers, **(headers or {})})
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.status, r.read(), r.headers
    except urllib.error.HTTPError as e:
        return e.code, e.read(), e.headers


def check(name, ok, detail=''):
    results.append(ok)
    print(('PASS ' if ok else 'FAIL ') + name + (' — ' + str(detail) if detail and not ok else ''))


def admin():
    return json.loads(call('GET', '/admin/state')[1])


def wait_for(predicate, seconds=5.0):
    deadline = time.time() + seconds
    while time.time() < deadline:
        if predicate():
            return True
        time.sleep(0.1)
    return False


def game_state(game_id):
    return next((g for g in admin()['games'] if g['game_id'] == game_id), None)


def send_command(game_id, username='player1'):
    code, raw, headers = call('POST', '/command', {
        'username': username, 'game_id': game_id, 'command': {'type': 'NoOp', 'args': {}}})
    return code, headers.get('Location')


def wait_command(location):
    for _ in range(50):
        code, raw, _ = call('GET', location)
        if code == 200 and json.loads(raw)['status'] in ('succeeded', 'failed', 'cancelled'):
            return json.loads(raw)['status']
        time.sleep(0.1)
    return 'unknown'


def new_game(game_id):
    code, raw, _ = call('POST', '/games', {'game_id': game_id, 'participants': ['player1', 'player2'], 'auto_tick': True})
    return code, raw[:200]


try:
    for _ in range(60):
        try:
            if call('GET', '/health')[0] == 200:
                break
        except OSError:
            time.sleep(0.5)
    else:
        raise SystemExit('сервер не поднялся; см. spacebattle_v6_smoke.log')

    # --- /admin/state: колонки пика больше нет в воркерах, есть секция очередей
    state = admin()
    check('партиции без peak_queue_depth, с worker_state=running',
          all('peak_queue_depth' not in p and p['worker_state'] == 'running' for p in state['partitions']),
          state['partitions'][0])
    queue_keys = {'games', 'index', 'peak_queue_depth', 'queue_capacity', 'queue_depth', 'queue_fill', 'utilization', 'worker_state'}
    check('queues: по записи на партицию с полями глубины, пика и загрузки',
          len(state['queues']) == len(state['partitions']) and all(set(q) == queue_keys for q in state['queues']),
          state['queues'][0] if state['queues'] else None)
    check('maintenance вне дампа/восстановления пуст', state.get('maintenance') is None, state.get('maintenance'))

    # --- 2.3 dump: массив записей с полями договора
    code, raw, headers = call('POST', '/admin/dump')
    dump = json.loads(raw) if code == 200 else []
    first = dump[0] if dump else {}
    needed = {'gameId', 'participants', 'ships', 'projectiles', 'tick', 'version', 'status', 'winner_username'}
    check('dump → 200 и массив записей с полями договора', code == 200 and isinstance(dump, list) and dump
          and needed <= set(first), (code, raw[:200]))
    size = headers.get('X-Dump-Size-Bytes')
    check('dump_size_bytes: заголовок X-Dump-Size-Bytes равен длине тела', size == str(len(raw)), (size, len(raw)))

    # --- 1.1 остановка воркера (пока в реестре одна игра и два воркера свободны):
    # подтверждение, свободная партиция, последний работающий, команды остающихся идут
    state = admin()
    busy = {g['partition'] for g in state['games']}
    free = [p['index'] for p in state['partitions'] if p['index'] not in busy]
    check('есть две партиции без игр (в реестре одна игра)', len(free) == 2, busy)
    stop, other_free = free[0], free[1]
    owner = next(iter(busy))
    live_game = next(g['game_id'] for g in state['games'])
    code, raw, _ = call('POST', f'/admin/workers/{stop}/stop')
    check('stop без тела → 400 (нужно подтверждение)', code == 400 and b'confirm' in raw, (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/stop', {'confirm': False})
    check('stop с confirm=false → 400', code == 400, (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/7/stop', {'confirm': True})
    check('stop вне диапазона → 400', code == 400, (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/stop', {'confirm': True})
    body = json.loads(raw) if code == 200 else {}
    check(f'stop воркера {stop} → 200 stopped', code == 200 and body.get('status') == 'stopped' and body.get('partition') == stop,
          (code, raw[:200]))
    stopped = wait_for(lambda: next(p for p in admin()['partitions'] if p['index'] == stop)['worker_state'] == 'stopped', 2)
    check('в admin/state воркер отмечен остановленным', stopped)
    # Второй свободный воркер тоже гаснет: остаётся один работающий — этого достаточно.
    # Последний погасить нельзя, но у него есть игра, поэтому причина в ответе — «still owns».
    code, raw, _ = call('POST', f'/admin/workers/{other_free}/stop', {'confirm': True})
    check('второй свободный воркер тоже останавливается → 200', code == 200, (code, raw[:200]))
    check('остался один работающий воркер', sum(p['worker_state'] == 'running' for p in admin()['partitions']) == 1)
    code, raw, _ = call('POST', f'/admin/workers/{owner}/stop', {'confirm': True})
    check(f'stop последнего работающего (воркер {owner} с игрой) → 409', code == 409, (code, raw[:200]))
    code, raw, _ = call('POST', f'/admin/games/{live_game}/migrate', {'partition': stop})
    check('миграция на остановленный воркер → 400 «stopped»', code == 400 and b'stopped' in raw, (code, raw[:160]))
    cmd_code, location = send_command(live_game)
    cmd_status = wait_command(location) if location else 'no-location'
    check('команда для игры на работающем воркере принята (202) и выполнена', cmd_code == 202 and cmd_status == 'succeeded',
          (cmd_code, cmd_status))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/start')
    check('start воркера → 200 running', code == 200 and json.loads(raw).get('status') == 'running', (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/{other_free}/start')
    check('start второго → 200 running', code == 200 and json.loads(raw).get('status') == 'running', (code, raw[:160]))
    check('после start оба воркера снова running',
          wait_for(lambda: sum(p['worker_state'] == 'running' for p in admin()['partitions']) == 3, 2))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/start')
    check('повторный start → 200 already_running', code == 200 and json.loads(raw).get('already_running') is True, (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/stop', {'confirm': True})
    check('снова остановлен (в admin/state worker_state=stopped)',
          code == 200 and wait_for(
              lambda: next(p for p in admin()['partitions'] if p['index'] == stop)['worker_state'] == 'stopped', 2), (code, raw[:160]))
    code, raw, _ = call('POST', f'/admin/workers/{stop}/stop', {'confirm': True, 'force': True})
    check('stop с force уже остановленного → 200 already_stopped',
          code == 200 and json.loads(raw).get('already_stopped') is True, (code, raw[:160]))
    call('POST', f'/admin/workers/{stop}/start')
    wait_for(lambda: next(p for p in admin()['partitions'] if p['index'] == stop)['worker_state'] == 'running', 2)

    # --- 1.3 force-end: 404, затем завершение с победителем, повторно 409
    code, raw, _ = call('POST', '/admin/games/no-such-game/force-end', {})
    check('force-end неизвестной игры → 404', code == 404, (code, raw[:120]))
    print(new_game('smoke-v6-live'), '— smoke-v6-live')
    print(new_game('smoke-v6-frozen'), '— smoke-v6-frozen')
    wait_for(lambda: game_state('smoke-v6-live') is not None and game_state('smoke-v6-frozen') is not None)
    code, raw, _ = call('POST', '/admin/games/smoke-v6-live/force-end', {})
    body = json.loads(raw) if code == 200 else {}
    check('force-end идущей игры → 200 finished с победителем и тиком',
          code == 200 and body.get('status') == 'finished' and 'winner' in body and isinstance(body.get('tick'), int),
          (code, raw[:200]))
    check('после force-end игра имеет статус finished', (game_state('smoke-v6-live') or {}).get('status') == 'finished',
          game_state('smoke-v6-live'))
    code, raw, _ = call('POST', '/admin/games/smoke-v6-live/force-end', {})
    check('повторный force-end → 409 «already finished»', code == 409 and b'already finished' in raw, (code, raw[:160]))

    # --- 2.3 restore: дамп восстанавливается, пропуск существующих; невалидное → 400
    live = next((r for r in dump if r['gameId'] == 'match-42'), None)
    if live is not None:
        live = dict(live, gameId='smoke-v6-restored')
        code, raw, _ = call('POST', '/admin/restore', dump + [live])
        body = json.loads(raw) if code == 200 else {}
        check('restore → 200: восстановлено 1, существующие пропущены',
              code == 200 and body.get('restored_games') == 1 and body.get('skipped_existing') == len(dump), (code, raw[:200]))
        check('восстановленная игра доступна в реестре', call('GET', '/games/smoke-v6-restored')[0] == 200)
    else:
        check('restore: в дампе нет match-42', False, [r.get('gameId') for r in dump])
    code, raw, _ = call('POST', '/admin/restore', [{'gameId': 'bad', 'participants': ['player1'], 'ships': []}])
    check('restore невалидной записи → 400', code == 400, (code, raw[:200]))
    code, raw, _ = call('POST', '/admin/restore', {'nonsense': True})
    check('restore не-массива → 400', code == 400, (code, raw[:200]))
    code, raw, _ = call('POST', '/admin/restore', raw_body=b'[{"gameId": ')
    check('restore битого JSON → 400', code == 400, (code, raw[:200]))
    check('после restore maintenance пуст', admin().get('maintenance') is None)

    # --- 1.5 миграция на любого воркера: выбор в списке — номер в теле
    game = game_state('smoke-v6-frozen') or {}
    code, raw, _ = call('POST', '/admin/games/smoke-v6-frozen/migrate', {'partition': game.get('partition')})
    check('миграция на того же воркера → 200 unchanged', code == 200 and json.loads(raw).get('status') == 'unchanged', (code, raw[:120]))
    target = (game.get('partition', 0) + 1) % 3
    code, raw, _ = call('POST', '/admin/games/smoke-v6-frozen/migrate', {'partition': target})
    moved = wait_for(lambda: (game_state('smoke-v6-frozen') or {}).get('partition') == target)
    check(f'миграция на воркера {target} → 202 и игра числится на нём', code == 202 and moved, (code, game_state('smoke-v6-frozen')))
    check('журнал миграций получил запись', any(m['game_id'] == 'smoke-v6-frozen' and m['to_partition'] == target
                                               for m in admin()['migrations']), admin()['migrations'][:2])

    # --- 2.2 страницы
    code, raw, headers = call('GET', '/')
    check('«/» отдаёт арену', code == 200 and b'game=' in raw and len(raw) > 1000, (code, len(raw)))
    code, raw, _ = call('GET', '/admin.html')
    check('админ-панель: секция «Состояние игр», колонка «Управление», нет location.href',
          code == 200 and 'Состояние игр'.encode() in raw and '<th>Управление</th>'.encode() in raw and b'location.href' not in raw,
          (code, len(raw)))
    check('админ-панель: колонка «Топливо» ушла, есть кнопки остановки с играми',
          'Топливо'.encode() not in raw and b"stopWorkerWithGames(${p.index}, 'migrate')" in raw and b"stopWorkerWithGames(${p.index}, 'pause')" in raw)
    check('админ-панель: кнопка шаблонной игры и опрос состояния игр',
          b'createDefaultGame()' in raw and b'/admin/games/state' in raw and b'/admin/games/create-default' in raw)
finally:
    proc.terminate()
    try:
        proc.wait(10)
    except subprocess.TimeoutExpired:
        proc.kill()

print(f'\nитог: {sum(results)}/{len(results)} проверок пройдено')
sys.exit(0 if all(results) and results else 1)
