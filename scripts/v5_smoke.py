#!/usr/bin/env python3
"""Дымовой тест собранного сервера: ключи, спавн-правила, перенос игры, admin-state, статика.

Поднимает сервер на порту 5099 из собранного SpaceBattle.Server.dll, прогоняет сценарий
и гасит его. Нужен только Python 3 (стандартная библиотека).
Usage: python scripts/v5_smoke.py SpaceBattle.Server/bin/Debug/net10.0 docs/rules/example-rules.txt
Путь к dotnet берётся из переменной DOTNET (по умолчанию `dotnet` из PATH)."""
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

dll_dir, rules_path = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
dotnet = os.environ.get('DOTNET', 'dotnet')
base = 'http://127.0.0.1:5099'
log = open(os.path.join(os.environ.get('TEMP', '.'), 'spacebattle_smoke.log'),
           'w', encoding='utf-8')
if not (dll_dir / 'SpaceBattle.Server.dll').exists():
    raise SystemExit(f'нет SpaceBattle.Server.dll в {dll_dir}: сначала dotnet build Project.sln')
# Как при `dotnet run`: контент-корень — каталог проекта (там физический wwwroot), Development
# (иначе wwwroot раздаётся только из манифеста статических файлов).
project_dir = dll_dir.parents[2]
proc = subprocess.Popen(
    [dotnet, str(dll_dir / 'SpaceBattle.Server.dll'), '--Server:Http:Port=5099', '--Server:Workers:WorkerCount=3',
     f'--contentRoot={project_dir}'],
    cwd=dll_dir, stdout=log, stderr=subprocess.STDOUT,
    env={**os.environ, 'ASPNETCORE_ENVIRONMENT': 'Development'})
results = []


def call(method, path, body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(base + path, data=data, method=method,
                                 headers={'Content-Type': 'application/json'} if data else {})
    try:
        with urllib.request.urlopen(req, timeout=5) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()


def check(name, ok, detail=''):
    results.append(ok)
    print(('PASS ' if ok else 'FAIL ') + name + (' — ' + str(detail) if detail and not ok else ''))


try:
    for _ in range(60):
        try:
            if call('GET', '/health')[0] == 200:
                break
        except OSError:
            time.sleep(0.5)
    else:
        raise SystemExit('сервер не поднялся; см. smoke_server.log')

    code, raw = call('GET', '/games/match-42')
    snap = json.loads(raw)
    gk, uk = snap['game_key'], snap['user_keys']
    check('снимок отдаёт ключи', gk.startswith('g.') and len(gk) == 18
          and all(k.startswith('u.') and len(k) == 18 for k in uk.values()), (gk, uk))

    code, raw = call('POST', '/command', {'username': uk['player1'], 'game_id': gk, 'command': {'type': 'NoOp', 'args': {}}})
    check('команда по ключам принята (202 + Location)', code == 202, code)
    cmd_id = json.loads(raw)['command_id']
    for _ in range(40):
        if json.loads(call('GET', '/commands/' + cmd_id)[1])['status'] in ('succeeded', 'failed'):
            break
        time.sleep(0.1)
    check('команда по ключам выполнена',
          json.loads(call('GET', '/commands/' + cmd_id)[1])['status'] == 'succeeded')

    # Пример правил написан для участников player1/player2 — переносим его на alpha/beta.
    example = rules_path.read_text(encoding='utf-8').replace('player1', 'alpha').replace('player2', 'beta')
    code, raw = call('POST', '/games', {
        'game_id': 'smoke-spawn', 'participants': ['alpha', 'beta'], 'auto_tick': False,
        'arena_spawn': False, 'rules': example, 'fleet': {'alpha': 2}})
    check('игра с example-rules.txt создана (201)', code == 201, raw[:200])
    if code != 201:
        raise SystemExit('дальше проверять нечего')
    snap = json.loads(call('GET', '/games/smoke-spawn')[1])
    pos = {s['ship_id']: tuple(s['position']) for s in snap['ships']}
    check('корабли стоят в точках spawn (arena_spawn=false)', pos == {
        'alpha': (-12, 4), 'beta': (12, -4), 'alpha-2': (-12, -4)}, pos)

    code, raw = call('POST', '/games', {'game_id': 'smoke-bad', 'participants': ['alpha', 'beta'],
                                        'rules': '{"objects":{"alpha":{"spawn":[50,0]}}}'})
    check('спавн вне арены → 400 с текстом', code == 400 and b'outside the arena' in raw, raw[:200])

    before = json.loads(call('GET', '/admin/state')[1])
    part = next(g['partition'] for g in before['games'] if g['game_id'] == 'smoke-spawn')
    target = (part + 1) % 3
    code, raw = call('POST', '/admin/games/smoke-spawn/migrate', {'partition': target})
    body = json.loads(raw)
    check('migrate → 202 migrating', code == 202 and body['status'] == 'migrating'
          and body['from_partition'] == part and body['to_partition'] == target, (code, raw[:200]))
    barrier = body['command_id']
    for _ in range(50):
        if json.loads(call('GET', '/commands/' + barrier)[1])['status'] in ('succeeded', 'failed'):
            break
        time.sleep(0.1)
    check('барьер выполнен', json.loads(call('GET', '/commands/' + barrier)[1])['status'] == 'succeeded')

    code, raw = call('GET', '/admin/state')
    admin = json.loads(raw)
    game = next(g for g in admin['games'] if g['game_id'] == 'smoke-spawn')
    check('игра числится на новом воркере', game['partition'] == target and game['migration_state'] == 'active', game)
    rec = admin['migrations'][0]
    check('журнал в wire-именах, как читает admin.html',
          [rec[k] for k in ('game_id', 'from_partition', 'to_partition')] == ['smoke-spawn', part, target]
          and 'requested_at' in rec and 'completed_at' in rec, rec)
    # Пик глубины — в массиве queues (секция «Очередь игр» админ-панели), не в partitions.
    by_index = {p['index']: p for p in admin['partitions']}
    peaks_ok = len(admin['queues']) == 3 and all(
        q['peak_queue_depth'] >= (1 if by_index[q['index']]['enqueued_total'] > 0 else 0)
        and q['peak_queue_depth'] <= q['queue_capacity'] and q['worker_state'] == 'running' for q in admin['queues'])
    check('peak_queue_depth в queues: партиция с командами имеет пик ≥ 1, ни один не выше ёмкости', peaks_ok,
          [(q['index'], q['queue_depth'], q['peak_queue_depth'], by_index[q['index']]['enqueued_total']) for q in admin['queues']])

    code, raw = call('POST', '/admin/games/smoke-spawn/migrate', {'partition': target})
    check('повтор на того же воркера → 200 unchanged', code == 200 and json.loads(raw)['status'] == 'unchanged', (code, raw[:100]))
    code, raw = call('POST', '/admin/games/smoke-spawn/migrate', {'partition': 9})
    check('партиция вне диапазона → 400', code == 400, code)

    # «На арену» открывает "/": арена отдаётся и по нему.
    code, raw = call('GET', '/')
    check('/ отдаёт арену', code == 200 and len(raw) > 1000, code)
    for page in ('/index.html', '/admin.html'):
        code, raw = call('GET', page)
        check(f'{page} отдаётся', code == 200 and len(raw) > 1000, code)
finally:
    proc.terminate()
    try:
        proc.wait(timeout=15)
    except subprocess.TimeoutExpired:
        proc.kill()
    log.close()

print(f'ИТОГО: {sum(results)}/{len(results)} проверок пройдено')
sys.exit(0 if all(results) else 1)
