const rad = Math.PI / 180;
const clamp = (x, a, b) => Math.max(a, Math.min(b, x));
const add = (a, b) => [a[0] + b[0], a[1] + b[1]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1]];
const mul = (a, n) => [a[0] * n, a[1] * n];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1];
const length = a => Math.hypot(...a);
const unit = a => length(a) > .001 ? mul(a, 1 / length(a)) : [0, 0];
const cross = (a, b) => a[0] * b[1] - a[1] * b[0];
const degrees = a => Math.atan2(a[1], a[0]) / rad;
const angleDiff = (a, b) => ((a - b + 540) % 360 + 360) % 360 - 180;
const heading = ship => Number.isFinite(ship.angle_num) && ship.angle_den
  ? 360 * ship.angle_num / ship.angle_den
  : (() => { const [n, d] = (ship.angle || '0/1').split('/').map(Number); return d ? 360 * n / d : 0; })();
const velocityOf = ship => ship.is_active === false || ship.fuel === 0 ? [0, 0] : (ship.velocity || [0, 0]);

// Minimum separation during a single simulation tick, including crossings.
function segmentDistance(start, end) {
  const delta = sub(end, start);
  const t = clamp(-dot(start, delta) / Math.max(.001, dot(delta, delta)), 0, 1);
  return length(add(start, mul(delta, t)));
}

function step(position, velocity, bounds) {
  const p = add(position, velocity), v = [...velocity];
  for (let axis = 0; axis < 2; axis++) {
    if (p[axis] > bounds[axis] || p[axis] < -bounds[axis]) {
      p[axis] = clamp(p[axis], -bounds[axis], bounds[axis]);
      v[axis] = -v[axis];
    }
  }
  return [p, v];
}
function predict(ship, bounds, horizon) {
  let p = ship.position, v = velocityOf(ship);
  const path = [p];
  for (let i = 0; i < horizon; i++) {
    [p, v] = step(p, v, bounds);
    path.push(p);
  }
  return path;
}
function random(pilot) {
  pilot.seed = (Math.imul(pilot.seed, 1664525) + 1013904223) >>> 0;
  return pilot.seed / 4294967296;
}

// Each pilot owns these observations. No other pilot's memory is consulted.
function observe(ship, snapshot, pilot, now) {
  const tick = snapshot.tick ?? 0;
  if ((pilot.gameId != null && snapshot.game_id !== pilot.gameId) ||
      (pilot.lastTick != null && tick < pilot.lastTick)) {
    pilot.memory.clear();
    pilot.pendingShots = [];
    pilot.actions = null;
    pilot.movement = null;
    pilot.nextThink = pilot.nextManeuver = pilot.nextShot = 0;
    pilot.target = null;
    pilot.lastTick = null;
    pilot.seenThreats.clear();
  }
  pilot.gameId = snapshot.game_id;
  if (pilot.lastTick === tick) return;
  pilot.lastTick = tick;
  const activeThreats = new Set();
  for (const shot of snapshot.projectiles || []) {
    if (shot.owner === ship.username || !shot.velocity) continue;
    const relative = sub(shot.position, ship.position);
    const relativeVelocity = sub(shot.velocity, velocityOf(ship));
    const closestTime = clamp(-dot(relative, relativeVelocity) / Math.max(.001, dot(relativeVelocity, relativeVelocity)), 0, 3);
    if (closestTime > 0 && length(add(relative, mul(relativeVelocity, closestTime))) < 3) {
      activeThreats.add(shot.id);
      if (!pilot.seenThreats.has(shot.id)) {
        pilot.nextThink = Math.min(pilot.nextThink, now + 60 + random(pilot) * 140);
      }
    }
  }
  pilot.seenThreats = activeThreats;
  for (const enemy of snapshot.ships.filter(s => s.username !== ship.username)) {
    let model = pilot.memory.get(enemy.ship_id);
    if (!model) {
      model = { samples: 0, acceleration: [0, 0], error: 0, dodge: 0, pressure: 0, hits: 0, misses: 0 };
      pilot.memory.set(enemy.ship_id, model);
    }
    const velocity = velocityOf(enemy);
    if (model.last && tick > model.last.tick) {
      const gap = Math.min(8, tick - model.last.tick);
      const change = mul(sub(velocity, model.last.velocity), 1 / gap);
      const error = length(sub(enemy.position, add(model.last.position, mul(model.last.velocity, gap))));
      model.error = .7 * model.error + .3 * error;
      model.acceleration = add(mul(model.acceleration, .55), mul(change, .45));
      const towardUs = unit(sub(ship.position, enemy.position));
      model.pressure = .75 * model.pressure + .25 * dot(unit(velocity), towardUs);
      const nearbyShot = (snapshot.projectiles || []).find(s => s.owner === ship.username &&
        length(sub(s.position, enemy.position)) < 9 && dot(sub(enemy.position, s.position), s.velocity || [0, 0]) > 0);
      if (nearbyShot && length(change) > .2) {
        const side = Math.sign(cross(nearbyShot.velocity, change));
        model.dodge = .65 * model.dodge + .35 * side;
      } else model.dodge *= .94;
      model.samples++;
    }
    model.last = { tick, velocity: [...velocity], position: [...enemy.position], hp: enemy.hp };
  }
  pilot.pendingShots = pilot.pendingShots.filter(shot => {
    const target = snapshot.ships.find(s => s.ship_id === shot.target);
    if (target && target.is_alive && tick < shot.resolveTick) return true;
    const model = pilot.memory.get(shot.target);
    if (model && target) {
      if (target.hp < shot.hp || !target.is_alive) model.hits++;
      else model.misses++;
    }
    return false;
  });
}

