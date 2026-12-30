<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue';
import ArenaMap from './ArenaMap.vue';
import { request, gamePath } from './api';
import { createPilot, planFlight, recordFlightAction } from './pilot';

const gameId = ref(new URLSearchParams(location.search).get('game') || 'match-42');
const snapshot = ref(null);
const ready = ref(false);
const workers = ref(0);
const user = ref('player1');
const shipId = ref('');
const speed = ref(2);
const angle = ref(0);
const turn = ref(45);
const logs = ref([]);
const selectedLog = ref(null);
const showCreate = ref(false);
const newId = ref('');
const participants = ref('player1, player2');
const fleetSize = ref(1);
const rules = ref('');
const autoTick = ref(true);
const aiRunning = ref(false);
const formError = ref('');
const showDiagnostics = ref(false);
const players = computed(() => [...new Set((snapshot.value?.ships || []).map(s => s.username))]);
const ships = computed(() => (snapshot.value?.ships || []).filter(s => s.username === user.value));
let timer, healthTimer, polling = false, aiTimer, aiGeneration = 0, disposed = false;
const pilots = new Map();
const nextCommand = new Map();
const lastAction = new Map();

function log(title, detail, ok = true) {
  const entry = { title, detail, ok, time: new Date().toLocaleTimeString() };
  logs.value.unshift(entry);
  logs.value = logs.value.slice(0, 100);
}
async function poll() {
  if (polling) return;
  polling = true;
  const id = gameId.value;
  try {
    const state = await request(gamePath(id));
    if (id !== gameId.value || disposed) return;
    snapshot.value = state;
    if (!players.value.includes(user.value)) user.value = players.value[0] || 'player1';
    if (!ships.value.some(s => s.ship_id === shipId.value)) shipId.value = ships.value[0]?.ship_id || '';
    if (state.status === 'finished') stopAi();
  } catch {
    if (snapshot.value?.game_id !== id) snapshot.value = null;
  } finally { polling = false; }
}
async function checkHealth() {
  try {
    const health = await request('/ready');
    ready.value = health.status === 'ready';
    workers.value = health.worker_count || 0;
  } catch { ready.value = false; }
}
async function action(path, body = {}, label = 'Операция') {
  try {
    const data = await request(path, body);
    log(label, data);
    await poll();
    return data;
  } catch (error) { log(label, error.message, false); return null; }
}
async function command(type, args = {}, username = user.value, selected = shipId.value, silent = false) {
  const payload = {
    username: snapshot.value?.user_keys?.[username] || username,
    game_id: snapshot.value?.game_key || gameId.value,
    command: { type, args: { ...args, ...(selected ? { ship_id: selected } : {}) } }
  };
  try {
    const response = await request('/command', payload);
    if (!silent) log(`${username} · ${type}`, response);
  } catch (error) { log(`${username} · ${type}`, error.message, false); }
}
function velocity() { return { speed: Number(speed.value), angle: Number(angle.value) }; }
function rotate(sign) { return command('Rotate', { delta: sign * Math.round(Math.abs(Number(turn.value)) / 45) }); }
async function reset() { stopAi(); await action(gamePath(gameId.value) + '/reset', { auto_tick: true }, 'Сброс арены'); }
async function toggleTicks() {
  await action(gamePath(gameId.value) + '/simulation/' + (snapshot.value?.auto_tick ? 'stop' : 'start'), {}, 'Автотики');
}
async function createGame() {
  formError.value = '';
  if (rules.value.trim()) {
    try { JSON.parse(rules.value); }
    catch (error) { formError.value = 'Некорректный JSON: ' + error.message; return; }
  }
  const body = {
    participants: participants.value.split(',').map(p => p.trim()).filter(Boolean),
    auto_tick: autoTick.value, arena_spawn: true, fleet_size: Number(fleetSize.value)
  };
  if (newId.value.trim()) body.game_id = newId.value.trim();
  if (rules.value.trim()) body.rules = rules.value;
  const result = await action('/games', body, 'Создание игры');
  if (result?.game_id) {
    stopAi(); gameId.value = result.game_id; snapshot.value = null; showCreate.value = false; await poll();
  }
}
async function loadRules(event) {
  const file = event.target.files[0];
  if (file) rules.value = await file.text();
}
function rulesTemplate() {
  rules.value = JSON.stringify({
    tick: { interval_ms: 120 },
    arena: { half_width: 22, half_height: 14 },
    ship: { initial_hp: 100, fire_cooldown_ticks: 3 },
    projectile: { speed: 3, damage: 20, ttl_ticks: 20 },
    fuel: { enabled: true, initial: 30, burn_per_move: 2 },
    ship_collision_damage: 10
  }, null, 2);
}
async function diagnose(kind) {
  const payload = {
    username: kind === 'outsider' ? 'outsider' : user.value,
    game_id: kind === 'missing' ? 'missing-game' : gameId.value,
    command: { type: kind === 'unknown' ? 'Teleport' : 'Start', args: {} }
  };
  if (kind === 'strict') payload.extra = 1;
  try { await request('/command', payload); log('Проверка API · ' + kind, 'Запрос принят'); }
  catch (error) { log('Проверка API · ' + kind, error.message, false); }
}
function stopAi() {
  aiRunning.value = false;
  aiGeneration++;
  clearTimeout(aiTimer);
  pilots.clear();
  nextCommand.clear();
  lastAction.clear();
}
async function aiStep(generation) {
  if (!aiRunning.value || generation !== aiGeneration) return;
  const state = snapshot.value;
  if (state?.status === 'finished') return stopAi();
  const candidates = new Map();
  const now = performance.now();
  for (const [index, ship] of (state?.ships || []).entries()) {
    if (!ship.is_alive) continue;
    if (!pilots.has(ship.ship_id)) pilots.set(ship.ship_id, createPilot(index));
    const pilot = pilots.get(ship.ship_id);
    const actions = planFlight(ship, state, pilot, now);
    for (const [type, args] of actions) {
      const key = ship.ship_id + ':' + type;
      const list = candidates.get(ship.username) || [];
      list.push({ ship, pilot, type, args, key, time: lastAction.get(key) ?? -Infinity });
      candidates.set(ship.username, list);
    }
  }
  // The server allows two commands per second per player. Share that budget
  // across ships and actions, favoring the least recently served action.
  await Promise.all([...candidates].map(async ([username, list]) => {
    if (now < (nextCommand.get(username) || 0) || generation !== aiGeneration) return;
    const selected = list.reduce((best, item) => item.time < best.time ? item : best);
    nextCommand.set(username, now + 550);
    lastAction.set(selected.key, now);
    recordFlightAction(selected.pilot, selected.type, now);
    await command(selected.type, selected.args, username, selected.ship.ship_id, true);
  }));
  if (aiRunning.value && generation === aiGeneration) aiTimer = setTimeout(() => aiStep(generation), 120);
}
async function startAi() {
  stopAi();
  await reset();
  aiRunning.value = true;
  aiStepTimer();
}
function aiStepTimer() {
  const generation = aiGeneration;
  aiTimer = setTimeout(() => aiStep(generation), 150);
}
onMounted(() => {
  checkHealth(); poll();
  timer = setInterval(poll, 100);
  healthTimer = setInterval(checkHealth, 3000);
});
onUnmounted(() => { disposed = true; clearInterval(timer); clearInterval(healthTimer); stopAi(); });
</script>

