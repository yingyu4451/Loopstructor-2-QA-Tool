<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted } from 'vue'
import { Download, Gem, Search, Trash2 } from '../icons'
import { useAppStore } from '../stores/app'
import { useUiStore } from '../stores/ui'
import type { CatalogItem } from '../types'
import { usePageSearch } from '../composables/usePageSearch'
import CatalogPoolSwitch from '../components/CatalogPoolSwitch.vue'
import VirtualCatalogGrid from '../components/VirtualCatalogGrid.vue'

const store = useAppStore()
const ui = useUiStore()
const search = usePageSearch('relic')
const items = computed(() => {
  const term = search.value.trim().toLocaleLowerCase()
  return store.catalogItems('relics').filter((item) => !term || [item.name, item.enumName, item.id].join(' ').toLocaleLowerCase().includes(term))
})
const ownedIds = computed(() => (store.cheatState?.ownedRelics ?? []).filter((item: any) => Number(item.count || 0) > 0).map((item: any) => item.relicId || item.enumName || item.id))
async function toggle(button: 'left' | 'right', item: CatalogItem) {
  const command = button === 'right' ? 'cheat.removeRelic' : 'cheat.grantRelic'
  if (await store.command(command, { relicId: item.id })) await store.refreshState()
}
const task = computed(() => store.cheatState?.grantAllRelics)
const removal = computed(() => store.cheatState?.removeAllRelics)
let pollTimer: number | undefined

async function runBatch(command: 'cheat.grantAllRelics' | 'cheat.removeAllRelics') {
  if (command === 'cheat.removeAllRelics' && !(await ui.confirm({ title: '确认删除', message: '将删除已启用的全部遗物，且无法撤销。', confirmText: '删除', danger: true }))) return
  if (await store.command(command)) await store.refreshState(true)
}

onMounted(() => {
  pollTimer = window.setInterval(() => {
    if (task.value?.state === 'running' || removal.value?.state === 'running') void store.refreshState(true)
  }, 750)
})
onBeforeUnmount(() => { if (pollTimer) window.clearInterval(pollTimer) })
</script>

<template>
  <div class="card relic-workspace mechanical-section grid h-full min-h-0">
    <header class="section-heading">
      <div class="heading-with-icon"><Gem :size="21" /><div><h2>遗物目录</h2><p>左键启用，右键或 Delete 移除；悬停 1 秒读取游戏原始说明。</p></div></div>
      <div class="header-actions">
        <button class="btn btn-outline btn-sm button secondary compact" :disabled="store.writeLocked || !store.connected" @click="runBatch('cheat.grantAllRelics')"><Download :size="16" />全部获取</button>
        <button class="btn btn-error btn-sm button danger compact" :disabled="store.writeLocked || !store.connected" @click="runBatch('cheat.removeAllRelics')"><Trash2 :size="16" />全部删除</button>
      </div>
    </header>
    <div class="search-row">
      <label class="input input-bordered search-box"><Search :size="17" /><input v-model="search" name="relic-search" autocomplete="off" aria-label="搜索遗物" placeholder="搜索遗物中文名或枚举…" /></label>
      <CatalogPoolSwitch :disabled="store.writeLocked || !store.connected" />
    </div>
    <VirtualCatalogGrid :items="items" :selected-ids="ownedIds" :disabled="store.writeLocked || !store.connected" :search-term="search" @invoke="toggle" />
    <footer class="relic-footer">
      <span>{{ task?.state === 'running' ? task.message : removal?.state === 'running' ? removal.message : `已启用 ${ownedIds.length} / ${items.length}` }}</span>
      <progress v-if="task?.state === 'running'" class="progress progress-success" :value="task.processedCount" :max="task.totalCount" />
      <progress v-else-if="removal?.state === 'running'" class="progress progress-error" :value="removal.processedCount" :max="removal.totalCount" />
    </footer>
  </div>
</template>
