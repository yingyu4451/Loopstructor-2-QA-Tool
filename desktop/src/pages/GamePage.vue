<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { FolderOpen, Gamepad2, HeartOutline, MonitorCog, Play, Plug, PlugZap, RefreshCw, ShieldCheck, Trash2, Translate } from '../icons'
import { useAppStore } from '../stores/app'
import { useUiStore } from '../stores/ui'
import EmptyState from '../components/EmptyState.vue'
import type { GameLanguageOption, WishPanelOutcome } from '../types'

const store = useAppStore()
const ui = useUiStore()
const pluginState = computed(() => store.snapshot?.plugin?.state ?? 'notInstalled')
const pluginStateLabel = computed(() => ({
  enabled: '已启用', disabled: '已停用', incomplete: '需要修复', notInstalled: '未安装',
}[pluginState.value]))
const pluginDetail = computed(() => store.snapshot?.plugin?.detail || pluginStateLabel.value || '插件状态未知')
const editorProject = computed(() => store.snapshot?.editorProject)
const editorConnection = computed(() => store.snapshot?.editorConnection)
const editorInstances = computed(() => {
  const selected = editorProject.value?.path.toLowerCase()
  return (store.snapshot?.editorInstances ?? []).filter(instance => !selected || instance.projectPath.toLowerCase() === selected)
})
const gameLanguages = computed(() => store.gameLanguages)
const gameLanguage = computed(() => store.gameLanguage)
const gameLanguageChineseNames: Record<string, string> = {
  SimplifiedChinese: '简体中文',
  TraditionalChinese: '繁体中文',
  English: '英语',
  Japanese: '日语',
  Dutch: '荷兰语',
  French: '法语',
  German: '德语',
  Italian: '意大利语',
  Korean: '韩语',
  Polish: '波兰语',
  Portuguese: '葡萄牙语',
  Russian: '俄语',
  Spanish: '西班牙语',
  Swedish: '瑞典语',
  Turkish: '土耳其语',
}
function gameLanguageOptionLabel(language: GameLanguageOption) {
  const chineseName = gameLanguageChineseNames[language.name] || language.name || language.code || language.displayName
  return `${chineseName} - ${language.displayName}`
}
const gameLanguageLoading = ref(true)
const gameLanguageBusy = ref(false)
const gameLanguageSelection = ref<number | undefined>(undefined)
let queuedGameLanguage: GameLanguageOption | undefined
const gameLanguageDisabled = computed(() =>
  !store.connected || store.writeLocked || gameLanguageLoading.value)
const gameLanguageStatus = computed<{ label: string; className: string; title: string }>(() => {
  if (!store.connected) return { label: '未连接', className: '', title: '连接游戏后可切换游戏语言。' }
  if (store.writeLocked) return { label: '自动游玩中', className: 'warning', title: '停止自动游玩后才能切换游戏语言。' }
  if (gameLanguageLoading.value) return { label: '读取中', className: '', title: '正在读取游戏已启用的语言。' }
  if (gameLanguageBusy.value) return { label: '切换中', className: '', title: '正在切换游戏语言。' }
  if (store.gameLanguageError) return { label: '不可用', className: 'warning', title: store.gameLanguageError }
  if (gameLanguages.value.length === 0) return { label: '不可用', className: '', title: '当前游戏没有可切换的语言。' }
  return { label: '已同步', className: 'online', title: '当前语言已写入游戏设置。' }
})
const wishPanelDisabled = computed(() => !store.connected || store.writeLocked || ui.busy)
const wishPanelOutcome = ref<WishPanelOutcome>('none')
const wishPanelOutcomes: Array<{ value: WishPanelOutcome; label: string; title: string }> = [
  { value: 'none', label: '仅打开', title: '只打开愿望单，关闭后继续游戏。' },
  { value: 'win', label: '胜利', title: '打开愿望单，关闭后预览胜利结算。' },
  { value: 'lose', label: '失败', title: '打开愿望单，关闭后预览失败结算。' },
]
const wishPanelTitle = computed(() => {
  if (!store.connected) return '连接游戏后才能打开游戏内愿望单界面。'
  if (store.writeLocked) return '自动游玩运行或暂停期间不能打开愿望单界面。'
  if (wishPanelOutcome.value === 'win') return '打开愿望单，关闭后预览胜利结算。'
  if (wishPanelOutcome.value === 'lose') return '打开愿望单，关闭后预览失败结算。'
  return '在游戏内打开愿望单界面。'
})
let editorRefreshTimer: number | undefined

