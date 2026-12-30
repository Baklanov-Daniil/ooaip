<script setup>
import { ref, watch, onMounted, onUnmounted } from 'vue';
import { TickPlayback } from './tickPlayback';

const props = defineProps({ snapshot: Object, targetFps: { type: Number, default: 60 } });
const emit = defineEmits(['fps']);
const canvas = ref(null);
const palette = ['#55d8ed', '#ffbc65', '#c4a4ff', '#81e4a4'];
const playback = new TickPlayback();
let frame = 0, observer, context, width = 0, height = 0, scale = 1;
let background, backgroundKey = '';
let lastDraw = 0, measureStart = 0, drawnFrames = 0;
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
  const previous = playback.samples.at(-1)?.state;
  if (!state || (previous && (previous.game_id !== state.game_id || state.tick < previous.tick))) trails.clear();
  playback.push(state, performance.now());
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
  const frame = playback.frame(now);
  if (!frame) return null;
  const { before, after, t, latest } = frame;
  return {
    ...latest,
    ships: blendObjects(before.ships, after.ships, 'ship_id', t, true),
    projectiles: blendObjects(before.projectiles, after.projectiles, 'id', t, false)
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
function drawHud(ship, tint) {
  const hasFuel = ship.fuel != null && ship.max_fuel != null;
  const w = 88, h = hasFuel ? 37 : 27;
  const x = Math.max(2, Math.min(width - w - 2, width / 2 + ship.position[0] * scale - w / 2));
  const y = Math.max(2, height / 2 - ship.position[1] * scale - scale * 1.1 - h - 4);
  context.save();
  context.fillStyle = '#091522df';
  context.fillRect(x, y, w, h);
  context.font = '11px system-ui';
  context.textAlign = 'center';
  context.fillStyle = tint;
  context.fillText(ship.ship_id, x + w / 2, y + 11, w - 6);
  function bar(offset, label, value, max, color) {
    const ratio = Math.max(0, Math.min(1, value / Math.max(1, max)));
    context.font = '9px system-ui';
    context.textAlign = 'left';
    context.fillStyle = '#dce8f4';
    context.fillText(label, x + 3, y + offset + 7);
    context.fillStyle = '#304154';
    context.fillRect(x + 21, y + offset, w - 25, 6);
    context.fillStyle = color;
    context.fillRect(x + 21, y + offset, (w - 25) * ratio, 6);
  }
  bar(15, 'HP', ship.hp, ship.max_hp, '#55a4f5');
  if (hasFuel) bar(25, 'F', ship.fuel, ship.max_fuel, '#35c88b');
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
  const period = props.targetFps > 0 ? 1000 / props.targetFps : 0;
  if (period && lastDraw && now - lastDraw < period - .5) return;
  lastDraw = period && lastDraw && now - lastDraw < period * 2
    ? lastDraw + period
    : now;
  if (!measureStart) measureStart = now;
  drawnFrames++;
  if (now - measureStart >= 1000) {
    emit('fps', Math.round(drawnFrames * 1000 / (now - measureStart)));
    measureStart = now;
    drawnFrames = 0;
  }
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
      if (!trail.length || now - trail.at(-1).time >= 35) trail.push({ position: [...ship.position], time: now });
      while (trail.length && now - trail[0].time > 600) trail.shift();
      context.strokeStyle = tint + '55';
      context.lineWidth = .12;
      context.beginPath();
      trail.forEach(({ position: [x, y] }, i) => i ? context.lineTo(x, -y) : context.moveTo(x, -y));
      context.stroke();
    } else trail.length = 0;
    trails.set(ship.ship_id, trail);
    context.save();
    context.translate(ship.position[0], -ship.position[1]);
    drawShip(ship, tint, now);
    context.restore();
  }
  for (const id of trails.keys()) if (!active.has(id)) trails.delete(id);
  context.restore();
  for (const ship of state?.ships || []) drawHud(ship, colorFor(ship.username));
}
watch(() => props.targetFps, () => {
  lastDraw = 0;
  measureStart = 0;
  drawnFrames = 0;
});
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
