<script setup lang="ts">

type CheckboxInput = { checked: boolean }
import { computed, ref, watch } from 'vue'
import { Activity, Eye, FastForward, Gift, Keyboard, Map, Settings, Shield, Skull, Sparkles } from '../icons'
import { useAppStore } from '../stores/app'
import type { PersistentCheatOption } from '../types'
const store = useAppStore()

const persistentOptions = [
  { key: 'baseGodMode', label: '基地无敌', description: '自动阻止基地受到伤害', icon: Shield },
  { key: 'mapSkipEnabled', label: '地图自由跳转', description: '自动允许选择后续地图节点', icon: Map },
  { key: 'enemyIdsVisible', label: '显示敌人 ID', description: '自动显示怪物运行时 ID', icon: Eye },
  { key: 'enemyBuffsVisible', label: '显示 Buff', description: '自动显示 Buff 图标与持续时间', icon: Sparkles },
] as const
const persistent = computed(() => new Set<PersistentCheatOption>((store.settings?.persistentCheats ?? []) as PersistentCheatOption[]))
const persistentSavedCount = computed(() => persistentOptions.filter((option) => persistent.value.has(option.key)).length)
const state = computed(() => store.cheatState ?? {})
const hotkeysEnabled = computed(() => store.snapshot?.settings.gameHotkeysEnabled === true)
const flashSeconds = ref(0.5)
watch(
  () => store.settings?.enemyHitFlashSeconds,
  (value) => {
    if (typeof value === 'number' && Number.isFinite(value)) flashSeconds.value = value
  },
  { immediate: true },
)
async function applyFlashDuration() {
  const value = Math.min(5, Math.max(0.05, Math.round(Number(flashSeconds.value) * 100) / 100))
  flashSeconds.value = value
  const saved = await store.setEnemyHitFlash(value)
  if (!saved) flashSeconds.value = store.settings?.enemyHitFlashSeconds ?? 0.5
}
const hotkeysLive = computed(() => store.cheatState?.hotkeysEnabled === true)
const hotkeyStateLabel = computed(() => {
  if (!store.cheatEnabled) return '等待作弊连接'
  if (hotkeysLive.value) return '游戏中已生效'
  return hotkeysEnabled.value ? '正在下发到游戏' : '未启用'
})
const rewardChestBypassEnabled = computed(() => store.settings?.rewardChestBypassEnabled === true)
function liveCheatActive(key: PersistentCheatOption): boolean {
  if (key === 'baseGodMode') return state.value.baseGodMode === true
  if (key === 'mapSkipEnabled') return state.value.mapSkipEnabled === true
  if (key === 'enemyIdsVisible') return state.value.enemyIdsVisible === true
  return state.value.enemyBuffsVisible === true
}
const persistentLiveCount = computed(() => persistentOptions.filter((option) => persistent.value.has(option.key) && liveCheatActive(option.key)).length)
const persistentStateLabel = computed(() => {
  if (!store.cheatEnabled) return '等待游戏连接'
  if (persistentSavedCount.value === 0) return '未启用'
  return persistentLiveCount.value === persistentSavedCount.value ? '游戏中已恢复' : '正在恢复'
})
const persistentStateClass = computed(() => {
  if (!store.cheatEnabled || persistentSavedCount.value === 0) return ''
  return persistentLiveCount.value === persistentSavedCount.value ? 'online' : 'warning'
})
async function toggle(command: string, value: boolean, input: CheckboxInput) {
  const response = await store.command(command, { enabled: value })
  if (response?.success) await store.refreshState()
  else input.checked = !value
}
async function toggleHotkeys(value: boolean, input: CheckboxInput) {
  const saved = await store.setGameHotkeys(value)
  if (!saved) input.checked = !value
}
async function togglePersistent(option: PersistentCheatOption, value: boolean, input: CheckboxInput) {
  const saved = await store.setPersistentCheat(option, value)
  if (!saved) input.checked = !value
  else if (store.connected) await store.refreshState(false)
}
async function toggleRewardChestBypass(value: boolean, input: CheckboxInput) {
  const saved = await store.setRewardChestBypass(value)
  if (!saved) input.checked = !value
}

