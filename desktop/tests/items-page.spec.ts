import { createPinia, setActivePinia } from 'pinia'
import { mountWithTooltip } from './helpers/mount'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import ItemsPage from '../src/pages/ItemsPage.vue'
import { useAppStore } from '../src/stores/app'

describe('item catalog presentation', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('keeps the consumable heading free and places the catalog pool switch beside the search box', () => {
    const store = useAppStore()
    store.catalog = {
      disposables: [item('Potion_Heal', '修复凝胶')],
      catapultPoints: [],
    }

    const wrapper = mountWithTooltip(ItemsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })

    const heading = wrapper.get('.inventory-column .section-heading')
    expect(heading.text()).toContain('消耗品')
    expect(heading.find('.pool-switch').exists()).toBe(false)

    const searchRow = wrapper.get('.search-row')
    expect(searchRow.find('.search-box').exists()).toBe(true)
    expect(searchRow.find('.pool-switch').exists()).toBe(true)
    expect(searchRow.findAll('.pool-option')).toHaveLength(2)
  })

  it('sends every film grant to the game instead of stopping at five copies', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.158',
      settings: {} as never,
      connection: { trusted: true, label: '已连接', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.catalog = {
      disposables: [item('通灵改造', '通灵改造'), item('通灵站点改造', '通灵弹射点贴膜')],
      catapultPoints: [],
    }
    store.cheatState = { ownedConsumables: [{ disposableId: '通灵改造', count: 5 }] } as never
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true, message: '' })
    const refreshState = vi.spyOn(store, 'refreshState').mockResolvedValue()
    const wrapper = mountWithTooltip(ItemsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })

    expect(wrapper.text()).not.toContain('单种最多持有')
    const grant = (wrapper.vm as unknown as {
      grantConsumable: (button: 'left' | 'right', item: unknown) => Promise<void>
    }).grantConsumable
    await grant('left', { id: '通灵改造', name: '通灵改造' })
    await grant('left', { id: '通灵站点改造', name: '通灵弹射点贴膜' })

    expect(command).toHaveBeenCalledWith('cheat.grantDisposable', { disposableId: '通灵改造', count: 1 })
    expect(command).toHaveBeenCalledWith('cheat.grantDisposable', { disposableId: '通灵站点改造', count: 1 })
    expect(refreshState).toHaveBeenCalledTimes(2)
  })

  it('keeps both search terms after switching away and back', async () => {
    const store = useAppStore()
    store.catalog = {
      disposables: [item('Potion_Heal', '修复凝胶'), item('Potion_Guard', '护甲凝胶')],
      catapultPoints: [item('Catapult_Power', '能量弹射点'), item('Catapult_Plain', '普通弹射点')],
    }
    const first = mountWithTooltip(ItemsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })
    await first.get('input[name="consumable-search"]').setValue('修复')
    await first.get('input[name="catapult-search"]').setValue('能量')
    first.unmount()

    const second = mountWithTooltip(ItemsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })
    expect((second.get('input[name="consumable-search"]').element as HTMLInputElement).value).toBe('修复')
    expect((second.get('input[name="catapult-search"]').element as HTMLInputElement).value).toBe('能量')
    expect(second.text()).toContain('1 项 · 点击卡片立即写入背包')
    second.unmount()
  })
})

function item(id: string, name: string) {
  return {
    id,
    enumName: id,
    name,
    groupKey: 'consumable',
    groupName: '消耗品',
    order: 0,
  }
}
