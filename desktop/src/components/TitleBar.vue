<script setup lang="ts">
import { computed } from 'vue'
import { Download, Minus, Square, X } from '../icons'
import managerLogo from '../../../assets/branding/manager-logo-256.png'
import { useAppStore } from '../stores/app'

const store = useAppStore()
const api = window.loopstructorDesktop
const props = defineProps<{ updaterMode?: boolean }>()
const appVersion = __APP_VERSION__
const connectionClass = computed(() => store.snapshot?.connection.trusted ? 'is-online' : 'is-waiting')
const statusText = computed(() => props.updaterMode
  ? '更新事务'
  : (store.cacheActive ? '离线浏览 · 缓存数据' : (store.snapshot?.connection.label ?? '正在启动 Host')))
const cacheTitle = computed(() => {
  const cache = store.dataCache
  if (!store.cacheActive || !cache) return undefined
  const date = cache.updatedAtUtc ? new Date(cache.updatedAtUtc) : undefined
  const when = date && !Number.isNaN(date.getTime()) ? date.toLocaleString('zh-CN', { hour12: false }) : ''
  const source = cache.sourceKind === 'editor' ? 'Unity 工程' : '游戏构建'
  const build = cache.buildLabel ? ` · ${cache.buildLabel}` : ''
  const root = cache.sourceRoot ? ` · ${cache.sourceRoot}` : ''
  return `离线浏览：显示上次缓存的数据${when ? `（${when}）` : ''}；来源：${source}${build}${root}。重新连接后会自动刷新。`
})

function systemMenu(event: MouseEvent) {
  api.showSystemMenu({ x: event.screenX, y: event.screenY })
}
</script>

<template>
  <header class="titlebar" @contextmenu.prevent="systemMenu">
    <div class="titlebar-brand">
      <img :src="managerLogo" alt="" width="42" height="42" class="brand-logo" fetchpriority="high" />
      <div>
        <strong translate="no">Loopstructor 2 QA Tool</strong>
        <span>v{{ store.snapshot?.version ?? appVersion }}</span>
      </div>
    </div>
    <div class="titlebar-status">
      <span class="signal-dot" :class="connectionClass" />
      <span class="status-copy" :title="cacheTitle">{{ statusText }}</span>
      <button
        v-if="store.snapshot?.update?.updateAvailable"
        v-tooltip="'点击安装更新'"
        class="update-chip"
        aria-label="安装可用更新"
        @click="store.installUpdate()"
      >
        <Download :size="14" /> v{{ store.snapshot.update.latestVersion }} 可用
      </button>
    </div>
    <div class="window-controls">
      <button v-tooltip="'最小化'" aria-label="最小化" @click="api.minimize()"><Minus :size="18" /></button>
      <button v-tooltip="'最大化或还原'" aria-label="最大化或还原" @click="api.toggleMaximize()"><Square :size="15" /></button>
      <button v-tooltip="'关闭'" class="close" aria-label="关闭" @click="api.close()"><X :size="18" /></button>
    </div>
  </header>
</template>