const speedPresets = [0.5, 1, 2, 3, 5] as const
const gameSpeedOverrideEnabled = computed(() => store.settings?.gameSpeedOverrideEnabled === true)
const appliedSpeed = computed(() => store.settings?.gameSpeedValue ?? 1)
const liveTimeSpeed = computed(() => (typeof store.cheatState?.timeSpeed === 'number' ? store.cheatState.timeSpeed as number : undefined))
const customSpeed = ref(1)
watch(
  () => store.settings?.gameSpeedValue,
  (value) => {
    if (typeof value === 'number' && Number.isFinite(value)) customSpeed.value = value
  },
  { immediate: true },
)
const speedDisabled = computed(() => store.writeLocked || !store.cheatEnabled)
const speedStateLabel = computed(() => {
  if (!store.cheatEnabled) return '等待作弊连接'
  if (gameSpeedOverrideEnabled.value) {
    return liveTimeSpeed.value !== undefined && Math.abs(liveTimeSpeed.value - appliedSpeed.value) > 0.0001
      ? `接管中 · 游戏内 ${formatSpeed(liveTimeSpeed.value)}×`
      : `工具接管 ${formatSpeed(appliedSpeed.value)}×`
  }
  return liveTimeSpeed.value !== undefined ? `跟随游戏 ${formatSpeed(liveTimeSpeed.value)}×` : '跟随游戏'
})
const speedStateClass = computed(() => {
  if (!store.cheatEnabled) return ''
  if (!gameSpeedOverrideEnabled.value) return ''
  return liveTimeSpeed.value !== undefined && Math.abs(liveTimeSpeed.value - appliedSpeed.value) <= 0.0001 ? 'online' : 'warning'
})
function formatSpeed(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0+$/, '').replace(/\.$/, '')
}
async function applySpeed(value: number) {
  const next = Math.min(20, Math.max(0.05, Math.round(Number(value) * 100) / 100))
  if (!Number.isFinite(next)) return
  customSpeed.value = next
  await store.setGameSpeed(true, next)
}
async function followGameSpeed() {
  await store.setGameSpeed(false)
}
</script>