function predictOpponent(enemy, model, bounds, horizon, ship, snapshot) {
  if (!model || model.samples < 2) return predict(enemy, bounds, horizon);
  let p = enemy.position, v = velocityOf(enemy);
  let acceleration = mul(model.acceleration, clamp(1 - model.error / 12, .2, 1));
  const incoming = (snapshot.projectiles || []).find(s => s.owner === ship.username &&
    length(sub(s.position, enemy.position)) < 9 && dot(sub(enemy.position, s.position), s.velocity || [0, 0]) > 0);
  const path = [p];
  for (let t = 1; t <= horizon; t++) {
    if (enemy.fuel !== 0 && enemy.is_active !== false) {
      const dodge = incoming && t <= 3
        ? mul(unit([-incoming.velocity[1], incoming.velocity[0]]), model.dodge * .55) : [0, 0];
      v = add(v, add(acceleration, dodge));
      if (length(v) > 5) v = mul(unit(v), 5);
    }
    [p, v] = step(p, v, bounds);
    path.push(p);
    acceleration = mul(acceleration, .65);
  }
  return path;
}
function shotSpeed(snapshot) {
  const speeds = (snapshot.projectiles || []).map(s => length(s.velocity || [0, 0]))
    .filter(n => n >= 1 && n <= 12).sort((a, b) => a - b);
  return speeds.length ? Math.max(1, Math.round(speeds[Math.floor(speeds.length / 2)])) : 3;
}
function aimAt(ship, targetPath, speed, horizon) {
  const current = heading(ship);
  const trajectories = new Map();
  let best = null;
  for (let turn = -4; turn <= 4; turn++) {
    if (turn === 4) continue;
    // The game also accepts a firing angle. Keep it within the ship's
    // forward arc, then rotate the hull when the target moves outside it.
    for (const offset of [-22, -11, 0, 11, 22]) {
      const fireAngle = current + turn * 45 + offset;
      const angle = fireAngle * rad;
      const velocity = [Math.round(Math.cos(angle) * speed), Math.round(Math.sin(angle) * speed)];
      const key = velocity.join(',');
      let trajectory = trajectories.get(key);
      if (!trajectory) {
        let miss = Infinity, hitTick = horizon;
        for (let t = 1; t <= horizon; t++) {
          const start = sub(add(ship.position, mul(velocity, t - 1)), targetPath[t - 1]);
          const end = sub(add(ship.position, mul(velocity, t)), targetPath[t]);
          const distance = segmentDistance(start, end);
          if (distance < miss) { miss = distance; hitTick = t; }
          if (distance <= 2) break;
        }
        trajectory = { miss, hitTick };
        trajectories.set(key, trajectory);
      }
      const { miss, hitTick } = trajectory;
      const score = Math.max(0, miss - 1.6) + Math.abs(turn) * .4 + Math.abs(offset) * .008 + hitTick * .035;
      if (!best || score < best.score) best = { turn, miss, score, fireAngle, offset, hitTick };
    }
  }
  return best;
}
function chooseTarget(ship, enemies, paths, pilot, speed, horizon) {
  let best = null;
  for (const enemy of enemies) {
    const distance = length(sub(enemy.position, ship.position));
    const aim = aimAt(ship, paths.get(enemy.ship_id), speed, horizon);
    const model = pilot.memory.get(enemy.ship_id);
    const frustration = model ? Math.min(3, Math.max(0, model.misses - model.hits) * .6) : 0;
    const score = distance * .55 + Math.min(12, aim.miss) * .8 +
      Math.abs(aim.turn) * .45 + 3 * enemy.hp / Math.max(1, enemy.max_hp) +
      frustration - (pilot.target === enemy.ship_id ? 3 : 0);
    if (!best || score < best.score) best = { enemy, aim, score };
  }
  return best;
}
function movement(ship, target, snapshot, paths, bounds, pilot, horizon) {
  const current = velocityOf(ship);
  const shots = (snapshot.projectiles || []).filter(s => s.owner !== ship.username && s.velocity);
  const others = snapshot.ships.filter(s => s.ship_id !== ship.ship_id && s.is_alive);
  const candidates = [current];
  if (ship.fuel !== 0) {
    // The simulation rounds velocity components to integers.
    for (let x = -4; x <= 4; x++) for (let y = -4; y <= 4; y++) {
      if (Math.hypot(x, y) <= 4.5) candidates.push([x, y]);
    }
  }
  const range = ship.hp / Math.max(1, ship.max_hp) < .3 ? 12 : pilot.range;
  const radial = unit(sub(target.position, ship.position));
  const tangent = mul([-radial[1], radial[0]], pilot.orbit);
  function evaluate(velocity) {
    let p = ship.position, v = velocity, cost = 0, danger = 0;
    for (let t = 1; t <= horizon; t++) {
      const raw = add(p, v);
      const [next, nextV] = step(p, v, bounds);
      const targetPos = paths.get(target.ship_id)[t];
      const distance = length(sub(next, targetPos));
      const weight = 1 / (1 + t * .12);
      cost += weight * Math.abs(distance - range) * .08;
      for (let axis = 0; axis < 2; axis++) {
        const margin = bounds[axis] - Math.abs(raw[axis]);
        if (margin < 3) cost += weight * (3 - margin) * .32;
      }
      for (const shot of shots) {
        if (shot.remaining_ticks != null && t > shot.remaining_ticks) continue;
        const start = sub(add(shot.position, mul(shot.velocity, t - 1)), p);
        const end = sub(add(shot.position, mul(shot.velocity, t)), next);
        const separation = segmentDistance(start, end);
        const risk = Math.max(0, 4.5 - separation);
        danger += weight * risk * risk * (separation <= 2 ? 2 : .55);
      }
      for (const other of others) {
        const path = paths.get(other.ship_id);
        if (!path) continue;
        const separation = segmentDistance(sub(path[t - 1], p), sub(path[t], next));
        if (separation < 3) cost += weight * (3 - separation) * 1.8;
      }
      p = next; v = nextV;
    }
    cost += danger;
    cost -= dot(velocity, tangent) * 1.5;
    const change = length(sub(velocity, current));
    cost += change * .55 + (change > .1 ? .65 : 0);
    if (ship.fuel != null && length(velocity) > .1) {
      // Fuel is consumed every moving tick, so reserve it for useful manoeuvres.
      cost += horizon * (.12 + (ship.fuel < 8 ? .6 : ship.fuel < 16 ? .25 : 0));
    }
    return { cost, danger };
  }
  const baseline = evaluate(current);
  const reserve = ship.fuel != null && ship.fuel <= Math.max(6, (ship.max_fuel || 30) * .55);
  const closeEnough = length(sub(target.position, ship.position)) <= range + 6;
  if (reserve && closeEnough && baseline.danger < 3) {
    // A stop must be issued before the next several ticks consume the reserve.
    return { velocity: [0, 0], urgent: length(current) > .1 };
  }
  let best = { velocity: current, ...baseline };
  for (const velocity of candidates) {
    const result = evaluate(velocity);
    if (result.cost < best.cost) best = { velocity, ...result };
  }
  return { velocity: best.velocity, urgent: baseline.danger > 3 && best.danger < baseline.danger * .7 };
}

