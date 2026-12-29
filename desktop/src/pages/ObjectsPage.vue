<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Bug, Plug, RefreshCw, Save, ScanSearch, Search, TrainFront, Trash2 } from '../icons'
import { useAppStore } from '../stores/app'
import EmptyState from '../components/EmptyState.vue'

type ObjectKind = 'vehicles' | 'enemies'
type LocationFilter = 'all' | 'field' | 'backpack'
type Row = Record<string, any>

const store = useAppStore()
const active = ref<ObjectKind>('vehicles')
const selectedKey = ref('')
const attributeId = ref('')
const attributeValue = ref(0)
const enchantmentId = ref('')
const enchantmentLevel = ref(1)
const locationFilter = ref<LocationFilter>('all')
const fetterFilter = ref('')
const levelFilter = ref(0)
const locationOptions: Array<{ value: LocationFilter; label: string }> = [
  { value: 'all', label: '全部' },
  { value: 'field', label: '场上' },
  { value: 'backpack', label: '背包' },
]

const rows = computed<Row[]>(() => active.value === 'vehicles' ? store.vehicles : store.enemies)
const selected = computed(() => rows.value.find((row) => rowKey(row) === selectedKey.value))
const attributes = computed(() => selected.value?.attributes ?? [])
const baseAttributes = computed(() => attributes.value.filter((item: Row) => !item.group))
const groupedAttributes = computed(() => {
  const groups = new Map<string, { id: string; label: string; items: Row[] }>()
  for (const item of attributes.value) {
    if (!item.group) continue
    const id = String(item.groupId || item.group)
    let group = groups.get(id)
    if (!group) {
      group = { id, label: String(item.groupLabel || '召唤物属性'), items: [] }
      groups.set(id, group)
    }
    group.items.push(item)
  }
  return [...groups.values()]
})
const enchantments = computed(() => store.catalogItems('enchantments'))
const catalogVehicles = computed(() => store.catalogItems('vehicles'))
const vehicleFetterOptions = computed(() => {
  const found = new Map<string, string>()
  for (const row of store.vehicles) {
    for (const fetter of rowFetters(row)) {
      if (fetter?.id && !found.has(fetter.id)) found.set(fetter.id, fetter.name || fetter.id)
    }
  }
  return [...found.entries()].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'))
})
const levelOptions = computed(() => [...new Set(store.vehicles
  .map((row) => Number(row.level))
  .filter((level) => Number.isFinite(level) && level > 0))].sort((a, b) => a - b))
const filteredRows = computed(() => {
  if (active.value !== 'vehicles') return rows.value
  return rows.value.filter((row) => {
    if (locationFilter.value === 'field' && isBackpackVehicle(row)) return false
    if (locationFilter.value === 'backpack' && !isBackpackVehicle(row)) return false
    if (fetterFilter.value && !rowFetters(row).some((fetter) => fetter.id === fetterFilter.value)) return false
    if (levelFilter.value > 0 && Number(row.level) !== levelFilter.value) return false
    return true
  })
})
const hasVehicleFilters = computed(() =>
  locationFilter.value !== 'all' || Boolean(fetterFilter.value) || levelFilter.value > 0)
const emptyState = computed(() => {
  if (rows.value.length === 0 && !store.connected) {
    return store.cacheActive
      ? { icon: active.value === 'vehicles' ? TrainFront : Bug, title: '缓存中没有对象', hint: '连接游戏后会自动更新缓存。' }
      : { icon: Plug, title: '等待选择游戏', hint: '选择游戏后读取当前场景对象。' }
  }
  if (active.value === 'vehicles' && hasVehicleFilters.value) {
    return { icon: Search, title: '没有匹配的战车', hint: '调整筛选条件。' }
  }
  return {
    icon: active.value === 'vehicles' ? TrainFront : Bug,
    title: active.value === 'vehicles' ? '还没有读取到战车' : '还没有读取到怪物',
    hint: '点击右上角刷新读取当前场景。',
  }
})

watch(selected, (row) => { if (row) syncEditor(row) })
watch(vehicleFetterOptions, (options) => {
  if (fetterFilter.value && !options.some((option) => option.id === fetterFilter.value)) fetterFilter.value = ''
})
watch(levelOptions, (options) => {
  if (levelFilter.value > 0 && !options.includes(levelFilter.value)) levelFilter.value = 0
})

