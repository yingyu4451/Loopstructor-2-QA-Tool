<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { BugPlay, Crosshair, Plus, Search, Settings, Trash2 } from '../icons'
import { useAppStore } from '../stores/app'
import type { CatalogItem, SpawnPointDraft } from '../types'
import { usePageSearch } from '../composables/usePageSearch'
import VirtualCatalogGrid from '../components/VirtualCatalogGrid.vue'

const store = useAppStore()
const createId = () => crypto.randomUUID()
const search = usePageSearch('enemy')
const selected = computed(() => {
  const id = store.spawnSelectedEnemyId
  return id ? store.catalogItems('enemies').find((item) => item.id === id) : undefined
})
const draft = store.spawnDraft
const points = computed(() => store.spawnDraft.points)
const showAttributes = ref(false)
const captureState = computed(() => store.cheatState?.spawnPointCapture ?? {})
const enemies = computed(() => {
  const term = search.value.trim().toLocaleLowerCase()
  return store.catalogItems('enemies').filter((item) => !term || [item.name, item.enumName, item.id].join(' ').toLocaleLowerCase().includes(term))
})
function isFiniteCoordinate(value: number | '') {
  return typeof value === 'number' && Number.isFinite(value)
}
function isUsablePoint(point: SpawnPointDraft) {
  if (point.pointId) return true
  return isFiniteCoordinate(point.x) && isFiniteCoordinate(point.y) && isFiniteCoordinate(point.z)
}
const usablePoints = computed(() => points.value.filter(isUsablePoint))
const overrideCount = computed(() => {
  const values = [draft.overrides.health, draft.overrides.moveSpeed, draft.overrides.generalAttackDamage, draft.overrides.attackRange]
  return values.filter((value) => typeof value === 'number' && Number.isFinite(value)).length
})
function previewPoints() {
  return usablePoints.value.map(({ x, y, z }) => ({ x: Number(x), y: Number(y), z: Number(z) }))
}
async function syncSpawnPointOverlay() {
  if (!store.connected) return
  try {
    await store.command('cheat.setSpawnPointOverlay', {
      visible: draft.showSpawnPoints,
      points: draft.showSpawnPoints ? previewPoints() : [],
    }, false)
  } catch {
    // 连接刚断开时忽略；下一次连接会重新同步。
  }
}
function clearOverrides() {
  draft.overrides.health = ''
  draft.overrides.moveSpeed = ''
  draft.overrides.generalAttackDamage = ''
  draft.overrides.attackRange = ''
}
function addPoint() {
  points.value.push({ id: createId(), pointId: '', x: '', y: '', z: '' })
}
async function capture() {
  const armed = captureState.value.state === 'armed'
  if (await store.command('cheat.setSpawnPointCapture', { enabled: !armed })) await store.refreshState(true)
}
function syncCapturedPoints(capture: Record<string, any>) {
  const incoming = Array.isArray(capture.points) ? capture.points : []
  const manual = points.value.filter((point) => !point.pointId)
  const existing = new Map(points.value.filter((point) => point.pointId).map((point) => [point.pointId, point]))
  const captured = incoming.map((point: any): SpawnPointDraft => {
    const pointId = String(point.pointId || point.id || '')
    // 已同步过的点保留用户手改的坐标，避免刷新状态或重进页面时回到游戏原始位置。
    const previous = existing.get(pointId)
    return {
      id: previous?.id ?? `captured-${pointId}`,
      pointId,
      x: previous ? previous.x : Number(point.x || 0),
      y: previous ? previous.y : Number(point.y || 0),
      z: previous ? previous.z : Number(point.z || 0),
    }
  }).filter((point: SpawnPointDraft) => point.pointId)
  store.spawnDraft.points = [...manual, ...captured]
}
function selectEnemy(item: CatalogItem) {
  store.spawnSelectedEnemyId = item.id
}
async function removePoint(point: SpawnPointDraft) {
  if (point.pointId) {
    if (!await store.command('cheat.removeSpawnPoint', { pointId: point.pointId })) return
    await store.refreshState(true)
  } else store.spawnDraft.points = store.spawnDraft.points.filter((item) => item.id !== point.id)
}
async function clearPoints() {
  if (points.value.some((point) => point.pointId) && !await store.command('cheat.clearSpawnPoints')) return
  store.spawnDraft.points = []
  await store.refreshState(true)
}
async function spawn() {
  if (!selected.value) return
  const usable = usablePoints.value
  if (usable.length === 0) return
  showAttributes.value = false
  const pointIds = usable.filter((point) => point.pointId).map((point) => point.pointId)
  const attributeOverrides: Record<string, number> = {}
  const overrides: Array<[string, number | '']> = [
    ['health', draft.overrides.health],
    ['moveSpeed', draft.overrides.moveSpeed],
    ['generalAttackDamage', draft.overrides.generalAttackDamage],
    ['attackRange', draft.overrides.attackRange],
  ]
  for (const [id, value] of overrides) {
    if (typeof value === 'number' && Number.isFinite(value)) attributeOverrides[id] = value
  }
  await store.command('cheat.spawnEnemy', {
    enemyId: selected.value.id,
    enumName: selected.value.enumName,
    levelMode: draft.followLevel ? 'current' : 'custom',
    useCurrentLevel: draft.followLevel,
    ...(draft.followLevel ? {} : { level: draft.level }),
    count: draft.count,
    spawnRadius: draft.radius,
    pointIds,
    points: usable.map(({ pointId, x, y, z }) => ({ pointId: pointId || undefined, x: Number(x), y: Number(y), z: Number(z) })),
    ...(Object.keys(attributeOverrides).length > 0 ? { attributeOverrides } : {}),
  })
}
let capturePoll: number | undefined
const overlaySyncDelayMs = 300
let overlaySyncTimer: number | undefined
function cancelScheduledOverlaySync() {
  if (overlaySyncTimer === undefined) return
  window.clearTimeout(overlaySyncTimer)
  overlaySyncTimer = undefined
}
function scheduleOverlaySync() {
  cancelScheduledOverlaySync()
  if (!draft.showSpawnPoints) return
  overlaySyncTimer = window.setTimeout(() => {
    overlaySyncTimer = undefined
    if (!draft.showSpawnPoints) return
    void syncSpawnPointOverlay()
  }, overlaySyncDelayMs)
}
function handleSpawnPointVisibilityChange() {
  cancelScheduledOverlaySync()
  void syncSpawnPointOverlay()
}
watch(captureState, (capture) => syncCapturedPoints(capture), { deep: true, immediate: true })
watch(usablePoints, scheduleOverlaySync, { deep: true })
watch(() => store.connected, (connected) => {
  if (!connected || !draft.showSpawnPoints) return
  cancelScheduledOverlaySync()
  void syncSpawnPointOverlay()
})
onMounted(() => {
  if (draft.showSpawnPoints) void syncSpawnPointOverlay()
  capturePoll = window.setInterval(() => {
    if (captureState.value.state === 'armed') void store.refreshState(true)
  }, 750)
})
onBeforeUnmount(() => {
  cancelScheduledOverlaySync()
  if (capturePoll) window.clearInterval(capturePoll)
  if (captureState.value.state === 'armed') void store.command('cheat.setSpawnPointCapture', { enabled: false }, false)
  if (store.connected) void store.command('cheat.setSpawnPointOverlay', { visible: false }, false)
})
</script>