// A pilot observes each tick, then makes decisions on its own reaction clock.
export function planFlight(ship, snapshot, pilot, now) {
  observe(ship, snapshot, pilot, now);
  const enemies = snapshot.ships.filter(s => s.username !== ship.username && s.is_alive);
  if (!ship.is_alive || !enemies.length) return [];
  if (pilot.target && !enemies.some(enemy => enemy.ship_id === pilot.target)) {
    pilot.actions = null;
    pilot.movement = null;
    pilot.nextThink = pilot.nextManeuver = 0;
  }
  const criticalHealth = ship.hp / Math.max(1, ship.max_hp) < .3;
  if (pilot.actions && now < pilot.nextThink && (!criticalHealth || pilot.mode === 'disengage')) {
    return pilot.actions.filter(([type]) => type !== 'Fire' || now >= (pilot.nextShot || 0));
  }
  const bounds = [snapshot.arena?.half_width || 22, snapshot.arena?.half_height || 14];
  const settings = pilot.settings;
  const horizon = settings.horizon, aimHorizon = settings.aimHorizon, speed = shotSpeed(snapshot);
  const paths = new Map(snapshot.ships.filter(s => s.is_alive)
    .map(s => [s.ship_id, s.username === ship.username
      ? predict(s, bounds, aimHorizon)
      : predictOpponent(s, pilot.memory.get(s.ship_id), bounds, aimHorizon, ship, snapshot)]));
  const { enemy, aim } = chooseTarget(ship, enemies, paths, pilot, speed, aimHorizon);
  pilot.target = enemy.ship_id;
  const model = pilot.memory.get(enemy.ship_id);
  if (now >= pilot.nextManeuver || (ship.hp / Math.max(1, ship.max_hp) < .3 && pilot.mode !== 'disengage')) {
    const lowHealth = ship.hp / Math.max(1, ship.max_hp) < .3;
    const frustrated = model && model.misses >= 2 && model.misses > model.hits;
    const pressured = model && model.pressure > .45;
    pilot.mode = lowHealth ? 'disengage' : pressured ? 'flank' : frustrated ? 'probe' : 'engage';
    pilot.range = lowHealth ? 12 : pressured ? pilot.preferredRange + 2 :
      frustrated ? Math.max(5, pilot.preferredRange - 2) : pilot.preferredRange;
    if ((frustrated || pressured) && random(pilot) < .65) pilot.orbit *= -1;
    pilot.nextManeuver = now + 1300 + random(pilot) * 1700;
  }
  if (!pilot.movement || now >= pilot.nextPlan) {
    pilot.movement = movement(ship, enemy, snapshot, paths, bounds, pilot, horizon);
    pilot.nextPlan = now + settings.replanMs;
  }
  const actions = [];
  const { velocity, urgent } = pilot.movement;
  const current = velocityOf(ship);
  if (ship.fuel !== 0 && length(sub(velocity, current)) > .1) {
    actions.push(['Thrust', { speed: length(velocity), angle: degrees(velocity) }, urgent ? 110 : 35]);
  }
  if (aim.turn) actions.push(['Rotate', { delta: aim.turn }, 55]);
  if (!aim.turn && aim.miss <= 2 && now >= (pilot.nextShot || 0)) {
    actions.push(['Fire', aim.offset ? { angle: aim.fireAngle } : {}, 75]);
  }
  pilot.actions = actions;
  pilot.lastAim = { target: enemy.ship_id, hp: enemy.hp, hitTick: aim.hitTick };
  pilot.nextThink = now + settings.replanMs * (.75 + random(pilot) * .75);
  return actions;
}

