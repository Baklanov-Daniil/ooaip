<script setup>
import { computed, shallowRef, watch, onMounted, onUnmounted } from 'vue';

const props = defineProps({ snapshot: Object });
const display = shallowRef({ ships: [], projectiles: [] });
let frame = 0;
let transition = null;
let lastReceived = 0;
let lastKey = '';
let lastGame = '';
let lastTick = -1;

function degrees(angle) {
  const [n, d] = (angle || '0/1').split('/').map(Number);
  return d ? 360 * n / d : 0;
}
function interpolateAngle(from, to, progress) {
  const delta = ((to - from + 540) % 360 + 360) % 360 - 180;
  return from + delta * progress;
}
function interpolatePosition(from, to, progress) {
  return to.map((value, index) => (from?.[index] ?? value) + (value - (from?.[index] ?? value)) * progress);
}
function interpolateItems(previous, next, key, progress, withAngle) {
  const byId = new Map((previous || []).map(item => [item[key], item]));
  return (next || []).map(item => {
    const old = byId.get(item[key]);
    return {
      ...item,
      position: interpolatePosition(old?.position, item.position, progress),
      ...(withAngle ? { rotation: interpolateAngle(old?.rotation ?? degrees(old?.angle ?? item.angle), degrees(item.angle), progress) } : {})
    };
  });
}
function animate(now) {
  if (transition) {
    const progress = Math.min(1, (now - transition.start) / transition.duration);
    display.value = {
      ships: interpolateItems(transition.from.ships, transition.to.ships, 'ship_id', progress, true),
      projectiles: interpolateItems(transition.from.projectiles, transition.to.projectiles, 'id', progress, false)
    };
    if (progress === 1) transition = null;
  }
  frame = requestAnimationFrame(animate);
}
watch(() => props.snapshot, state => {
  if (!state) {
    display.value = { ships: [], projectiles: [] };
    transition = null;
    lastKey = '';
    lastGame = '';
    lastTick = -1;
    return;
  }
  const key = `${state.game_id}:${state.tick}:${state.version}`;
  if (key === lastKey) return;
  const now = performance.now();
  const sameGame = lastGame === state.game_id && state.tick >= lastTick;
  const duration = Math.max(70, Math.min(300, now - lastReceived || 120));
  if (!sameGame || state.tick === lastTick) {
    display.value = {
      ships: (state.ships || []).map(ship => ({ ...ship, rotation: degrees(ship.angle) })),
      projectiles: state.projectiles || []
    };
    transition = null;
  } else {
    transition = { from: display.value, to: state, start: now, duration };
  }
  lastReceived = now;
  lastKey = key;
  lastGame = state.game_id;
  lastTick = state.tick;
}, { immediate: true });
onMounted(() => { frame = requestAnimationFrame(animate); });
onUnmounted(() => cancelAnimationFrame(frame));
const width = computed(() => (props.snapshot?.arena?.half_width || 22) * 2);
const height = computed(() => (props.snapshot?.arena?.half_height || 14) * 2);
const colors = ['#55d8ed', '#ffbc65', '#c4a4ff', '#81e4a4'];
const players = computed(() => [...new Set((props.snapshot?.ships || []).map(ship => ship.username))]);
function color(name) { return colors[Math.max(0, players.value.indexOf(name)) % colors.length]; }
function point(position) {
  return `${width.value / 2 + position[0]},${height.value / 2 - position[1]}`;
}
</script>

<template>
  <div class="map-frame">
    <svg class="arena-map" :viewBox="`-2 -2 ${width + 4} ${height + 4}`" role="img" aria-label="Карта игровой арены">
      <defs>
        <pattern id="grid" width="2" height="2" patternUnits="userSpaceOnUse">
          <path d="M 2 0 L 0 0 0 2" fill="none" stroke="#30455b" stroke-width=".045" />
        </pattern>
      </defs>
      <rect :width="width" :height="height" fill="#101e30" />
      <rect :width="width" :height="height" fill="url(#grid)" />
      <rect :width="width" :height="height" fill="none" stroke="#557b93" stroke-width=".12" />
      <g v-for="shot in display.projectiles" :key="shot.id">
        <circle :cx="width / 2 + shot.position[0]" :cy="height / 2 - shot.position[1]" r=".22" :fill="color(shot.owner)" />
      </g>
      <g v-for="ship in display.ships" :key="ship.ship_id" :transform="`translate(${point(ship.position)})`" :opacity="ship.is_alive ? 1 : .35">
        <path d="M .95 0 L -.7 -.58 L -.4 0 L -.7 .58 Z" :fill="color(ship.username)" :transform="`rotate(${-ship.rotation})`" stroke="#fff" stroke-width=".06" />
        <text y="-1.15" text-anchor="middle" :fill="color(ship.username)" font-size=".65">{{ ship.ship_id }}</text>
      </g>
    </svg>
    <span class="map-label">Координатная сетка</span>
  </div>
</template>
