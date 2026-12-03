import { createPinia, setActivePinia } from 'pinia'
import { flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mountWithTooltip } from './helpers/mount'
import BattlePage from '../src/pages/BattlePage.vue'
import { useAppStore } from '../src/stores/app'
import type { DesktopApi, HostSnapshot } from '../src/types'

function snapshot(autoplayActive = false): HostSnapshot {
  return {
    protocolVersion: 1,
    version: '0.6.124',
    settings: {
      persistentCheats: [],
      gameHotkeysEnabled: false,
      rewardChestBypassEnabled: false,
      enemyHitFlashSeconds: 0.5,
      catalogPoolMode: 'all',
    } as never,
    connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive },
    logs: [],
  }
}

describe('battle page', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    window.loopstructorDesktop = {} as unknown as DesktopApi
  })

  it('persists the reward chest selection switch', async () => {
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    const save = vi.spyOn(store, 'setRewardChestBypass').mockResolvedValue(true as never)
    const wrapper = mountWithTooltip(BattlePage)
    await flushPromises()

    const toggle = wrapper.get('input[name="reward-chest-bypass"]')
    expect(toggle.attributes('checked')).toBeUndefined()
    expect((toggle.element as HTMLInputElement).checked).toBe(false)

    await toggle.setValue(true)

    expect(save).toHaveBeenCalledWith(true)
  })

  it('persists the enemy hit flash duration from the battle slider', async () => {
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    const save = vi.spyOn(store, 'setEnemyHitFlash').mockResolvedValue(true as never)
    const wrapper = mountWithTooltip(BattlePage)
    await flushPromises()

    const slider = wrapper.get('input[name="enemy-hit-flash-duration"]')
    await slider.setValue('1.2')
    await flushPromises()

    expect(save).toHaveBeenCalledWith(1.2)
  })

  it('disables the reward chest switch while automation is running', () => {
    const store = useAppStore()
    store.snapshot = snapshot(true)
    store.connected = true

    const wrapper = mountWithTooltip(BattlePage)

    expect(wrapper.get('input[name="reward-chest-bypass"]').attributes('disabled')).toBeDefined()
  })

  it('applies a preset game speed and follows the game again', async () => {
    const store = useAppStore()
    const base = snapshot()
    ;(base.settings as { gameSpeedOverrideEnabled?: boolean }).gameSpeedOverrideEnabled = true
    store.snapshot = base
    store.connected = true
    store.cheatState = { enabled: true, timeSpeed: 1.3 }
    const save = vi.spyOn(store, 'setGameSpeed').mockResolvedValue(true as never)
    const wrapper = mountWithTooltip(BattlePage)
    await flushPromises()

    await wrapper.get('.speed-preset').trigger('click')
    expect(save).toHaveBeenCalledWith(true, 0.5)

    await wrapper.get('.speed-follow').trigger('click')
    expect(save).toHaveBeenCalledWith(false)
  })
})