async function loadGameLanguages() {
  if (!store.connected) {
    gameLanguageLoading.value = false
    return
  }
  gameLanguageLoading.value = true
  try {
    await store.refreshGameLanguages()
  } finally {
    gameLanguageLoading.value = false
  }
}

async function chooseGameLanguage(language: GameLanguageOption) {
  if (gameLanguageDisabled.value) return
  gameLanguageSelection.value = language.value
  queuedGameLanguage = language
  if (gameLanguageBusy.value) return
  gameLanguageBusy.value = true
  try {
    while (queuedGameLanguage) {
      const next = queuedGameLanguage
      queuedGameLanguage = undefined
      if (!(await store.setGameLanguage(next.value))) {
        queuedGameLanguage = undefined
        break
      }
    }
  } finally {
    queuedGameLanguage = undefined
    gameLanguageBusy.value = false
    gameLanguageSelection.value = store.gameLanguage
  }
}

type LanguageChangeEventLike = { target: unknown }
type WheelEventLike = {
  currentTarget: unknown
  deltaY: number
  preventDefault: () => void
}
type WheelSelectLike = { disabled?: boolean }
type KeyboardShortcutEventLike = {
  key: string
  ctrlKey: boolean
  altKey: boolean
  metaKey: boolean
  shiftKey: boolean
  target: unknown
  preventDefault: () => void
}
type TextEntryTargetLike = { tagName?: string; isContentEditable?: boolean }

function onGameLanguageChange(event: LanguageChangeEventLike) {
  const target = event.target as { value?: string } | null
  if (!target) return
  const language = gameLanguages.value.find((item) => item.value === Number(target.value ?? ''))
  if (language) void chooseGameLanguage(language)
}

function stepGameLanguage(step: number) {
  if (gameLanguageDisabled.value || gameLanguages.value.length <= 1) return false
  const current = gameLanguageSelection.value ?? gameLanguage.value
  const index = gameLanguages.value.findIndex((language) => language.value === current)
  if (index < 0) return false
  const nextIndex = index + step
  if (nextIndex < 0 || nextIndex >= gameLanguages.value.length) return false
  void chooseGameLanguage(gameLanguages.value[nextIndex])
  return true
}

function cycleGameLanguageWheel(event: WheelEventLike) {
  const select = event.currentTarget as WheelSelectLike | null
  if (!select || select.disabled || event.deltaY === 0) return
  if (stepGameLanguage(event.deltaY > 0 ? 1 : -1)) event.preventDefault()
}

function isTextEntryTarget(target: unknown) {
  const element = target as TextEntryTargetLike | null
  return element?.tagName === 'INPUT' || element?.tagName === 'TEXTAREA' || element?.isContentEditable === true
}