function isBackpackVehicle(row: Row) {
  return row.isBackpack === true || (row.isBackpack == null && row.active === false)
}
function rowFetters(row: Row): Array<{ id: string; name?: string; iconDataUrl?: string }> {
  if (Array.isArray(row.initialFetters) && row.initialFetters.length > 0) return row.initialFetters
  const match = catalogVehicles.value.find((item) =>
    item.enumName === row.enumName || item.enumName === row.typeId || item.id === row.typeId || item.id === row.enumName)
  return match?.initialFetters ?? (Array.isArray(row.initialFetters) ? row.initialFetters : [])
}
function rowKey(row: Row) {
  if (active.value === 'vehicles') return String(row.vehicleId ?? row.instanceId ?? row.enumName ?? row.id ?? '')
  return String(row.runtimeId ?? row.instanceId ?? row.id ?? '')
}
function rowIcon(row: Row) {
  if (row.iconDataUrl) return row.iconDataUrl
  if (!row.iconBase64) return ''
  return row.iconBase64.startsWith('data:') ? row.iconBase64 : `data:image/png;base64,${row.iconBase64}`
}
function syncEditor(row: Row) {
  const attribute = row.attributes?.find((item: Row) => item.id === attributeId.value) ?? row.attributes?.[0]
  attributeId.value = attribute?.id ?? ''
  attributeValue.value = Number(attribute?.baseValue ?? attribute?.value ?? 0)
  const currentEnchantment = row.enchantments?.find((item: Row) => (item.id ?? item.enumName) === enchantmentId.value)
  const firstEnchantment = currentEnchantment ?? row.enchantments?.[0]
  enchantmentId.value = firstEnchantment?.id ?? firstEnchantment?.enumName ?? enchantments.value[0]?.id ?? ''
  enchantmentLevel.value = Number(firstEnchantment?.level ?? 1)
}

async function refresh() {
  if (active.value === 'vehicles') await store.refreshVehicles()
  else await store.refreshEnemies()
  if (!rows.value.some((row) => rowKey(row) === selectedKey.value)) selectedKey.value = ''
}
async function switchKind(kind: ObjectKind) {
  if (active.value === kind) return
  active.value = kind
  selectedKey.value = ''
  await refresh()
}
function selectRow(row: Row) {
  selectedKey.value = rowKey(row)
}
function selectAttribute() {
  const attribute = attributes.value.find((item: Row) => item.id === attributeId.value)
  attributeValue.value = Number(attribute?.baseValue ?? attribute?.value ?? 0)
}
async function modify() {
  if (!selected.value || !attributeId.value) return
  const command = active.value === 'vehicles' ? 'cheat.modifyVehicle' : 'cheat.modifyEnemy'
  const identity = active.value === 'vehicles'
    ? { vehicleId: selected.value.vehicleId || selected.value.runtimeId || selected.value.id }
    : { runtimeId: selected.value.runtimeId || selected.value.id }
  if (await store.command(command, { ...identity, attributeId: attributeId.value, value: attributeValue.value })) await refresh()
}
async function removeVehicle() {
  if (!selected.value) return
  if (await store.command('cheat.removeVehicle', { vehicleId: selected.value.vehicleId || selected.value.runtimeId })) await refresh()
}
async function setEnchantment() {
  if (!selected.value || !enchantmentId.value || active.value !== 'vehicles') return
  if (await store.command('cheat.setVehicleEnchantment', {
    vehicleId: selected.value.vehicleId || selected.value.runtimeId || selected.value.id,
    enchantmentId: enchantmentId.value,
    level: Math.max(0, Math.trunc(enchantmentLevel.value)),
  })) await refresh()
}
</script>

