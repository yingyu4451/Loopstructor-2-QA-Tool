import { createPinia, setActivePinia } from 'pinia'
import { mountWithTooltip } from './helpers/mount'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import SpawnPage from '../src/pages/SpawnPage.vue'
import { useAppStore } from '../src/stores/app'

const crawler = {
  id: 'Crawler',
  enumName: 'Crawler',
  name: '触须缚爆虫',
  groupKey: '怪物',
  groupName: '怪物',
  order: 0,
}

const pickerStub = {
  name: 'VirtualCatalogGrid',
  props: ['items', 'selectedIds', 'disabled', 'searchTerm'],
  emits: ['invoke'],
  template: '<button class="pick" type="button" @click="$emit(\'invoke\', null, items[0])">pick</button>',
}

function mountPage() {
  return mountWithTooltip(SpawnPage, {
    global: { stubs: { VirtualCatalogGrid: pickerStub } },
  })
}

function buttonByText(wrapper: ReturnType<typeof mountPage>, text: string) {
  const button = wrapper.findAll('button').find((item) => item.text().includes(text))
  if (!button) throw new Error('button not found: ' + text)
  return button
}

async function openAttributes(wrapper: ReturnType<typeof mountPage>) {
  await buttonByText(wrapper, '生成属性').trigger('click')
}

describe('spawn page draft and positions', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.useRealTimers())

  it('starts without a default 0,0,0 spawn point', () => {
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }

    const wrapper = mountPage()

    expect(wrapper.findAll('.coordinate-row')).toHaveLength(0)
    expect(buttonByText(wrapper, '生成怪物').attributes('disabled')).toBeDefined()
  })

  it('keeps the custom level when switching away and back', async () => {
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }

    const first = mountPage()
    await first.get('input[name="follow-current-level"]').setValue(false)
    await first.get('input[name="spawn-level"]').setValue('42')
    await openAttributes(first)
    await first.get('input[name="spawn-health"]').setValue('100000')
    first.unmount()

    const second = mountPage()
    expect((second.get('input[name="spawn-level"]').element as HTMLInputElement).value).toBe('42')
    await openAttributes(second)
    expect((second.get('input[name="spawn-health"]').element as HTMLInputElement).value).toBe('100000')
    expect((second.get('input[name="follow-current-level"]').element as HTMLInputElement).checked).toBe(false)
  })

  it('sends only spawn points that have complete coordinates', async () => {
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true } as never)

    const wrapper = mountPage()
    await wrapper.get('.pick').trigger('click')
    await buttonByText(wrapper, '添加位置').trigger('click')
    await buttonByText(wrapper, '添加位置').trigger('click')

    const rows = wrapper.findAll('.coordinate-row')
    expect(rows).toHaveLength(2)
    const x = rows[0].findAll('input')
    await x[0].setValue('12.5')
    await x[1].setValue('-4')
    await x[2].setValue('0')

    await buttonByText(wrapper, '生成怪物').trigger('click')

    expect(command).toHaveBeenCalledWith('cheat.spawnEnemy', expect.objectContaining({
      enemyId: 'Crawler',
      pointIds: [],
      points: [{ pointId: undefined, x: 12.5, y: -4, z: 0 }],
    }))
  })

  it('sends only the spawn attributes that were filled', async () => {
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true } as never)

    const wrapper = mountPage()
    await wrapper.get('.pick').trigger('click')
    await buttonByText(wrapper, '添加位置').trigger('click')
    const coordinates = wrapper.findAll('.coordinate-row input')
    await coordinates[0].setValue('0')
    await coordinates[1].setValue('0')
    await coordinates[2].setValue('0')
    await openAttributes(wrapper)
    await wrapper.get('input[name="spawn-health"]').setValue('100000')
    await wrapper.get('input[name="spawn-move-speed"]').setValue('0')

    await buttonByText(wrapper, '生成怪物').trigger('click')

    expect(command).toHaveBeenCalledWith('cheat.spawnEnemy', expect.objectContaining({
      attributeOverrides: { health: 100000, moveSpeed: 0 },
    }))
  })

  it('debounces rapid coordinate edits into one final overlay update', async () => {
    vi.useFakeTimers()
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true } as never)

    const wrapper = mountPage()
    expect(command).toHaveBeenCalledWith('cheat.setSpawnPointOverlay', { visible: true, points: [] }, false)

    await buttonByText(wrapper, '添加位置').trigger('click')
    await vi.advanceTimersByTimeAsync(300)
    command.mockClear()

    const coordinates = wrapper.findAll('.coordinate-row input')
    await coordinates[0].setValue('5')
    await coordinates[1].setValue('6')
    await coordinates[2].setValue('0')
    await coordinates[2].setValue('7')

    await vi.advanceTimersByTimeAsync(299)
    expect(command).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(1)
    expect(command).toHaveBeenCalledTimes(1)
    expect(command).toHaveBeenCalledWith('cheat.setSpawnPointOverlay', {
      visible: true,
      points: [{ x: 5, y: 6, z: 7 }],
    }, false)
    expect((coordinates[2].element as HTMLInputElement).value).toBe('7')
    wrapper.unmount()
  })

  it('applies overlay visibility changes immediately and drops pending coordinate updates', async () => {
    vi.useFakeTimers()
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true } as never)

    const wrapper = mountPage()
    await buttonByText(wrapper, '添加位置').trigger('click')
    await vi.advanceTimersByTimeAsync(300)
    const coordinates = wrapper.findAll('.coordinate-row input')
    await coordinates[0].setValue('5')
    await coordinates[1].setValue('6')
    await coordinates[2].setValue('0')
    command.mockClear()

    await wrapper.get('input[name="show-spawn-points"]').setValue(false)
    expect(command).toHaveBeenCalledTimes(1)
    expect(command).toHaveBeenCalledWith('cheat.setSpawnPointOverlay', { visible: false, points: [] }, false)
    await vi.advanceTimersByTimeAsync(300)
    expect(command).toHaveBeenCalledTimes(1)

    command.mockClear()
    await wrapper.get('input[name="show-spawn-points"]').setValue(true)
    expect(command).toHaveBeenCalledTimes(1)
    expect(command).toHaveBeenCalledWith('cheat.setSpawnPointOverlay', {
      visible: true,
      points: [{ x: 5, y: 6, z: 0 }],
    }, false)
    wrapper.unmount()
  })

  it('clears the pending overlay timer when the page unmounts', async () => {
    vi.useFakeTimers()
    const store = useAppStore()
    store.connected = true
    store.catalog = { enemies: [crawler] }
    const command = vi.spyOn(store, 'command').mockResolvedValue({ success: true } as never)

    const wrapper = mountPage()
    await buttonByText(wrapper, '添加位置').trigger('click')
    await vi.advanceTimersByTimeAsync(300)
    const coordinates = wrapper.findAll('.coordinate-row input')
    await coordinates[0].setValue('5')
    await coordinates[1].setValue('6')
    await coordinates[2].setValue('0')
    command.mockClear()

    wrapper.unmount()
    expect(command).toHaveBeenCalledWith('cheat.setSpawnPointOverlay', { visible: false }, false)
    command.mockClear()
    await vi.advanceTimersByTimeAsync(1000)
    expect(command).not.toHaveBeenCalled()
  })
})
