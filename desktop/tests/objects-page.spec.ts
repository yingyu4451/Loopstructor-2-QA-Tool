import { createPinia, setActivePinia } from 'pinia'
import { flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import ObjectsPage from '../src/pages/ObjectsPage.vue'
import { useAppStore } from '../src/stores/app'
import type { DesktopApi, HostSnapshot } from '../src/types'
import { mountWithTooltip } from './helpers/mount'

function snapshot(autoplayActive = false): HostSnapshot {
  return {
    protocolVersion: 1,
    version: '0.6.148',
    settings: {} as never,
    connection: {
      trusted: true,
      label: '已连接游戏',
      reason: '',
      cheatAvailable: true,
      autoplayActive,
    },
    logs: [],
  }
}

function vehicle(overrides: Record<string, unknown> = {}) {
  return {
    vehicleId: 101,
    instanceId: 9001,
    typeId: 'Shell_ShadowRift_L1',
    enumName: 'Shell_ShadowRift_L1',
    name: '暗影裂隙',
    level: 1,
    active: true,
    isBackpack: false,
    iconDataUrl: 'data:image/png;base64,AA==',
    position: { x: 1, y: 2, z: 3 },
    initialFetters: [{ id: 'Critical', name: '暴击' }],
    attributes: [{ id: 'attack', name: '攻击力', baseValue: 100, value: 100 }],
    enchantments: [],
    ...overrides,
  }
}

function mountPage() {
  return mountWithTooltip(ObjectsPage)
}

function buttonByText(wrapper: ReturnType<typeof mountPage>, text: string) {
  const button = wrapper.findAll('button').find((item) => item.text().includes(text))
  if (!button) throw new Error('button not found: ' + text)
  return button
}

describe('objects page', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('renders real game icons for vehicles and enemies', async () => {
    const enemy = {
      runtimeId: 501,
      instanceId: 9501,
      enumName: 'Crawler',
      name: '触须缚爆虫',
      iconDataUrl: 'data:image/png;base64,BB==',
      attributes: [],
    }
    window.loopstructorDesktop = {
      cheatCommand: vi.fn(async (command: string) => command === 'cheat.queryEnemies'
        ? { success: true, message: '', data: { enemies: [enemy] } }
        : { success: true, message: '', data: {} }),
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [vehicle()]
    store.catalog = { vehicles: [], enchantments: [] }

    const wrapper = mountPage()

    expect(wrapper.get('.entity-table > button .entity-icon img').attributes('src')).toBe('data:image/png;base64,AA==')
    await buttonByText(wrapper, '怪物').trigger('click')
    await flushPromises()
    expect(wrapper.get('.entity-table > button .entity-icon img').attributes('src')).toBe('data:image/png;base64,BB==')
  })

  it('filters vehicles by location, fetter and level', async () => {
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [
      vehicle({ vehicleId: 1, name: '场上暴击车', isBackpack: false, active: true, level: 1, initialFetters: [{ id: 'Critical', name: '暴击' }] }),
      vehicle({ vehicleId: 2, name: '背包高爆车', isBackpack: true, active: false, level: 2, initialFetters: [{ id: 'Explode', name: '高爆' }] }),
      vehicle({ vehicleId: 3, name: '场上高爆二星车', isBackpack: false, active: true, level: 2, initialFetters: [{ id: 'Explode', name: '高爆' }, { id: 'Critical', name: '暴击' }] }),
    ]
    store.catalog = { vehicles: [], enchantments: [] }

    const wrapper = mountPage()
    const rowNames = () => wrapper.findAll('.entity-table > button strong').map((item) => item.text())

    expect(rowNames()).toEqual(['场上暴击车', '背包高爆车', '场上高爆二星车'])
    expect(wrapper.text()).toContain('背包')
    expect(wrapper.text()).toContain('场上')

    await buttonByText(wrapper, '背包').trigger('click')
    expect(rowNames()).toEqual(['背包高爆车'])

    await buttonByText(wrapper, '全部').trigger('click')
    await wrapper.get('select[name="object-fetter-filter"]').setValue('Explode')
    expect(rowNames()).toEqual(['背包高爆车', '场上高爆二星车'])

    await wrapper.get('select[name="object-level-filter"]').setValue('2')
    expect(rowNames()).toEqual(['背包高爆车', '场上高爆二星车'])

    await buttonByText(wrapper, '场上').trigger('click')
    expect(rowNames()).toEqual(['场上高爆二星车'])
  })

  it('shows the vehicle filter empty state only on the vehicle tab', async () => {
    window.loopstructorDesktop = {
      cheatCommand: vi.fn(async (command: string) => command === 'cheat.queryEnemies'
        ? { success: true, message: '', data: { enemies: [] } }
        : { success: true, message: '', data: {} }),
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [vehicle()]
    store.enemies = []
    store.catalog = { vehicles: [], enchantments: [] }

    const wrapper = mountPage()
    await buttonByText(wrapper, '背包').trigger('click')

    expect(wrapper.get('.entity-table .empty-state-panel strong').text()).toBe('没有匹配的战车')
    expect(wrapper.get('.entity-table .empty-state-panel p').text()).toBe('调整筛选条件。')

    await buttonByText(wrapper, '怪物').trigger('click')
    await flushPromises()

    expect(wrapper.get('.entity-table .empty-state-panel strong').text()).toBe('还没有读取到怪物')
    expect(wrapper.get('.entity-table .empty-state-panel p').text()).toBe('点击右上角刷新读取当前场景。')
    expect(wrapper.text()).not.toContain('没有匹配的战车')
    expect(wrapper.text()).not.toContain('调整筛选条件。')
  })

  it('keeps the editor selection and refreshes values after a successful modification', async () => {
    const initial = vehicle()
    const updated = vehicle({
      attributes: [{ id: 'attack', name: '攻击力', baseValue: 250, value: 250 }],
    })
    const cheatCommand = vi.fn(async (command: string) => {
      if (command === 'cheat.modifyVehicle') return { success: true, message: '已修改', data: {} }
      if (command === 'cheat.queryVehicles') return { success: true, message: '', data: { vehicles: [updated] } }
      return { success: true, message: '', data: {} }
    })
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [initial]
    store.catalog = { vehicles: [], enchantments: [{ id: 'Explode', name: '高爆', enumName: 'Explode' }] }

    const wrapper = mountPage()
    await wrapper.get('.entity-table > button').trigger('click')
    expect(wrapper.get('.entity-editor h2').text()).toContain('暗影裂隙')

    await wrapper.get('input[name="attribute-value"]').setValue('250')
    await wrapper.get('.entity-editor button.btn-primary').trigger('click')
    await flushPromises()

    expect(cheatCommand).toHaveBeenCalledWith('cheat.modifyVehicle', expect.objectContaining({
      vehicleId: 101,
      attributeId: 'attack',
      value: 250,
    }))
    expect(wrapper.find('.entity-editor .enchantment-editor').exists()).toBe(true)
    expect(wrapper.get('.entity-editor h2').text()).toContain('暗影裂隙')
    expect((wrapper.get('input[name="attribute-value"]').element as HTMLInputElement).value).toBe('250')
    expect(wrapper.get('.entity-table > button').classes()).toContain('active')

    await wrapper.get('button[aria-label="刷新对象"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('.entity-editor .enchantment-editor').exists()).toBe(true)
    expect(wrapper.get('.entity-editor h2').text()).toContain('暗影裂隙')
  })

  it('modifies the first vehicle when its runtime ID is zero', async () => {
    const initial = vehicle({ vehicleId: 0, name: '首辆战车' })
    const updated = vehicle({
      vehicleId: 0,
      name: '首辆战车',
      attributes: [{ id: 'attack', name: '攻击力', baseValue: 350, value: 350 }],
    })
    const cheatCommand = vi.fn(async (command: string) => {
      if (command === 'cheat.modifyVehicle') return { success: true, message: '已修改', data: {} }
      if (command === 'cheat.queryVehicles') return { success: true, message: '', data: { vehicles: [updated] } }
      return { success: true, message: '', data: {} }
    })
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [initial, vehicle({ vehicleId: 1, name: '第二辆战车' })]
    store.catalog = { vehicles: [], enchantments: [{ id: 'Explode', name: '高爆', enumName: 'Explode' }] }

    const wrapper = mountPage()
    await wrapper.get('.entity-table > button').trigger('click')
    expect(wrapper.get('.entity-editor h2').text()).toContain('首辆战车')
    expect(wrapper.get('.entity-summary').text()).toContain('0')

    await wrapper.get('input[name="attribute-value"]').setValue('350')
    await wrapper.get('.entity-editor button.btn-primary').trigger('click')
    await flushPromises()

    expect(cheatCommand).toHaveBeenCalledWith('cheat.modifyVehicle', expect.objectContaining({
      vehicleId: 0,
      attributeId: 'attack',
      value: 350,
    }))
    expect(wrapper.get('.entity-table > button').classes()).toContain('active')

    await wrapper.get('input[name="enchantment-level"]').setValue('2')
    await wrapper.get('.enchantment-editor button').trigger('click')
    await flushPromises()
    expect(cheatCommand).toHaveBeenCalledWith('cheat.setVehicleEnchantment', expect.objectContaining({
      vehicleId: 0,
      enchantmentId: 'Explode',
      level: 2,
    }))
  })

  it('exposes summon behaviour attributes separately and modifies them by their own id', async () => {
    const initial = vehicle({
      attributes: [
        { id: 'generalAttackDamage', name: '通用攻击伤害（generalAttackDamage）', baseValue: 10, value: 10 },
        {
          id: 'summon:777:linkCount',
          name: '召唤物 · 弹射次数（linkCount）',
          kind: 'integer',
          baseValue: 3,
          value: 3,
          group: 'summon',
          groupId: 'summon:777',
          groupLabel: '召唤物属性',
        },
      ],
    })
    const updated = vehicle({
      attributes: [
        { id: 'generalAttackDamage', name: '通用攻击伤害（generalAttackDamage）', baseValue: 10, value: 10 },
        {
          id: 'summon:777:linkCount',
          name: '召唤物 · 弹射次数（linkCount）',
          kind: 'integer',
          baseValue: 5,
          value: 5,
          group: 'summon',
          groupId: 'summon:777',
          groupLabel: '召唤物属性',
        },
      ],
    })
    const cheatCommand = vi.fn(async (command: string) => {
      if (command === 'cheat.modifyVehicle') return { success: true, message: '已修改', data: {} }
      if (command === 'cheat.queryVehicles') return { success: true, message: '', data: { vehicles: [updated] } }
      return { success: true, message: '', data: {} }
    })
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = snapshot()
    store.connected = true
    store.vehicles = [initial]
    store.catalog = { vehicles: [], enchantments: [] }

    const wrapper = mountPage()
    await wrapper.get('.entity-table > button').trigger('click')
    const select = wrapper.get('select[name="attribute"]')

    expect(select.findAll('optgroup').map((group) => group.attributes('label'))).toEqual(['战车属性', '召唤物属性'])
    expect(select.findAll('option').map((option) => option.text())).toEqual([
      '通用攻击伤害（generalAttackDamage）',
      '召唤物 · 弹射次数（linkCount）',
    ])

    await select.setValue('summon:777:linkCount')
    expect((wrapper.get('input[name="attribute-value"]').element as HTMLInputElement).value).toBe('3')
    await wrapper.get('input[name="attribute-value"]').setValue('5')
    await wrapper.get('.entity-editor button.btn-primary').trigger('click')
    await flushPromises()

    expect(cheatCommand).toHaveBeenCalledWith('cheat.modifyVehicle', expect.objectContaining({
      vehicleId: 101,
      attributeId: 'summon:777:linkCount',
      value: 5,
    }))
    expect((wrapper.get('select[name="attribute"]').element as HTMLSelectElement).value).toBe('summon:777:linkCount')
    expect((wrapper.get('input[name="attribute-value"]').element as HTMLInputElement).value).toBe('5')
  })
})