export function recordFlightAction(pilot, type, now) {
  if (type === 'Fire') {
    pilot.nextShot = now + pilot.settings.shotDelay * (.9 + random(pilot) * .2);
    if (pilot.lastAim) pilot.pendingShots.push({
      ...pilot.lastAim, resolveTick: pilot.lastTick + Math.max(3, pilot.lastAim.hitTick + 2)
    });
  }
  if (type === 'Thrust') pilot.nextPlan = 0;
}

export function createPilot(index, difficulty = 'tactical', identity = String(index)) {
  const levels = {
    standard: { horizon: 5, aimHorizon: 8, replanMs: 420, shotDelay: 900 },
    tactical: { horizon: 8, aimHorizon: 12, replanMs: 240, shotDelay: 650 },
    expert: { horizon: 12, aimHorizon: 16, replanMs: 160, shotDelay: 450 }
  };
  let seed = 2166136261;
  for (const char of identity) seed = Math.imul(seed ^ char.charCodeAt(0), 16777619) >>> 0;
  const pilot = {
    seed, memory: new Map(), pendingShots: [], seenThreats: new Set(), nextThink: 0, nextManeuver: 0,
    settings: levels[difficulty] || levels.tactical
  };
  pilot.orbit = random(pilot) < .5 ? -1 : 1;
  pilot.preferredRange = 6 + random(pilot) * 5;
  pilot.range = pilot.preferredRange;
  return pilot;
}
