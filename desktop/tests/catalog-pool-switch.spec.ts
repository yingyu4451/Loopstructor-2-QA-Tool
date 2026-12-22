import { createPinia, setActivePinia } from 'pinia'
import { nextTick, type Component } from 'vue'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import CatalogPoolSwitch from '../src/components/CatalogPoolSwitch.vue'
import ItemsPage from '../src/pages/ItemsPage.vue'
import RelicsPage from '../src/pages/RelicsPage.vue'
import VehiclesPage from '../src/pages/VehiclesPage.vue'
import { useAppStore } from '../src/stores/app'
import type { HostSnapshot } from '../src/types'
import { mountWithTooltip } from './helpers/mount'

const lockedMessage = '自动游玩运行或暂停期间不能切换获取池'

function snapshot(autoplayActive: boolean): HostSnapshot {
  return {
    protocolVersion: 1,
    version: '0.6.157',
    settings: { catalogPoolMode: 'all' } as never,
    connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive },
    logs: [],
  }
}

function useCatalogStore(autoplayActive: boolean) {
  const store = useAppStore()
  store.snapshot = snapshot(autoplayActive)
  store.connected = true
  store.cheatState = { enabled: true }
  store.catalog = { poolMode: 'all', poolWarnings: [] }
  return store
}

describe('catalog pool switch', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('keeps the active option readable and disables switching with an explanation', async () => {
    const store = useCatalogStore(true)
    const setMode = vi.spyOn(store, 'setCatalogPoolMode').mockResolvedValue(undefined)
    const wrapper = mountWithTooltip(CatalogPoolSwitch, { props: { disabled: true } })
    const options = wrapper.findAll('.pool-option')

    expect(options).toHaveLength(2)
    for (const option of options) {
      expect(option.attributes('disabled')).toBeDefined()
      expect(option.attributes('title')).toContain(lockedMessage)
      expect(option.attributes('aria-label')).toContain(lockedMessage)
    }
    expect(wrapper.get('.pool-switch-wrap').attributes('title')).toContain(lockedMessage)
    expect(wrapper.get('.pool-switch').attributes('title')).toContain(lockedMessage)
    expect(options[0].attributes('aria-pressed')).toBe('true')
    expect(options[0].classes()).toContain('active')
    expect(options[1].attributes('aria-pressed')).toBe('false')

    await options[1].trigger('click')
    expect(setMode).not.toHaveBeenCalled()
  })

  it('switches the catalog pool when enabled', async () => {
    const store = useCatalogStore(false)
    const setMode = vi.spyOn(store, 'setCatalogPoolMode').mockResolvedValue(undefined)
    const wrapper = mountWithTooltip(CatalogPoolSwitch)
    const options = wrapper.findAll('.pool-option')

    expect(options[1].attributes('disabled')).toBeUndefined()
    expect(options[1].attributes('title')).toBe('游戏配置池：只显示当前版本奖励配置里可获取的项目')
    expect(wrapper.get('.pool-switch-wrap').attributes('title')).toBeUndefined()

    await options[1].trigger('click')
    expect(setMode).toHaveBeenCalledWith('configured')
  })
})

const pages: Array<{ name: string; component: Component; stubs: Record<string, boolean> }> = [
  { name: 'ItemsPage', component: ItemsPage, stubs: { VirtualCatalogGrid: true } },
  { name: 'RelicsPage', component: RelicsPage, stubs: { VirtualCatalogGrid: true } },
  { name: 'VehiclesPage', component: VehiclesPage, stubs: { CatalogCard: true, VirtualCatalogGrid: true } },
]

describe('catalog pool switch usage', () => {
  beforeEach(() => setActivePinia(createPinia()))

  for (const { name, component, stubs } of pages) {
    it(`locks the switch on ${name} during autoplay and unlocks it after stopping`, async () => {
      const store = useAppStore()
      store.snapshot = snapshot(true)
      store.connected = true
      store.catalog = { disposables: [], catapultPoints: [], relics: [], vehicles: [], enchantments: [] }
      const wrapper = mountWithTooltip(component, { global: { stubs } })

      const options = wrapper.findAll('.pool-option')
      expect(options).toHaveLength(2)
      for (const option of options) {
        expect(option.attributes('disabled')).toBeDefined()
        expect(option.attributes('title')).toContain(lockedMessage)
      }

      store.snapshot!.connection.autoplayActive = false
      await nextTick()
      for (const option of wrapper.findAll('.pool-option')) {
        expect(option.attributes('disabled')).toBeUndefined()
        expect(option.attributes('title')).not.toContain(lockedMessage)
      }
      wrapper.unmount()
    })
  }
})