function onGameLanguageShortcut(event: KeyboardShortcutEventLike) {
  if (!event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return
  if (ui.confirmDialog || ui.promptDialog) return
  if (gameLanguageDisabled.value || gameLanguages.value.length <= 1 || isTextEntryTarget(event.target)) return
  const key = event.key.toLowerCase()
  const step = key === 'a' ? -1 : key === 'd' ? 1 : 0
  if (step === 0) return
  event.preventDefault()
  stepGameLanguage(step)
}

async function openWishPanel() {
  if (wishPanelDisabled.value) return
  await store.openWishPanel(wishPanelOutcome.value)
}

onMounted(() => {
  void store.refreshEditorInstances()
  void loadGameLanguages()
  window.addEventListener('keydown', onGameLanguageShortcut)
  editorRefreshTimer = window.setInterval(() => void store.refreshEditorInstances(), 2000)
})
watch(() => store.connected, (connected) => {
  if (connected) void loadGameLanguages()
  else gameLanguageLoading.value = false
})
watch(gameLanguage, (value) => {
  if (!gameLanguageBusy.value) gameLanguageSelection.value = value
}, { immediate: true })
onBeforeUnmount(() => {
  window.removeEventListener('keydown', onGameLanguageShortcut)
  if (editorRefreshTimer) window.clearInterval(editorRefreshTimer)
})
</script>

<template>
  <div class="page-grid game-page grid min-h-0">
    <section class="mechanical-section card game-location">
      <header class="section-heading">
        <div class="heading-with-icon"><Gamepad2 :size="21" /><div><h2>游戏与插件</h2></div></div>
        <button class="btn btn-outline btn-sm button secondary compact" :disabled="ui.busy" @click="store.refreshConnection"><RefreshCw :size="16" />刷新连接</button>
      </header>
      <div class="path-row">
        <div class="path-display">
          <span>{{ store.snapshot?.game?.gameRoot || '尚未选择游戏目录' }}</span>
          <small v-if="store.snapshot?.game">{{ store.snapshot.game.productVersion }} · {{ store.snapshot.game.assemblySha256.slice(0, 12) }}</small>
        </div>
        <button class="btn btn-primary button primary" :disabled="ui.busy" @click="store.selectGame"><FolderOpen :size="17" />选择目录</button>
      </div>
      <div class="validation-strip" :class="store.snapshot?.game ? 'valid' : 'waiting'">
        <ShieldCheck :size="18" />
        <span>{{ store.snapshot?.game ? '游戏构建与运行时合同已验证' : '选择游戏目录后才能管理插件' }}</span>
      </div>
      <div class="plugin-block">
        <div class="plugin-block-head">
          <div class="heading-with-icon"><PlugZap :size="18" /><strong>AutoPlayer 插件</strong></div>
          <span
            class="status-badge"
            :class="{ online: pluginState === 'enabled', warning: pluginState === 'incomplete' }"
            :title="pluginDetail"
          >{{ pluginStateLabel }}</span>
        </div>
        <div class="plugin-facts">
          <div><span>插件版本</span><strong>{{ store.snapshot?.plugin?.pluginVersion || '-' }}</strong></div>
          <div><span>BepInEx</span><strong>{{ store.snapshot?.plugin?.bepInExCompatible ? '固定版本已验证' : '未验证' }}</strong></div>
          <div><span>控制通道</span><strong>{{ store.snapshot?.connection.label || '等待 Host' }}</strong></div>
        </div>
        <div class="action-bar">
          <button class="btn btn-primary button primary" :disabled="!store.snapshot?.game || ui.busy" @click="store.installPlugin"><PlugZap :size="17" />安装或修复</button>
          <button
            class="btn btn-outline button secondary"
            :disabled="!store.snapshot?.plugin || pluginState === 'notInstalled' || ui.busy"
            @click="store.setPluginEnabled(pluginState === 'disabled')"
          ><Plug :size="17" />{{ pluginState === 'disabled' ? '启用插件' : '停用插件' }}</button>
          <button class="btn btn-error btn-sm button danger compact" :disabled="pluginState === 'notInstalled' || ui.busy" @click="store.uninstallPlugin"><Trash2 :size="16" />卸载</button>
        </div>
      </div>
      <div class="launch-row" :class="{ ready: pluginState === 'enabled' }">
        <div class="launch-status">
          <span class="signal-dot" :class="store.snapshot?.connection.trusted ? 'is-online' : 'is-waiting'" />
          <div><strong>{{ store.snapshot?.connection.label || '等待连接' }}</strong><small>{{ store.snapshot?.connection.reason || '游戏运行后会自动建立可信连接' }}</small></div>
        </div>
        <div class="launch-actions">
          <div class="segmented-control wishlist-branch" role="group" aria-label="愿望单结算分支">
            <button
              v-for="item in wishPanelOutcomes"
              :key="item.value"
              type="button"
              class="button compact"
              :class="{ active: wishPanelOutcome === item.value }"
              :aria-pressed="wishPanelOutcome === item.value"
              :data-outcome="item.value"
              :title="item.title"
              @click="wishPanelOutcome = item.value"
            >{{ item.label }}</button>
          </div>
          <button
            class="btn btn-outline button secondary compact wishlist-button"
            :disabled="wishPanelDisabled"
            :title="wishPanelTitle"
            aria-label="打开游戏内愿望单界面"
            @click="openWishPanel"
          ><HeartOutline :size="16" />打开愿望单</button>
          <button class="btn btn-primary button launch" :disabled="pluginState !== 'enabled' || ui.busy" @click="store.launchGame"><Play :size="18" fill="currentColor" />启动游戏</button>
        </div>
      </div>
    </section>

    <section class="card mechanical-section game-language-section">
      <header class="section-heading">
        <div class="heading-with-icon"><Translate :size="21" /><div><h2>游戏语言</h2><p>切换后立即写入游戏设置。</p></div></div>
        <span class="status-badge" :class="gameLanguageStatus.className" :title="gameLanguageStatus.title">{{ gameLanguageStatus.label }}</span>
      </header>
      <div v-if="gameLanguages.length > 0" class="language-picker">
        <select
          class="select select-bordered language-select"
          name="game-language"
          aria-label="游戏语言"
          autocomplete="off"
          title="滚轮或 Ctrl+A / Ctrl+D 切换"
          :value="gameLanguageSelection"
          :disabled="gameLanguageDisabled"
          @change="onGameLanguageChange"
          @wheel="cycleGameLanguageWheel"
        >
          <option v-for="language in gameLanguages" :key="language.value" :value="language.value">{{ gameLanguageOptionLabel(language) }}</option>
        </select>
      </div>
      <p v-else class="language-empty">
        {{ !store.connected ? '连接游戏后读取可用语言。' : (gameLanguageLoading ? '正在读取可用语言。' : (store.gameLanguageError || '当前游戏没有可切换的语言。')) }}
      </p>
      <p class="language-shortcut-hint">游戏内：<kbd>Ctrl</kbd>+<kbd>A</kbd> 上一种，<kbd>Ctrl</kbd>+<kbd>D</kbd> 下一种</p>
    </section>

    <section class="card mechanical-section editor-section">
      <header class="section-heading">
        <div class="heading-with-icon"><MonitorCog :size="21" /><div><h2 translate="no">Unity Editor</h2><p>{{ editorConnection?.runtimeReady ? 'Play Mode 运行控制已就绪' : editorConnection?.success ? 'Edit Mode 已连接' : editorProject?.bridgeInstalled ? '连接组件已安装' : '等待选择工程' }}</p></div></div>
        <button v-tooltip="'刷新 Editor 实例'" class="btn btn-square btn-ghost btn-sm icon-button" aria-label="刷新 Editor 实例" :disabled="ui.busy" @click="store.refreshEditorInstances"><RefreshCw :size="17" /></button>
      </header>
      <div class="path-row">
        <div class="path-display">
          <span>{{ editorProject?.path || '尚未选择 Unity 工程' }}</span>
          <small v-if="editorProject?.valid">Unity {{ editorProject.unityVersion }} · {{ editorProject.bridgeInstalled ? '连接组件已安装' : '连接组件未安装' }}</small>
        </div>
        <button class="btn btn-outline button secondary" :disabled="ui.busy" @click="store.selectUnityProject"><FolderOpen :size="17" />选择工程</button>
      </div>
      <div class="editor-bridge-actions">
        <button class="btn btn-primary button primary" :disabled="!editorProject?.valid || ui.busy" @click="store.installEditorBridge"><PlugZap :size="17" />{{ editorProject?.bridgeInstalled ? '更新连接组件' : '安装连接组件' }}</button>
        <button class="btn btn-error btn-sm button danger compact" :disabled="!editorProject?.bridgeInstalled || ui.busy" @click="store.uninstallEditorBridge"><Trash2 :size="16" />卸载连接组件</button>
        <span v-if="editorProject" class="editor-bridge-state" aria-live="polite">{{ editorProject.message }}</span>
      </div>
      <div class="editor-instance-list" aria-live="polite">
        <div v-for="instance in editorInstances" :key="instance.instanceId" class="editor-instance-row">
          <span class="signal-dot" :class="instance.runtimeReady ? 'is-online' : 'is-waiting'" />
          <div class="editor-instance-copy">
            <strong>{{ instance.displayName }}</strong>
            <small>PID {{ instance.processId }} · {{ instance.mode === 'editor-play' ? 'Play Mode' : 'Edit Mode' }} · {{ instance.sceneName || '未打开场景' }}</small>
          </div>
          <button
            v-if="editorConnection?.instanceId !== instance.instanceId"
            class="btn btn-outline btn-sm button secondary compact"
            :disabled="ui.busy"
            @click="store.connectEditor(instance.instanceId)"
          ><Plug :size="16" />连接</button>
          <button v-else class="btn btn-error btn-sm button danger compact" :disabled="ui.busy" @click="store.disconnectEditor">断开</button>
        </div>
        <EmptyState v-if="editorInstances.length === 0" compact :icon="MonitorCog" title="未发现运行中的 Unity Editor" />
      </div>
    </section>
  </div>
</template>