<template>
  <div class="battle-workspace">
    <section class="card battle-section mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div class="heading-with-icon"><Shield :size="21" /><div><h2>战场状态</h2><p>持久开关会标记当前游戏使用过作弊。</p></div></div></header>
      <div class="battle-action-grid">
        <label class="action-toggle"><Shield :size="19" /><span><strong>基地无敌</strong><small>阻止基地受到伤害</small></span><input class="checkbox checkbox-success" name="base-god-mode" type="checkbox" :checked="state.baseGodMode" :disabled="store.writeLocked || !store.connected" @change="toggle('cheat.setBaseGodMode', ($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" /></label>
        <label class="action-toggle"><Map :size="19" /><span><strong>地图自由跳转</strong><small>允许选择后续地图节点</small></span><input class="checkbox checkbox-success" name="map-skip-enabled" type="checkbox" :checked="state.mapSkipEnabled" :disabled="store.writeLocked || !store.connected" @change="toggle('cheat.setMapSkipEnabled', ($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" /></label>
      </div>
    </section>
    <section class="card battle-section mechanical-section">
      <header class="section-heading"><div class="heading-with-icon"><Eye :size="21" /><div><h2>敌人信息</h2><p>只读覆盖与表现参数在自动游玩期间仍可使用。</p></div></div></header>
      <div class="battle-action-grid">
        <label class="action-toggle"><Eye :size="19" /><span><strong>显示敌人 ID</strong><small>在怪物旁显示运行时 ID</small></span><input class="checkbox checkbox-success" name="enemy-id-overlay" type="checkbox" :checked="state.enemyIdsVisible" :disabled="store.writeLocked || !store.connected" @change="toggle('cheat.setEnemyIdOverlay', ($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" /></label>
        <label class="action-toggle"><Sparkles :size="19" /><span><strong>显示 Buff</strong><small>显示 Buff 图标与持续时间</small></span><input class="checkbox checkbox-success" name="enemy-buff-overlay" type="checkbox" :checked="state.enemyBuffsVisible" :disabled="store.writeLocked || !store.connected" @change="toggle('cheat.setEnemyBuffOverlay', ($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" /></label>
        <div class="flash-duration-row">
          <span><strong>受击闪白时长</strong><small>0.05–5 秒，只影响表现</small></span>
          <input v-model.number="flashSeconds" class="range range-xs range-success" name="enemy-hit-flash-duration" type="range" min="0.05" max="5" step="0.05" aria-label="受击闪白时长" @change="applyFlashDuration" />
          <output class="flash-duration-value">{{ flashSeconds.toFixed(2) }} 秒</output>
        </div>
      </div>
    </section>
    <section class="card battle-section mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div class="heading-with-icon"><FastForward :size="21" /><div><h2>波次与阻断恢复</h2></div></div></header>
      <div class="battle-action-grid command-grid">
        <button class="btn command-button" :disabled="store.writeLocked || !store.connected" @click="store.command('cheat.endWave')"><FastForward :size="20" /><span><strong>结束当前波次</strong><small>推进到本波结算</small></span></button>
        <button class="btn btn-error command-button danger-command" :disabled="store.writeLocked || !store.connected" @click="store.command('cheat.clearEnemies')"><Skull :size="20" /><span><strong>清除所有敌人</strong><small>立即清理当前场景</small></span></button>
        <button class="btn command-button" :disabled="store.writeLocked || !store.connected" @click="store.command('cheat.skipRewardPopup')"><Gift :size="20" /><span><strong>跳过当前奖励</strong><small>放弃奖励并解除弹窗阻断</small></span></button>
        <label class="action-toggle reward-gate-toggle" title="开关会持久保存；每关的未领取奖励箱都不再阻止选关和开战">
          <Map :size="19" />
          <span><strong>不领奖励也能选关开战</strong><small>不再锁住选关和开战；奖励不领取</small></span>
          <input class="checkbox checkbox-success" name="reward-chest-bypass" type="checkbox" :checked="rewardChestBypassEnabled" :disabled="store.writeLocked" @change="toggleRewardChestBypass(($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" />
        </label>
      </div>
    </section>
    <section class="card battle-section mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div class="heading-with-icon"><Activity :size="21" /><div><h2>游戏速度</h2><p>直接改游戏时间倍率，关闭后交还给游戏。</p></div></div></header>
      <div class="battle-action-grid">
        <div class="speed-control">
          <span><strong>时间倍率</strong><small>0.05–20 倍；倒计时、敌人移动与动画同步变化</small></span>
          <div class="speed-presets" role="group" aria-label="游戏速度预设">
            <button v-for="preset in speedPresets" :key="preset" type="button" class="speed-preset" :class="{ active: gameSpeedOverrideEnabled && Math.abs(appliedSpeed - preset) < 0.0001 }" :aria-pressed="gameSpeedOverrideEnabled && Math.abs(appliedSpeed - preset) < 0.0001" :disabled="speedDisabled" @click="applySpeed(preset)">{{ formatSpeed(preset) }}×</button>
          </div>
          <div class="speed-custom">
            <input v-model.number="customSpeed" class="speed-input" name="game-speed" type="number" inputmode="decimal" min="0.05" max="20" step="0.05" aria-label="自定义游戏速度倍率" :disabled="speedDisabled" @keydown.enter="applySpeed(customSpeed)" />
            <button type="button" class="speed-apply" :disabled="speedDisabled" @click="applySpeed(customSpeed)">应用</button>
          </div>
          <button type="button" class="speed-follow" :disabled="speedDisabled || !gameSpeedOverrideEnabled" @click="followGameSpeed">跟随游戏</button>
          <span class="status-badge" :class="speedStateClass">{{ speedStateLabel }}</span>
        </div>
      </div>
    </section>
    <section class="card battle-section mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div class="heading-with-icon"><Keyboard :size="21" /><div><h2>游戏内快捷键</h2><p>与开发者模式一致。</p></div></div></header>
      <div class="battle-action-grid">
        <label class="action-toggle"><Keyboard :size="19" /><span><strong>启用 F / F1</strong><small>F 清除当前所有怪物；F1 结束当前波次</small></span><input class="checkbox checkbox-success" name="game-hotkeys" type="checkbox" :checked="hotkeysEnabled" :disabled="store.writeLocked" @change="toggleHotkeys(($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" /></label>
        <div class="hotkey-state">
          <span class="status-badge" :class="hotkeysLive ? 'online' : (hotkeysEnabled ? 'warning' : '')">{{ hotkeyStateLabel }}</span>
          <small>快捷键只在工具与游戏保持连接时生效。</small>
        </div>
      </div>
    </section>
    <section class="card battle-section mechanical-section" :class="{ mutationLocked: store.writeLocked }">
      <header class="section-heading"><div class="heading-with-icon"><Settings :size="21" /><div><h2>常驻启动</h2><p>连接游戏并启用作弊后自动打开这些功能；改动会立刻保存。</p></div></div></header>
      <div class="battle-action-grid">
        <label v-for="option in persistentOptions" :key="option.key" class="action-toggle">
          <component :is="option.icon" :size="19" />
          <span><strong>{{ option.label }}</strong><small>{{ option.description }}</small></span>
          <input class="checkbox checkbox-success" :name="`persistent-${option.key}`" type="checkbox" :checked="persistent.has(option.key)" :disabled="store.writeLocked" @change="togglePersistent(option.key, ($event.target as HTMLInputElement).checked, $event.target as HTMLInputElement)" />
        </label>
        <div class="hotkey-state">
          <span class="status-badge" :class="persistentStateClass">{{ persistentStateLabel }}</span>
          <small>已保存 {{ persistentSavedCount }} / {{ persistentOptions.length }} 项；进入对局后由工具自动恢复。</small>
        </div>
      </div>
    </section>
  </div>
</template>
