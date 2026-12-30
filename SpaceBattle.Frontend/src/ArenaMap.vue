<script setup>
import { ref, watch, onMounted, onUnmounted } from 'vue';

const props = defineProps({ snapshot: Object });
const canvas = ref(null);
const palette = ['#55d8ed', '#ffbc65', '#c4a4ff', '#81e4a4'];
const samples = [];
let frame = 0, observer, context, width = 0, height = 0, scale = 1;
let interval = 120, lastKey = '', game = '';
let background, backgroundKey = '';
const trails = new Map();
const stars = Array.from({ length: 180 }, (_, i) => ({
  x: ((i * 73 + 19) % 997) / 997,
  y: ((i * 173 + 47) % 991) / 991,
  radius: .4 + (i % 5) * .22
}));

function radians(angle) {
  const [n, d] = (angle || '0/1').split('/').map(Number);
  return d ? n / d * Math.PI * 2 : 0;
}
function angleBetween(a, b, t) {
  const delta = Math.atan2(Math.sin(b - a), Math.cos(b - a));
  return a + delta * t;
}
watch(() => props.snapshot, state => {
  if (!state) {
    samples.length = 0;
    trails.clear();
    lastKey = '';
    game = '';
    return;
  }
  const key = `${state.game_id}:${state.tick}:${state.version}`;
  if (key === lastKey) return;
  const now = performance.now();
  const previous = samples.at(-1);
  if (game !== state.game_id || (previous && state.tick < previous.state.tick)) {
    samples.length = 0;
    trails.clear();
  } else if (previous && state.tick !== previous.state.tick) {
    const elapsed = (now - previous.time) / Math.max(1, state.tick - previous.state.tick);
    interval = interval * .75 + Math.min(500, Math.max(50, elapsed)) * .25;
  }
  game = state.game_id;
  lastKey = key;
  samples.push({ time: now, state });
  if (samples.length > 12) samples.shift();
}, { immediate: true });

