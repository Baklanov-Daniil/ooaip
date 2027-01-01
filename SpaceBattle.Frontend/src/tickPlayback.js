// Play server ticks on a continuous clock. Repeated polls of the same tick
// update metadata without moving the clock or adding interpolation points.
export class TickPlayback {
  constructor() { this.reset(); }
  reset() {
    this.samples = [];
    this.head = 0;
    this.lastFrame = null;
    this.started = false;
  }
  push(state, now) {
    if (!state) { this.reset(); return; }
    let latest = this.samples.at(-1);
    if (latest && (state.game_id !== latest.state.game_id || state.tick < latest.state.tick)) {
      this.reset();
      latest = null;
    }
    if (latest && state.tick === latest.state.tick) {
      latest.state = state;
      return;
    }
    if (!latest) {
      this.head = state.tick;
      this.lastFrame = now;
    }
    this.samples.push({ state, received: now });
    if (this.samples.length > 120) {
      this.samples.shift();
      this.head = Math.max(this.head, this.samples[0].state.tick);
    }
  }
  frame(now) {
    const first = this.samples[0], latest = this.samples.at(-1);
    if (!latest) return null;
    const interval = Math.max(10, latest.state.tick_interval_ms || 120);
    const elapsed = Math.max(0, now - (this.lastFrame ?? now));
    if (elapsed > 1000 || latest.state.tick - this.head > 12) {
      // Returning from a background tab should resume near the live game.
      this.head = Math.max(first.state.tick, latest.state.tick - 1.5);
      this.started = true;
    }
    const dt = Math.min(100, elapsed);
    this.lastFrame = now;
    const backlog = latest.state.tick - this.head;
    if (!this.started && (backlog >= 2 || now - first.received >= interval * 2 + 100 || !latest.state.auto_tick)) {
      this.started = true;
    }
    if (this.started) {
      const speed = latest.state.auto_tick
        ? 1 + Math.max(-.12, Math.min(.2, (backlog - 1.5) * .12))
        : 1;
      this.head = Math.min(latest.state.tick, this.head + dt / interval * speed);
    }
    while (this.samples.length > 2 && this.samples[1].state.tick <= this.head) this.samples.shift();
    const a = this.samples[0].state;
    const b = (this.samples[1] || this.samples[0]).state;
    const t = b.tick === a.tick ? 0 : Math.max(0, Math.min(1, (this.head - a.tick) / (b.tick - a.tick)));
    return { before: a, after: b, t, latest: latest.state };
  }
}