<template>
  <div class="objects-workspace">
    <section class="card entity-list mechanical-section">
      <div class="entity-list-head">
        <header class="section-heading compact-heading">
          <div class="tabs tabs-box segmented-control" role="group" aria-label="对象类型">
            <button type="button" class="tab" :class="{ active: active === 'vehicles' }" :aria-pressed="active === 'vehicles'" @click="switchKind('vehicles')"><TrainFront :size="16" />战车</button>
            <button type="button" class="tab" :class="{ active: active === 'enemies' }" :aria-pressed="active === 'enemies'" @click="switchKind('enemies')"><Bug :size="16" />怪物</button>
          </div>
          <button class="btn btn-square btn-ghost btn-sm icon-button" aria-label="刷新对象" :disabled="!store.connected" @click="refresh"><RefreshCw :size="17" /></button>
        </header>
        <div v-if="active === 'vehicles'" class="entity-filters">
          <div class="segmented-control" role="group" aria-label="战车位置筛选">
            <button
              v-for="option in locationOptions"
              :key="option.value"
              type="button"
              class="button compact"
              :class="{ active: locationFilter === option.value }"
              :aria-pressed="locationFilter === option.value"
              @click="locationFilter = option.value"
            >{{ option.label }}</button>
          </div>
          <select v-model="fetterFilter" class="select select-bordered" aria-label="按羁绊筛选" name="object-fetter-filter" autocomplete="off">
            <option value="">全部羁绊</option>
            <option v-for="fetter in vehicleFetterOptions" :key="fetter.id" :value="fetter.id">{{ fetter.name }}</option>
          </select>
          <select v-model.number="levelFilter" class="select select-bordered" aria-label="按等级筛选" name="object-level-filter" autocomplete="off">
            <option :value="0">全部等级</option>
            <option v-for="level in levelOptions" :key="level" :value="level">L{{ level }}</option>
          </select>
        </div>
      </div>
      <div class="entity-table" role="listbox">
        <button v-for="row in filteredRows" :key="rowKey(row)" type="button" :class="{ active: selected === row }" @click="selectRow(row)">
          <span class="entity-icon">
            <img v-if="rowIcon(row)" :src="rowIcon(row)" alt="" width="26" height="26" loading="lazy" />
            <TrainFront v-else-if="active === 'vehicles'" :size="18" />
            <Bug v-else :size="18" />
          </span>
          <span>
            <strong>{{ row.name || row.enumName || row.id }}</strong>
            <small>{{ active === 'vehicles' ? `${row.enumName || row.typeId || row.vehicleId || ''} · ${isBackpackVehicle(row) ? '背包' : '场上'}` : (row.enumName || row.runtimeId || row.vehicleId) }}</small>
          </span>
          <span>{{ row.health != null ? `${row.health} / ${row.maxHealth}` : row.level ? `L${row.level}` : '' }}</span>
        </button>
        <EmptyState
          v-if="filteredRows.length === 0"
          :icon="emptyState.icon"
          :title="emptyState.title"
          :hint="emptyState.hint"
        >
          <button v-if="!store.connected && rows.length === 0" class="btn btn-outline btn-sm button secondary compact" @click="store.setRoute('game')">去选择游戏</button>
        </EmptyState>
      </div>
    </section>
    <section class="card entity-editor mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div><h2>{{ selected?.name || '选择一个对象' }}</h2><p v-if="selected">{{ selected.enumName || selected.runtimeId }}</p></div></header>
      <template v-if="selected">
        <div class="entity-summary">
          <div><span>位置</span><strong>{{ selected.position ? `${selected.position.x} / ${selected.position.y} / ${selected.position.z}` : '-' }}</strong></div>
          <div><span>运行时 ID</span><strong>{{ selected.runtimeId || selected.vehicleId || '-' }}</strong></div>
        </div>
        <div class="form-grid two-columns">
          <label>属性<select v-model="attributeId" class="select select-bordered" name="attribute" autocomplete="off" @change="selectAttribute">
            <optgroup v-if="baseAttributes.length" :label="active === 'vehicles' ? '战车属性' : '怪物属性'">
              <option v-for="attribute in baseAttributes" :key="attribute.id" :value="attribute.id">{{ attribute.name || attribute.id }}</option>
            </optgroup>
            <optgroup v-for="group in groupedAttributes" :key="group.id" :label="group.label">
              <option v-for="attribute in group.items" :key="attribute.id" :value="attribute.id">{{ attribute.name || attribute.id }}</option>
            </optgroup>
          </select></label>
          <label>目标值<input v-model.number="attributeValue" class="input input-bordered" name="attribute-value" autocomplete="off" type="number" inputmode="decimal" step="0.1" /></label>
        </div>
        <div class="action-bar right">
          <button class="btn btn-primary button primary" :disabled="store.writeLocked || !attributeId || !store.connected" @click="modify"><Save :size="17" />应用修改</button>
          <button v-if="active === 'vehicles'" class="btn btn-error button danger" :disabled="store.writeLocked || !store.connected" @click="removeVehicle"><Trash2 :size="17" />删除战车</button>
        </div>
        <div v-if="active === 'vehicles'" class="enchantment-readout">
          <h3>当前附魔</h3>
          <div><span v-for="item in selected.enchantments || []" :key="item.id">{{ item.name || item.enumName || item.id }} · Lv.{{ item.level }}</span></div>
        </div>
        <div v-if="active === 'vehicles'" class="enchantment-editor">
          <label>附魔<select v-model="enchantmentId" class="select select-bordered" name="enchantment" autocomplete="off"><option v-for="item in enchantments" :key="item.id" :value="item.id">{{ item.name || item.enumName || item.id }} · {{ item.enumName || item.id }}</option></select></label>
          <label>层数（0 为删除）<input v-model.number="enchantmentLevel" class="input input-bordered" name="enchantment-level" autocomplete="off" type="number" inputmode="numeric" min="0" max="2147483647" /></label>
          <button class="btn btn-outline button secondary" :disabled="store.writeLocked || !enchantmentId || !store.connected" @click="setEnchantment"><Save :size="17" />设置附魔</button>
        </div>
      </template>
      <EmptyState v-else compact :icon="ScanSearch" title="尚未选择" hint="从左侧选择一个对象，读取后可修改属性与附魔。" />
    </section>
  </div>
</template>