function blendObjects(before, after, key, t, ships) {
  const lookup = new Map((before || []).map(item => [item[key], item]));
  return (after || []).map(item => {
    const old = lookup.get(item[key]) || item;
    const position = item.position.map((value, i) => old.position[i] + (value - old.position[i]) * t);
    return { ...item, position, ...(ships ? { heading: angleBetween(radians(old.angle), radians(item.angle), t) } : {}) };
  });
}
function sceneAt(now) {
  if (!samples.length) return null;
  const newest = samples.at(-1);
  if (samples.length === 1) {
    return { ...newest.state, ships: newest.state.ships.map(s => ({ ...s, heading: radians(s.angle) })) };
  }
  // Render one update behind the server so uneven response times have room to interpolate.
  const time = now - Math.max(110, interval * 1.5);
  let a = samples[0], b = newest;
  for (let i = 1; i < samples.length; i++) {
    if (samples[i].time >= time) { a = samples[i - 1]; b = samples[i]; break; }
    a = samples[i];
  }
  const t = Math.max(0, Math.min(1, (time - a.time) / Math.max(1, b.time - a.time)));
  return {
    ...b.state,
    ships: blendObjects(a.state.ships, b.state.ships, 'ship_id', t, true),
    projectiles: blendObjects(a.state.projectiles, b.state.projectiles, 'id', t, false)
  };
}
function resize() {
  if (!canvas.value) return;
  const rect = canvas.value.getBoundingClientRect();
  width = rect.width;
  height = rect.height;
  const ratio = Math.min(2, window.devicePixelRatio || 1);
  canvas.value.width = Math.round(width * ratio);
  canvas.value.height = Math.round(height * ratio);
  context = canvas.value.getContext('2d');
  context.setTransform(ratio, 0, 0, ratio, 0, 0);
  backgroundKey = '';
}
function polygon(points, fill, stroke) {
  context.beginPath();
  points.forEach(([x, y], i) => i ? context.lineTo(x, y) : context.moveTo(x, y));
  context.closePath();
  context.fillStyle = fill;
  context.fill();
  if (stroke) { context.strokeStyle = stroke; context.lineWidth = .045; context.stroke(); }
}
function drawShip(ship, tint, now) {
  context.save();
  context.rotate(-ship.heading);
  if (!ship.is_alive) context.globalAlpha = .3;
  const moving = Math.hypot(...ship.velocity) > .1 && ship.is_alive;
  if (moving) {
    const flame = context.createLinearGradient(-2.1, 0, -.5, 0);
    flame.addColorStop(0, 'transparent');
    flame.addColorStop(.55, tint);
    flame.addColorStop(1, '#e8ffff');
    const flicker = .12 * Math.sin(now / 38);
    polygon([[-.65, -.22], [-1.9 - flicker, 0], [-.65, .22]], flame);
  }
  const metal = context.createLinearGradient(0, -.8, 0, .8);
  metal.addColorStop(0, '#aebfce');
  metal.addColorStop(.42, '#637c90');
  metal.addColorStop(.52, '#d6e0e7');
  metal.addColorStop(1, '#394b60');
  polygon([[1.25, 0], [.35, -.28], [-.5, -.8], [-.83, -.76], [-.62, -.22],
    [-.85, 0], [-.62, .22], [-.83, .76], [-.5, .8], [.35, .28]], metal, '#b8cbd7');
  polygon([[.7, 0], [-.48, -.28], [-.57, 0], [-.48, .28]], '#253b50', '#a8bdca');
  polygon([[.77, 0], [.22, -.15], [.05, 0], [.22, .15]], '#75cce4', '#d2f4ff');
  polygon([[-.45, -.67], [-.68, -.68], [-.46, -.39]], tint);
  polygon([[-.45, .67], [-.68, .68], [-.46, .39]], tint);
  context.fillStyle = tint;
  context.fillRect(-.79, -.12, .13, .24);
  context.restore();
}
function drawShot(shot, tint) {
  const [vx, vy] = shot.velocity || [1, 0];
  context.save();
  context.rotate(-Math.atan2(vy, vx));
  const glow = context.createLinearGradient(-1.25, 0, .3, 0);
  glow.addColorStop(0, 'transparent');
  glow.addColorStop(.65, tint);
  glow.addColorStop(1, '#ffffff');
  polygon([[.42, 0], [.05, -.13], [-1.25, 0], [.05, .13]], glow);
  context.restore();
}
function paintBackground(halfW, halfH) {
  const key = `${width}:${height}:${canvas.value.width}:${canvas.value.height}:${halfW}:${halfH}`;
  if (key === backgroundKey) return;
  backgroundKey = key;
  background = document.createElement('canvas');
  background.width = canvas.value.width;
  background.height = canvas.value.height;
  const bg = background.getContext('2d');
  bg.setTransform(background.width / width, 0, 0, background.height / height, 0, 0);
  bg.fillStyle = '#0a1422';
  bg.fillRect(0, 0, width, height);
  bg.fillStyle = '#b3cde2';
  for (const star of stars) {
    bg.globalAlpha = .18 + star.radius * .22;
    bg.beginPath();
    bg.arc(star.x * width, star.y * height, star.radius, 0, Math.PI * 2);
    bg.fill();
  }
  bg.globalAlpha = 1;
  bg.translate(width / 2, height / 2);
  bg.scale(scale, scale);
  bg.fillStyle = '#101e30';
  bg.fillRect(-halfW, -halfH, halfW * 2, halfH * 2);
  bg.strokeStyle = '#263d53';
  bg.lineWidth = .035;
  bg.beginPath();
  for (let x = -halfW; x <= halfW; x += 2) { bg.moveTo(x, -halfH); bg.lineTo(x, halfH); }
  for (let y = -halfH; y <= halfH; y += 2) { bg.moveTo(-halfW, y); bg.lineTo(halfW, y); }
  bg.stroke();
  bg.strokeStyle = '#557b93';
  bg.lineWidth = .1;
  bg.strokeRect(-halfW, -halfH, halfW * 2, halfH * 2);
}
function render(now) {
  frame = requestAnimationFrame(render);
  if (!context || width <= 32 || height <= 32) return;
  const state = sceneAt(now);
  const halfW = state?.arena?.half_width || 22;
  const halfH = state?.arena?.half_height || 14;
  scale = Math.min((width - 32) / (halfW * 2), (height - 32) / (halfH * 2));
  paintBackground(halfW, halfH);
  context.drawImage(background, 0, 0, width, height);
  context.save();
  context.translate(width / 2, height / 2);
  context.scale(scale, scale);
  const names = [...new Set((state?.ships || []).map(ship => ship.username))];
  const colorFor = name => palette[Math.max(0, names.indexOf(name)) % palette.length];
  for (const shot of state?.projectiles || []) {
    context.save();
    context.translate(shot.position[0], -shot.position[1]);
    drawShot(shot, colorFor(shot.owner));
    context.restore();
  }
  const active = new Set();
  for (const ship of state?.ships || []) {
    active.add(ship.ship_id);
    const tint = colorFor(ship.username);
    const trail = trails.get(ship.ship_id) || [];
    if (ship.is_alive && Math.hypot(...ship.velocity) > .1) {
      trail.push([...ship.position]);
      if (trail.length > 22) trail.shift();
      context.strokeStyle = tint + '55';
      context.lineWidth = .12;
      context.beginPath();
      trail.forEach(([x, y], i) => i ? context.lineTo(x, -y) : context.moveTo(x, -y));
      context.stroke();
    } else trail.length = 0;
    trails.set(ship.ship_id, trail);
    context.save();
    context.translate(ship.position[0], -ship.position[1]);
    drawShip(ship, tint, now);
    context.restore();
    context.fillStyle = tint;
    context.font = '.65px system-ui';
    context.textAlign = 'center';
    context.fillText(ship.ship_id, ship.position[0], -ship.position[1] - 1.2);
  }
  for (const id of trails.keys()) if (!active.has(id)) trails.delete(id);
  context.restore();
}
onMounted(() => {
  observer = new ResizeObserver(resize);
  observer.observe(canvas.value);
  resize();
  frame = requestAnimationFrame(render);
});
onUnmounted(() => { cancelAnimationFrame(frame); observer?.disconnect(); });
</script>

<template>
  <div class="map-frame">
    <canvas ref="canvas" class="arena-canvas" role="img" aria-label="Карта игровой арены"></canvas>
    <span class="map-label">Координатная сетка</span>
  </div>
</template>
