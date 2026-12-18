"""
Демонстрационный клиент двух параллельных ИИ-агентов для SpaceBattle.Server.
Не требует установки сторонних библиотек (только стандартная библиотека Python 3).
Запуск:
  1. Запустите сервер: dotnet run --project SpaceBattle.Server

  2. Откройте в браузере http://localhost:5080/ чтобы наблюдать за боем в реальном времени
  3. Запустите скрипт: python scripts/ai_battle_demo.py
"""
from __future__ import annotations
import argparse

import concurrent.futures

import json
import math
import time
import urllib.error
import urllib.request
def http_json(method: str, url: str, payload: dict | None = None) -> tuple[int, dict]:
    data = json.dumps(payload).encode("utf-8") if payload is not None else None


    headers = {"Content-Type": "application/json"} if payload is not None else {}
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=3.0) as resp:
            raw = resp.read().decode("utf-8")
            return resp.status, json.loads(raw) if raw else {}
    except urllib.error.HTTPError as err:
        raw = err.read().decode("utf-8")
        try:
            body = json.loads(raw) if raw else {}
        except json.JSONDecodeError:
            body = {"raw": raw}
        return err.code, body
def parse_angle_step(angle_str: str) -> int:
    try:


        num, den = [float(x.strip()) for x in angle_str.split("/")]
        rad = (num / den) * math.tau
        return round((rad / math.tau) * 8) % 8
    except Exception:
        return 0
def vector_to_polar(vx: float, vy: float) -> tuple[float, float]:
    return math.hypot(vx, vy), math.degrees(math.atan2(vy, vx))
def angle_difference_degrees(a: float, b: float) -> float:
    return abs((a - b + 180.0) % 360.0 - 180.0)
def send_command(base_url: str, game_id: str, username: str, cmd_type: str, args: dict) -> tuple[int, dict]:
    return http_json(
        "POST",
        f"{base_url}/command",


        {
            "username": username,
            "game_id": game_id,

            "command": {"type": cmd_type, "args": args},
        },
    )
def run_ai_bot(base_url: str, game_id: str, username: str, style: str, max_seconds: float) -> str:
    start_time = time.monotonic()

    step = 0
    while time.monotonic() - start_time < max_seconds:

        status, snap = http_json("GET", f"{base_url}/games/{game_id}")
        if status != 200:
            time.sleep(0.25)
            continue
        if snap.get("status") == "finished":
            return f"[{username}] match finished (winner={snap.get('winner')}, tick={snap.get('tick')})"

        ships = snap.get("ships", [])
        me = next((s for s in ships if s["username"] == username), None)
        enemy = next((s for s in ships if s["username"] != username), None)
        if not me or not enemy or not me["is_alive"] or not enemy["is_alive"]:

            time.sleep(0.25)
            continue
        step += 1
        dx = enemy["position"][0] - me["position"][0]
        dy = enemy["position"][1] - me["position"][1]
        dist = math.hypot(dx, dy) or 1.0
        incoming = next(
            (
                p for p in snap.get("projectiles", [])
                if p["owner"] != username

                and math.hypot(p["position"][0] - me["position"][0], p["position"][1] - me["position"][1]) < 9.0
            ),
            None,
        )
        if incoming:
            vx = int(math.copysign(2, -incoming["velocity"][1] or 1))
            vy = int(math.copysign(2, incoming["velocity"][0] or 1))
        elif style == "aggressor":
            approach = 1 if dist > 10 else (-1 if dist < 6 else 0)
            strafe = 1 if (step // 5) % 2 == 0 else -1
            vx = round((dx / dist) * 2 * approach + (-dy / dist) * strafe * 1.5)
            vy = round((dy / dist) * 2 * approach + (dx / dist) * strafe * 1.5)
        else:

            pull = 1 if dist > 14 else (-1 if dist < 8 else 0)
            strafe = -1 if (step // 4) % 2 == 0 else 1
            vx = round((dx / dist) * pull + (-dy / dist) * strafe * 2)
            vy = round((dy / dist) * pull + (dx / dist) * strafe * 2)
        speed, velocity_angle = vector_to_polar(vx, vy)
        if speed == 0:
            velocity_angle = 90.0 if style == "aggressor" else -90.0
        speed = min(2.0, speed)
        velocity_args = {"speed": speed, "angle": velocity_angle}

        lead_x = enemy["position"][0] + enemy["velocity"][0] * 2 - me["position"][0]
        lead_y = enemy["position"][1] + enemy["velocity"][1] * 2 - me["position"][1]
        desired_step = round((math.atan2(lead_y, lead_x) / math.tau) * 8) % 8
        diff = (desired_step - parse_angle_step(me["angle"]) + 8) % 8
        if diff > 4:
            diff -= 8
        current_speed, current_angle = vector_to_polar(*me["velocity"])
        if abs(current_speed - speed) > 0.1 or angle_difference_degrees(current_angle, velocity_angle) > 2.0:
            code, resp = send_command(base_url, game_id, username, "Thrust", velocity_args)
            print(f"[{username}] Thrust(speed={speed:.1f}, angle={velocity_angle:.1f}°) -> HTTP {code} ack={resp.get('ack')}")
        if diff != 0:
            send_command(base_url, game_id, username, "Rotate", {"delta": diff})
        if step % 2 == 0:
            code, resp = send_command(
                base_url,
                game_id,
                username,


                "Fire",
                {"angle": math.degrees(math.atan2(lead_y, lead_x))},
            )
            print(f"[{username}] Fire -> HTTP {code} ack={resp.get('ack')} hp_enemy={enemy['hp']}")
        time.sleep(0.5)
    return f"[{username}] timeout reached"

def main() -> None:
    parser = argparse.ArgumentParser(description="Run two parallel AI bots against SpaceBattle.Server")
    parser.add_argument("--url", default="http://localhost:5080", help="Server base URL")
    parser.add_argument("--game", default="match-42", help="Target game_id")
    parser.add_argument("--timeout", type=float, default=60.0, help="Max battle duration in seconds")

    args = parser.parse_args()
    base_url = args.url.rstrip("/")

    print(f"Connecting to {base_url}, resetting arena '{args.game}' with auto_tick=true...")
    code, resp = http_json("POST", f"{base_url}/games/{args.game}/reset", {"auto_tick": True})
    if code != 202:
        raise SystemExit(f"Failed to reset arena: HTTP {code} {resp}")
    time.sleep(0.15)


    print(f"Launching 2 parallel AI agents! Watch live at {base_url}/")
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        f1 = pool.submit(run_ai_bot, base_url, args.game, "player1", "aggressor", args.timeout)
        f2 = pool.submit(run_ai_bot, base_url, args.game, "player2", "flanker", args.timeout)
        for fut in concurrent.futures.as_completed([f1, f2]):
            print(fut.result())
if __name__ == "__main__":
    main()
