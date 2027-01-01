import test from 'node:test';
import assert from 'node:assert/strict';
import { createPilot, planFlight, recordFlightAction } from '../src/pilot.js';

const ship = (id, position, velocity = [0, 0], extra = {}) => ({
  ship_id: id, username: id, position, velocity, angle_num: 0, angle_den: 8,
  is_alive: true, is_active: true, hp: 100, max_hp: 100, fuel: null, ...extra
});
const arena = (ships, projectiles = []) => ({
  ships, projectiles, arena: { half_width: 22, half_height: 14 }
});

test('fires at a reachable target and respects the firing delay', () => {
  const me = ship('a', [0, 0]), enemy = ship('b', [10, 0]);
  const pilot = createPilot(0, 'tactical'), state = arena([me, enemy]);
  assert.ok(planFlight(me, state, pilot, 0).some(([type]) => type === 'Fire'));
  recordFlightAction(pilot, 'Fire', 0);
  assert.ok(!planFlight(me, state, pilot, 100).some(([type]) => type === 'Fire'));
});

test('leads a moving target and rotates before firing', () => {
  const me = ship('a', [0, 0]), enemy = ship('b', [10, 0], [0, 2]);
  const actions = planFlight(me, arena([me, enemy]), createPilot(0, 'expert'), 0);
  assert.ok(actions.some(([type, args]) => type === 'Rotate' && args.delta > 0));
});

test('prioritizes an evasive manoeuvre against an approaching projectile', () => {
  const me = ship('a', [0, 0]), enemy = ship('b', [10, 0]);
  const shot = { owner: 'b', position: [-6, 0], velocity: [3, 0], remaining_ticks: 10 };
  const actions = planFlight(me, arena([me, enemy], [shot]), createPilot(0, 'expert'), 0);
  assert.ok(actions.some(([type, , priority]) => type === 'Thrust' && priority === 110));
});

test('does not request thrust without fuel or target friendly ships', () => {
  const me = ship('a', [0, 0], [0, 0], { fuel: 0 });
  const ally = ship('ally', [2, 0], [0, 0], { username: 'a' });
  assert.deepEqual(planFlight(me, arena([me, ally]), createPilot(0), 0), []);
  const enemy = ship('b', [10, 0], [0, 2]);
  assert.ok(!planFlight(me, arena([me, enemy]), createPilot(0), 0).some(([type]) => type === 'Thrust'));
});

test('difficulty levels use different planning horizons', () => {
  assert.ok(createPilot(0, 'expert').settings.horizon > createPilot(0, 'tactical').settings.horizon);
  assert.ok(createPilot(0, 'tactical').settings.horizon > createPilot(0, 'standard').settings.horizon);
});

test('preserves fuel near an opponent by stopping before depletion', () => {
  const me = ship('a', [0, 0], [2, 0], { fuel: 12, max_fuel: 30 });
  const enemy = ship('b', [10, 0]);
  const actions = planFlight(me, arena([me, enemy]), createPilot(0), 0);
  assert.ok(actions.some(([type, args, priority]) => type === 'Thrust' && args.speed === 0 && priority === 110));
});

test('treats a ship without fuel as stationary when predicting its path', () => {
  const me = ship('a', [0, 0], [0, 0]);
  const enemy = ship('b', [10, 0], [0, 4], { fuel: 0 });
  const actions = planFlight(me, arena([me, enemy]), createPilot(0), 0);
  assert.ok(actions.some(([type]) => type === 'Fire'));
});

test('pilots keep separate observations and adapt to the opponent’s pressure', () => {
  const a = ship('a', [0, 0]), c = ship('c', [0, 5]);
  const b = ship('b', [14, 0], [-2, 0]);
  const first = createPilot(0, 'expert', 'a');
  const second = createPilot(1, 'expert', 'c');
  for (let tick = 0; tick < 5; tick++) {
    const approaching = { ...b, position: [14 - tick * 2, 0] };
    const retreating = { ...b, position: [14 + tick * 2, 5], velocity: [2, 0] };
    planFlight(a, { ...arena([a, approaching]), tick }, first, tick * 1000);
    planFlight(c, { ...arena([c, retreating]), tick }, second, tick * 1000);
  }
  assert.notEqual(first.memory, second.memory);
  assert.notEqual(first.memory.get('b'), second.memory.get('b'));
  assert.ok(first.memory.get('b').pressure > .45);
  assert.ok(second.memory.get('b').pressure < 0);
  assert.equal(first.mode, 'flank');
  assert.notEqual(first.nextThink, second.nextThink);
});

test('a pilot learns from its own estimated shot results', () => {
  const a = ship('a', [0, 0]), b = ship('b', [10, 0]);
  const pilot = createPilot(0);
  planFlight(a, { ...arena([a, b]), tick: 0 }, pilot, 0);
  recordFlightAction(pilot, 'Fire', 0);
  planFlight(a, { ...arena([a, { ...b, hp: 80 }]), tick: 30 }, pilot, 4000);
  assert.equal(pilot.memory.get('b').hits, 1);
  assert.equal(pilot.pendingShots.length, 0);
});

test('a new match clears learned opponent information', () => {
  const a = ship('a', [0, 0]), b = ship('b', [10, 0]);
  const pilot = createPilot(0);
  planFlight(a, { ...arena([a, b]), game_id: 'one', tick: 10 }, pilot, 0);
  const old = pilot.memory.get('b');
  planFlight(a, { ...arena([a, b]), game_id: 'two', tick: 10 }, pilot, 1000);
  assert.notEqual(pilot.memory.get('b'), old);
});