<template>
  <div class="shell">
    <header class="topbar">
      <a class="wordmark" href="/"><span class="logo">S</span> SpaceBattle</a>
      <nav><a class="active" href="/">Арена</a><a href="/admin.html">Администрирование</a></nav>
      <span class="connection"><i :class="{ online: ready }"></i>{{ ready ? 'Сервер подключён' : 'Нет соединения' }}</span>
    </header>
    <main class="workspace">
      <div class="page-heading">
        <div><p class="eyebrow">Игровой сервер</p><h1>Космическая арена</h1><p class="subtitle">Наблюдение за матчем и управление кораблями</p></div>
        <button @click="showCreate = !showCreate">{{ showCreate ? 'Закрыть форму' : 'Создать игру' }}</button>
      </div>
      <section v-if="showCreate" class="surface create-form">
        <h2>Новая игра</h2>
        <form @submit.prevent="createGame">
          <div class="form-grid">
            <label>Идентификатор<input v-model="newId" placeholder="Автоматически"></label>
            <label>Участники<input v-model="participants" required></label>
            <label>Кораблей на игрока<input v-model.number="fleetSize" type="number" min="1" max="8"></label>
          </div>
          <label>Правила JSON<textarea v-model="rules" rows="4" placeholder="По умолчанию"></textarea></label>
          <label>Загрузить файл правил<input type="file" accept=".json,.txt" @change="loadRules"></label>
          <button type="button" @click="rulesTemplate">Шаблон правил</button>
          <p v-if="formError" class="bad">{{ formError }}</p>
          <label class="check"><input v-model="autoTick" type="checkbox"> Автотики</label>
          <button class="primary">Создать</button>
        </form>
      </section>
      <div class="dashboard">
        <section class="surface map-panel">
          <div class="section-head"><div><p class="eyebrow">Наблюдение</p><h2>Поле боя</h2></div><span class="tag">{{ snapshot?.status === 'finished' ? 'Завершён' : 'Матч' }}</span></div>
          <ArenaMap :snapshot="snapshot" />
          <div class="map-footer">
            <label>Матч<input v-model.lazy="gameId" @change="snapshot = null; poll()"></label>
            <div class="stat"><small>Тик</small><strong>{{ snapshot?.tick ?? '—' }}</strong></div>
            <div class="stat"><small>Режим</small><strong>{{ snapshot?.auto_tick ? 'Авто' : 'Ручной' }}</strong></div>
          </div>
          <div class="actions"><button @click="reset">Сбросить</button><button @click="toggleTicks">{{ snapshot?.auto_tick ? 'Пауза' : 'Автотики' }}</button><button @click="action(gamePath(gameId) + '/tick', {}, 'Следующий тик')">+1 тик</button></div>
          <div class="map-fleet">
            <div v-for="s in snapshot?.ships || []" :key="s.ship_id" class="ship-tile">
              <strong>{{ s.ship_id }}</strong>
              <small>Здоровье {{ s.hp }} / {{ s.max_hp }}</small>
              <div class="health-track"><span :style="{ width: (100 * s.hp / Math.max(1, s.max_hp)) + '%' }"></span></div>
              <template v-if="s.fuel != null && s.max_fuel != null">
                <small>Топливо {{ s.fuel }} / {{ s.max_fuel }}</small>
                <div class="health-track fuel-track"><span :style="{ width: (100 * s.fuel / Math.max(1, s.max_fuel)) + '%' }"></span></div>
              </template>
              <small v-else>Топливо не используется</small>
            </div>
          </div>
          <p v-if="snapshot?.status === 'finished'" class="notice">{{ snapshot.winner ? 'Победитель: ' + snapshot.winner : 'Ничья' }}</p>
        </section>
        <aside class="side-stack">
          <section class="surface">
            <p class="eyebrow">Автоматизация</p><h2>Дуэль ИИ</h2>
            <p class="subtitle">Два агента управляют кораблями в текущем матче.</p>
            <div class="actions"><button class="primary" :disabled="aiRunning" @click="startAi">Запустить дуэль</button><button :disabled="!aiRunning" @click="stopAi">Стоп</button></div>
          </section>
          <section class="surface">
            <p class="eyebrow">Ручной режим</p><h2>Управление</h2>
            <div class="form-grid two">
              <label>Игрок<select v-model="user" @change="shipId = ships[0]?.ship_id || ''"><option v-for="p in players" :key="p">{{ p }}</option><option v-if="!players.length" value="player1">player1</option></select></label>
              <label>Корабль<select v-model="shipId"><option v-for="s in ships" :key="s.ship_id" :value="s.ship_id">{{ s.ship_id }}</option></select></label>
              <label>Скорость<input v-model.number="speed" type="number" min="0"></label>
              <label>Направление, °<input v-model.number="angle" type="number"></label>
              <label>Поворот, °<input v-model.number="turn" type="number" step="45"></label>
            </div>
            <div class="actions command-actions">
              <button class="primary" @click="command('Thrust', velocity())">Тяга</button>
              <button @click="command('Move', velocity())">Движение</button>
              <button @click="rotate(1)">↶ Поворот</button><button @click="rotate(-1)">↷ Поворот</button>
              <button class="accent" @click="command('Fire')">Огонь</button><button @click="command('Stop')">Стоп</button>
            </div>
          </section>
        </aside>
      </div>
      <section class="surface fleet-panel">
        <div class="section-head"><h2>Флот</h2><span class="tag">{{ snapshot?.ships?.length || 0 }} кораблей</span></div>
        <div class="fleet-grid">
          <article v-for="s in snapshot?.ships || []" :key="s.ship_id" class="ship-tile">
            <strong>{{ s.ship_id }}</strong><small>{{ s.username }} · {{ s.is_alive ? 'В строю' : 'Уничтожен' }}</small>
            <div class="health-track"><span :style="{ width: (100 * s.hp / Math.max(1, s.max_hp)) + '%' }"></span></div>
            <small>{{ s.hp }} / {{ s.max_hp }} HP · Очки {{ s.score }}</small>
            <small v-if="s.fuel != null">Топливо {{ s.fuel }} / {{ s.max_fuel }}</small>
          </article>
        </div>
      </section>
      <section class="surface">
        <div class="section-head"><h2>Журнал команд</h2><button @click="logs = []; selectedLog = null">Очистить</button></div>
        <div v-if="!logs.length" class="empty">Команды появятся после выполнения.</div>
        <button v-for="(entry, i) in logs" :key="i" class="log-row" @click="selectedLog = selectedLog === entry ? null : entry">
          <span :class="entry.ok ? 'good' : 'bad'">{{ entry.ok ? 'OK' : 'Ошибка' }}</span> {{ entry.title }} <small>{{ entry.time }}</small>
          <pre v-if="selectedLog === entry">{{ JSON.stringify(entry.detail, null, 2) }}</pre>
        </button>
      </section>
      <section class="surface">
        <button @click="showDiagnostics = !showDiagnostics">Проверка API</button>
        <div v-if="showDiagnostics" class="actions">
          <button @click="diagnose('strict')">Лишнее поле</button>
          <button @click="diagnose('outsider')">Чужой игрок</button>
          <button @click="diagnose('missing')">Нет игры</button>
          <button @click="diagnose('unknown')">Неизвестная команда</button>
        </div>
      </section>
      <p class="footer">SpaceBattle · {{ workers || '—' }} воркеров</p>
    </main>
  </div>
</template>
