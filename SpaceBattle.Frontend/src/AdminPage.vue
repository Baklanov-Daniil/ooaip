<script setup>
import { ref, onMounted, onUnmounted } from 'vue';
import { request, gamePath } from './api';

const state = ref(null);
const error = ref('');
const busy = ref(false);
const targets = ref({});
let timer, refreshing = false;
async function refresh() {
  if (refreshing) return;
  refreshing = true;
  try { state.value = await request('/admin/state'); error.value = ''; }
  catch (e) { error.value = e.message; }
  finally { refreshing = false; }
}
async function run(path, body = {}) {
  busy.value = true;
  try { await request(path, body); await refresh(); }
  catch (e) { error.value = e.message; }
  finally { busy.value = false; }
}
function worker(p) {
  const stopping = p.worker_state !== 'stopped';
  if (stopping && !confirm('Остановить воркер и перераспределить его игры?')) return;
  run(`/admin/workers/${p.index}/${stopping ? 'stop' : 'start'}`, stopping ? { confirm: true, game_action: 'auto' } : {});
}
function migrate(game) {
  const partition = targets.value[game.game_id];
  if (partition === undefined) return;
  run(`/admin/games/${encodeURIComponent(game.game_id)}/migrate`, { partition: Number(partition) });
}
function finish(game) {
  if (confirm('Завершить игру ' + game.game_id + '?')) run(`/admin/games/${encodeURIComponent(game.game_id)}/force-end`);
}
async function downloadDump() {
  try {
    const response = await fetch('/admin/dump', { method: 'POST' });
    if (!response.ok) throw new Error('HTTP ' + response.status);
    const url = URL.createObjectURL(await response.blob());
    const link = document.createElement('a');
    link.href = url; link.download = 'spacebattle-dump.json'; link.click();
    URL.revokeObjectURL(url);
  } catch (e) { error.value = e.message; }
}
async function restore(event) {
  const file = event.target.files[0];
  if (!file || !confirm('Восстановить игры из выбранного дампа?')) return;
  try {
    const response = await fetch('/admin/restore', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: await file.text()
    });
    if (!response.ok) throw new Error('HTTP ' + response.status);
    await refresh();
  } catch (e) { error.value = e.message; }
  finally { event.target.value = ''; }
}
onMounted(() => { refresh(); timer = setInterval(refresh, 1500); });
onUnmounted(() => clearInterval(timer));
</script>

<template>
  <div class="shell">
    <header class="topbar">
      <a class="wordmark" href="/"><span class="logo">S</span> SpaceBattle</a>
      <nav><a href="/">Арена</a><a class="active" href="/admin.html">Администрирование</a></nav>
      <span class="connection"><i :class="{ online: state?.ready && !error }"></i>{{ state?.ready && !error ? 'Сервер подключён' : 'Нет соединения' }}</span>
    </header>
    <main class="workspace">
      <div class="page-heading"><div><p class="eyebrow">Сервер</p><h1>Панель управления</h1><p class="subtitle">Воркеры, игровые сессии и обслуживание</p></div><button @click="refresh">Обновить</button></div>
      <p v-if="error" class="notice bad">{{ error }}</p>
      <div class="summary-grid">
        <div class="surface stat"><small>Состояние</small><strong>{{ state?.ready ? 'Готов' : 'Ожидание' }}</strong></div>
        <div class="surface stat"><small>Воркеры</small><strong>{{ state?.worker_count ?? '—' }}</strong></div>
        <div class="surface stat"><small>Игры</small><strong>{{ state?.games?.length ?? '—' }}</strong></div>
        <div class="surface stat"><small>Ёмкость очереди</small><strong>{{ state?.capacity_per_worker ?? '—' }}</strong></div>
      </div>
      <section class="surface">
        <h2>Воркеры</h2>
        <div class="worker-grid">
          <article v-for="p in state?.partitions || []" :key="p.index" class="ship-tile">
            <div class="section-head"><strong>W{{ p.index }}</strong><span class="tag">{{ p.worker_state }}</span></div>
            <small>Очередь {{ p.queue_depth }} / {{ p.queue_capacity }}</small>
            <div class="health-track"><span :style="{ width: Math.min(100, 100 * p.queue_depth / Math.max(1, p.queue_capacity)) + '%' }"></span></div>
            <small>Обработано {{ p.processed_total }} · {{ p.throughput.toFixed(1) }} / с</small>
            <button :disabled="busy" @click="worker(p)">{{ p.worker_state === 'stopped' ? 'Запустить' : 'Остановить' }}</button>
          </article>
        </div>
      </section>
      <section class="surface">
        <div class="section-head"><h2>Игровые сессии</h2><button class="primary" :disabled="busy" @click="run('/admin/games/create-default')">Создать игру</button></div>
        <div class="table-wrap">
          <table><thead><tr><th>Игра</th><th>Статус</th><th>Воркер</th><th>Тик</th><th>Действия</th></tr></thead>
            <tbody><tr v-for="g in state?.games || []" :key="g.game_id">
              <td><a :href="'/?game=' + encodeURIComponent(g.game_id)">{{ g.game_id }}</a></td><td>{{ g.status }}</td><td>W{{ g.partition }}</td><td>{{ g.tick }}</td>
              <td><div class="actions">
                <button :disabled="busy || g.status !== 'in_progress'" @click="run(gamePath(g.game_id) + '/simulation/' + (g.auto_tick ? 'stop' : 'start'))">{{ g.auto_tick ? 'Пауза' : 'Автотики' }}</button>
                <select v-model="targets[g.game_id]" aria-label="Целевой воркер"><option :value="undefined">Воркер</option><option v-for="p in state?.partitions || []" :key="p.index" :value="p.index" :disabled="p.index === g.partition || p.worker_state === 'stopped'">W{{ p.index }}</option></select>
                <button :disabled="busy || targets[g.game_id] === undefined" @click="migrate(g)">Перенести</button>
                <button class="accent" :disabled="busy || g.status !== 'in_progress'" @click="finish(g)">Завершить</button>
                <a :href="'/admin/games/' + encodeURIComponent(g.game_id) + '/log'">Лог</a>
              </div></td>
            </tr></tbody>
          </table>
          <p v-if="!state?.games?.length" class="empty">Игровых сессий пока нет.</p>
        </div>
      </section>
      <section class="surface"><h2>Обслуживание</h2><div class="actions">
        <button @click="downloadDump">Скачать дамп</button>
        <label class="file-label">Восстановить из дампа<input type="file" accept=".json,application/json" @change="restore"></label>
        <a class="button" href="/admin/log">Журнал сервера</a>
        <button class="accent" @click="() => { if (confirm('Остановить сервер?')) run('/admin/shutdown') }">Остановить сервер</button>
      </div></section>
    </main>
  </div>
</template>
