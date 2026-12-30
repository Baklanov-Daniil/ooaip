import test from 'node:test';
import assert from 'node:assert/strict';
import { TickPlayback } from '../src/tickPlayback.js';

const state = (tick, version = tick, auto_tick = true) => ({
  game_id: 'test', tick, version, auto_tick, tick_interval_ms: 120
});

test('repeated polls do not add interpolation points or rewind playback', () => {
  const playback = new TickPlayback();
  playback.push(state(0), 0);
  playback.push(state(1), 120);
  playback.push(state(1, 10), 150);
  playback.push(state(2), 240);
  assert.equal(playback.samples.length, 3);
  let previous = playback.head;
  for (let time = 240; time <= 480; time += 16) {
    const frame = playback.frame(time);
    assert.ok(playback.head >= previous);
    assert.ok(frame.t >= 0 && frame.t <= 1);
    previous = playback.head;
  }
  assert.equal(playback.head, 2);
});

test('skipped ticks interpolate and a reset starts a new timeline', () => {
  const playback = new TickPlayback();
  playback.push(state(10), 0);
  playback.push(state(14), 480);
  const frame = playback.frame(528);
  assert.equal(frame.before.tick, 10);
  assert.equal(frame.after.tick, 14);
  assert.ok(frame.t > 0 && frame.t < 1);
  playback.push(state(0), 550);
  assert.equal(playback.frame(560).before.tick, 0);
  assert.equal(playback.head, 0);
});

test('paused playback settles on the last tick', () => {
  const playback = new TickPlayback();
  playback.push(state(0, 0, false), 0);
  playback.push(state(1, 1, false), 120);
  for (let time = 120; time < 400; time += 16) playback.frame(time);
  assert.equal(playback.head, 1);
});

test('a background tab resumes near the live tick', () => {
  const playback = new TickPlayback();
  playback.push(state(0), 0);
  playback.frame(16);
  playback.push(state(100), 12000);
  playback.frame(12016);
  assert.ok(playback.head >= 98 && playback.head <= 100);
});