<template>
  <div class="spawn-workspace" :class="{ mutationLocked: store.writeLocked }">
    <section class="card spawn-catalog mechanical-section">
      <label class="input input-bordered search-box"><Search :size="17" /><input v-model="search" name="enemy-search" autocomplete="off" aria-label="搜索敌人" placeholder="搜索敌人中文名或枚举…" /></label>
      <VirtualCatalogGrid :items="enemies" :selected-ids="selected ? [selected.id] : []" :disabled="store.writeLocked" :search-term="search" @invoke="(_button, item) => selectEnemy(item)" />
    </section>
    <section class="card spawn-editor mechanical-section">
      <header class="section-heading"><div><h2>生成敌人</h2><p>{{ selected?.name || selected?.enumName || '先从左侧选择敌人' }}</p></div></header>
      <div class="form-grid two-columns">
        <label class="switch-line">跟随当前关卡<input v-model="draft.followLevel" class="checkbox checkbox-success" name="follow-current-level" type="checkbox" /></label>
        <label>自定义等级<input v-model.number="draft.level" class="input input-bordered" name="spawn-level" autocomplete="off" type="number" inputmode="numeric" min="1" max="200" :disabled="draft.followLevel" /></label>
        <label>数量<input v-model.number="draft.count" class="input input-bordered" name="spawn-count" autocomplete="off" type="number" inputmode="numeric" min="1" max="100" /></label>
        <label>散布半径<input v-model.number="draft.radius" class="input input-bordered" name="spawn-radius" autocomplete="off" type="number" inputmode="decimal" min="0" step="0.5" /></label>
      </div>
      <div class="spawn-point-heading"><div><h3>生成位置</h3><small>{{ captureState.message || (points.length === 0 ? '还没有生成位置：添加位置或按住左 Alt 在游戏内选点。' : '手工输入，或按住左 Alt 在游戏内选点。') }}</small></div><div class="action-bar"><label class="switch-line spawn-overlay-switch" title="在游戏画面中显示所有生成位置"><span>显示位置</span><input v-model="draft.showSpawnPoints" class="checkbox checkbox-success" name="show-spawn-points" type="checkbox" :disabled="!store.connected" @change="handleSpawnPointVisibilityChange" /></label><button class="btn btn-outline btn-sm button secondary compact" :disabled="!store.connected" @click="capture"><Crosshair :size="16" />{{ captureState.state === 'armed' ? '取消选点' : '游戏内选点' }}</button><button class="btn btn-square btn-error btn-sm icon-button danger-icon" aria-label="清空生成点" :disabled="points.length === 0" @click="clearPoints"><Trash2 :size="16" /></button></div></div>
      <div class="spawn-point-list">
        <div v-for="point in points" :key="point.id" class="coordinate-row">
          <input v-model.number="point.x" type="number" step="0.1" placeholder="X" aria-label="X 坐标" />
          <input v-model.number="point.y" type="number" step="0.1" placeholder="Y" aria-label="Y 坐标" />
          <input v-model.number="point.z" type="number" step="0.1" placeholder="Z" aria-label="Z 坐标" />
          <button class="btn btn-square btn-error btn-sm icon-button danger-icon" aria-label="删除生成点" @click="removePoint(point)"><Trash2 :size="16" /></button>
        </div>
      </div>
      <div class="action-bar between">
        <div class="spawn-left-actions">
          <button class="btn btn-outline btn-sm button secondary compact" @click="addPoint"><Plus :size="16" />添加位置</button>
          <div class="spawn-attribute-anchor">
            <button class="btn btn-outline btn-sm button secondary compact" type="button" :aria-expanded="showAttributes" aria-controls="spawn-attribute-popover" @click="showAttributes = !showAttributes">
              <Settings :size="16" />生成属性<span v-if="overrideCount > 0" class="spawn-attribute-count">{{ overrideCount }}</span>
            </button>
            <div v-if="showAttributes" id="spawn-attribute-popover" class="spawn-attribute-popover" role="dialog" aria-label="生成属性">
              <div class="form-grid two-columns">
                <label>最大生命<input v-model.number="draft.overrides.health" class="input input-bordered" name="spawn-health" autocomplete="off" type="number" inputmode="decimal" min="1" step="1" placeholder="默认" /></label>
                <label>移动速度<input v-model.number="draft.overrides.moveSpeed" class="input input-bordered" name="spawn-move-speed" autocomplete="off" type="number" inputmode="decimal" step="0.1" placeholder="默认" /></label>
                <label>攻击力<input v-model.number="draft.overrides.generalAttackDamage" class="input input-bordered" name="spawn-attack-damage" autocomplete="off" type="number" inputmode="decimal" step="0.1" placeholder="默认" /></label>
                <label>攻击范围<input v-model.number="draft.overrides.attackRange" class="input input-bordered" name="spawn-attack-range" autocomplete="off" type="number" inputmode="decimal" step="0.1" placeholder="默认" /></label>
              </div>
              <div class="action-bar right">
                <button class="btn btn-ghost btn-xs button secondary compact" type="button" @click="clearOverrides">清空</button>
                <button class="btn btn-primary btn-xs button primary compact" type="button" @click="showAttributes = false">完成</button>
              </div>
            </div>
          </div>
        </div>
        <button class="btn btn-primary button primary" :disabled="!store.connected || !selected || usablePoints.length === 0 || store.writeLocked" @click="spawn"><BugPlay :size="18" />生成敌人</button>
      </div>
    </section>
  </div>
</template>
