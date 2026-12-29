import { createPinia, setActivePinia } from 'pinia'
import { flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { mountWithTooltip } from './helpers/mount'
import EventsPage from '../src/pages/EventsPage.vue'
import { useAppStore } from '../src/stores/app'
import type { ControlResponse, DesktopApi, HostSnapshot } from '../src/types'

function snapshot(): HostSnapshot {
  return {
    protocolVersion: 1,
    version: '0.6.120',
    settings: {} as never,
    connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
    logs: [],
  }
}

function catalog(overrides: Record<string, unknown> = {}) {
  return {
    inRun: true,
    runEventActive: false,
    panelOpen: false,
    node: { selected: true, position: '3:2', isEventNode: true },
    direct: { available: true, reason: '' },
    libraries: [{
      id: 'a010_events',
      current: true,
      groups: [{
        id: 'a010_gray_market',
        name: '灰市',
        maxTriggersPerRun: 1,
        canEnter: true,
        events: [{
          id: 'a010_gray_maket',
          title: '铸轨者灰市',
          options: [
            { index: 0, id: 'upgrade_l1', text: '上交 2 辆 Lv.1 战车，升级 1 辆 Lv.1 战车', condition: '需要至少 3 辆 Lv.1 战车。' },
            { index: 1, id: 'leave', text: '离开', condition: '' },
          ],
        }],
      }],
    }],
    ...overrides,
  }
}

function response(data: unknown): ControlResponse {
  return { success: true, message: 'ok', data: data as Record<string, any> }
}

function wheel(element: Element, deltaY: number) {
  const event = new WheelEvent('wheel', { deltaY, bubbles: true, cancelable: true })
  element.dispatchEvent(event)
  return event
}

describe('event trigger page', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    window.loopstructorDesktop = {} as unknown as DesktopApi
  })

  it('lists libraries, groups, events, and option text', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const command = vi.spyOn(store, 'command').mockResolvedValue(response(catalog()))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()

    expect(command).toHaveBeenCalledWith('cheat.queryRunEvents', {}, false)
    expect(wrapper.get('[name="event-library"]').text()).toContain('a010_events')
    expect(wrapper.get('[name="event-group"]').text()).toContain('a010_gray_market')
    expect(wrapper.get('.event-card').text()).toContain('铸轨者灰市')
    expect(wrapper.get('.event-option-list').text()).toContain('上交 2 辆 Lv.1 战车')
    expect(wrapper.get('.event-option-list').text()).toContain('需要至少 3 辆 Lv.1 战车。')
    expect(wrapper.get('.event-hint').text()).toContain('已选中事件节点')
  })

  it('triggers the selected group through the cheat command', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const command = vi.spyOn(store, 'command').mockImplementation(async (name) =>
      name === 'cheat.queryRunEvents'
        ? response(catalog())
        : response({ libraryId: 'a010_events', groupId: 'a010_gray_market', eventCount: 1, state: 'Interactive' }))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()
    await wrapper.get('.trigger-manual').trigger('click')
    await flushPromises()

    expect(command).toHaveBeenCalledWith('cheat.triggerRunEvent', {
      libraryId: 'a010_events',
      groupId: 'a010_gray_market',
    })
    expect(command).toHaveBeenCalledTimes(3)
  })

  it('triggers directly without selecting any map node', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const directCatalog = catalog({ node: { selected: false, position: '', isEventNode: false } })
    const command = vi.spyOn(store, 'command').mockImplementation(async (name) =>
      name === 'cheat.queryRunEvents'
        ? response(directCatalog)
        : response({ libraryId: 'a010_events', groupId: 'a010_gray_market', direct: true }))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()

    expect(wrapper.get('.event-hint').text()).toContain('不依赖地图节点')
    expect(wrapper.get('.trigger-manual').attributes('disabled')).toBeDefined()
    const direct = wrapper.get('.trigger-direct')
    expect(direct.attributes('disabled')).toBeUndefined()
    await direct.trigger('click')
    await flushPromises()

    expect(command).toHaveBeenCalledWith('cheat.triggerRunEvent', {
      libraryId: 'a010_events',
      groupId: 'a010_gray_market',
      direct: true,
    })
  })

  it('explains why direct triggering is unavailable', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    vi.spyOn(store, 'command').mockResolvedValue(response(catalog({
      node: { selected: false, position: '', isEventNode: false },
      direct: { available: false, reason: '当前游戏版本缺少事件沙盒需要的收尾入口。' },
    })))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()

    expect(wrapper.get('.event-hint').text()).toContain('事件沙盒')
    expect(wrapper.get('.trigger-direct').attributes('disabled')).toBeDefined()
    expect(wrapper.get('.trigger-manual').attributes('disabled')).toBeDefined()
  })

  it('marks an exhausted group and keeps the trigger disabled', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const exhausted = catalog()
    exhausted.libraries[0].groups[0].canEnter = false
    vi.spyOn(store, 'command').mockResolvedValue(response(exhausted))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()

    expect(wrapper.get('[name="event-group"]').text()).toContain('已达上限')
    expect(wrapper.get('.event-hint').text()).toContain('触发上限')
    expect(wrapper.get('.trigger-direct').attributes('disabled')).toBeDefined()
    expect(wrapper.get('.trigger-manual').attributes('disabled')).toBeDefined()
  })

  it('shows the Chinese group name by default and enum names only in the group dropdown options', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    vi.spyOn(store, 'command').mockResolvedValue(response(catalog()))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()

    expect(wrapper.findAll('.select-labeled-value').map((item) => item.text())).toEqual([
      '灰市',
    ])
    expect(wrapper.findAll('select[name="event-library"] option').map((item) => item.text())).toEqual([
      'a010_events（当前层）',
    ])
    expect(wrapper.findAll('select[name="event-group"] option').map((item) => item.text())).toEqual([
      '灰市（a010_gray_market）',
    ])
    expect(wrapper.get('.event-card h3').text()).toBe('铸轨者灰市')
    expect(wrapper.get('.event-card').text()).toContain('a010_gray_maket')

    const groupLabel = wrapper.get('.select-labeled')
    await wrapper.get('select[name="event-group"]').trigger('mousedown')
    expect(groupLabel.classes()).toContain('open')
    await wrapper.get('select[name="event-group"]').trigger('change')
    expect(groupLabel.classes()).not.toContain('open')
  })

  it('cycles the event library and group selects with the mouse wheel', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const multiple = catalog({
      libraries: [
        {
          id: 'library_a',
          current: true,
          groups: [
            { id: 'group_a1', maxTriggersPerRun: 1, canEnter: true, events: [] },
            { id: 'group_a2', maxTriggersPerRun: 0, canEnter: true, events: [] },
          ],
        },
        {
          id: 'library_b',
          current: false,
          groups: [{ id: 'group_b1', maxTriggersPerRun: 2, canEnter: true, events: [] }],
        },
      ],
    })
    vi.spyOn(store, 'command').mockResolvedValue(response(multiple))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()
    const library = wrapper.get('select[name="event-library"]')
    const group = wrapper.get('select[name="event-group"]')
    expect((library.element as HTMLSelectElement).value).toBe('library_a')
    expect((group.element as HTMLSelectElement).value).toBe('group_a1')

    const down = wheel(library.element, 120)
    expect(down.defaultPrevented).toBe(true)
    await nextTick()
    expect((library.element as HTMLSelectElement).value).toBe('library_b')
    const groupAfterFirst = wrapper.get('select[name="event-group"]')
    expect((groupAfterFirst.element as HTMLSelectElement).value).toBe('group_b1')

    const up = wheel(library.element, -120)
    expect(up.defaultPrevented).toBe(true)
    await nextTick()
    expect((library.element as HTMLSelectElement).value).toBe('library_a')
    const groupAfterReturn = wrapper.get('select[name="event-group"]')
    expect((groupAfterReturn.element as HTMLSelectElement).value).toBe('group_a1')

    wheel(groupAfterReturn.element, 120)
    await nextTick()
    expect((wrapper.get('select[name="event-group"]').element as HTMLSelectElement).value).toBe('group_a2')
    expect(wrapper.get('.event-group-meta').text()).toContain('不限')
  })

  it('stops at select boundaries without scrolling the page', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const multiple = catalog({
      libraries: [{
        id: 'library_a',
        current: true,
        groups: [
          { id: 'group_a1', maxTriggersPerRun: 1, canEnter: true, events: [] },
          { id: 'group_a2', maxTriggersPerRun: 1, canEnter: true, events: [] },
        ],
      }],
    })
    vi.spyOn(store, 'command').mockResolvedValue(response(multiple))

    const wrapper = mountWithTooltip(EventsPage)
    await flushPromises()
    const library = wrapper.get('select[name="event-library"]')
    const group = wrapper.get('select[name="event-group"]')

    const singleOption = wheel(library.element, 120)
    expect(singleOption.defaultPrevented).toBe(false)
    expect((library.element as HTMLSelectElement).value).toBe('library_a')

    const firstBoundary = wheel(group.element, -120)
    expect(firstBoundary.defaultPrevented).toBe(true)
    expect((group.element as HTMLSelectElement).value).toBe('group_a1')

    wheel(group.element, 120)
    await nextTick()
    expect((group.element as HTMLSelectElement).value).toBe('group_a2')
    const lastBoundary = wheel(group.element, 120)
    expect(lastBoundary.defaultPrevented).toBe(true)
    expect((group.element as HTMLSelectElement).value).toBe('group_a2')
  })

  it('keeps the selected event library and group after switching away and back', async () => {
    const store = useAppStore()
    store.connected = true
    store.snapshot = snapshot()
    const multiple = catalog({
      libraries: [
        {
          id: 'library_a',
          current: true,
          groups: [
            { id: 'group_a1', maxTriggersPerRun: 1, canEnter: true, events: [] },
            { id: 'group_a2', maxTriggersPerRun: 1, canEnter: true, events: [] },
          ],
        },
        {
          id: 'library_b',
          current: false,
          groups: [
            { id: 'group_b1', maxTriggersPerRun: 1, canEnter: true, events: [] },
            { id: 'group_b2', maxTriggersPerRun: 1, canEnter: true, events: [] },
          ],
        },
      ],
    })
    vi.spyOn(store, 'command').mockResolvedValue(response(multiple))

    const first = mountWithTooltip(EventsPage)
    await flushPromises()
    await first.get('select[name="event-library"]').setValue('library_b')
    await first.get('select[name="event-group"]').setValue('group_b2')
    first.unmount()

    const second = mountWithTooltip(EventsPage)
    await flushPromises()
    expect((second.get('select[name="event-library"]').element as HTMLSelectElement).value).toBe('library_b')
    expect((second.get('select[name="event-group"]').element as HTMLSelectElement).value).toBe('group_b2')
    second.unmount()
  })
})
