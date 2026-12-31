import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import { enableAutoUnmount, flushPromises } from '@vue/test-utils'
import { mountWithTooltip } from './helpers/mount'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import GamePage from '../src/pages/GamePage.vue'
import { useAppStore } from '../src/stores/app'
import type { DesktopApi } from '../src/types'

enableAutoUnmount(afterEach)

function dispatchWheel(element: Element, deltaY: number) {
  const event = new WheelEvent('wheel', { deltaY, bubbles: true, cancelable: true })
  element.dispatchEvent(event)
  return event
}

function dispatchShortcut(element: EventTarget, key: string, ctrlKey = true) {
  const event = new KeyboardEvent('keydown', { key, ctrlKey, bubbles: true, cancelable: true })
  element.dispatchEvent(event)
  return event
}

describe('game page controls', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    window.loopstructorDesktop = { listEditorInstances: vi.fn(async () => []) } as unknown as DesktopApi
  })

  it('places refresh at the right edge of the game build heading', () => {
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: false, label: '等待选择游戏', reason: '', cheatAvailable: false, autoplayActive: false },
      logs: [],
    }

    const wrapper = mountWithTooltip(GamePage)
    const heading = wrapper.get('.game-location .section-heading')

    expect(wrapper.find('.page-heading').exists()).toBe(false)
    expect(heading.get('button').text()).toContain('刷新连接')
    expect(heading.get('button').classes()).toEqual(expect.arrayContaining(['btn', 'btn-outline']))
  })

  it('keeps the plugin block and the launch action inside the game build card', () => {
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: false, label: '等待选择游戏', reason: '', cheatAvailable: false, autoplayActive: false },
      logs: [],
    }

    const wrapper = mountWithTooltip(GamePage)
    const card = wrapper.get('.game-location')

    expect(wrapper.find('.plugin-section').exists()).toBe(false)
    expect(wrapper.find('.launch-band').exists()).toBe(false)
    expect(card.text()).toContain('游戏与插件')
    expect(card.get('.plugin-block').text()).toContain('AutoPlayer 插件')
    expect(card.get('.plugin-block .action-bar').text()).toContain('安装或修复')
    expect(card.get('.launch-row button.launch').text()).toContain('启动游戏')
    expect(card.get('.launch-row button.launch').attributes('disabled')).toBeDefined()
    expect(wrapper.findAll('.game-page > section')).toHaveLength(3)
    expect(wrapper.get('.game-language-section').text()).toContain('游戏语言')
  })

  it('switches the in-game language from a labeled dropdown', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 5, name: 'French', code: 'fr', displayName: 'Français' },
      { value: 9, name: 'Polish', code: 'pl', displayName: 'Język polski' },
    ]
    const cheatCommand = vi.fn(async (command: string, args: { value?: number } = {}) => command === 'cheat.queryGameLanguages'
      ? { success: true, message: '已读取游戏可用语言。', data: { current: 5, languages } }
      : { success: true, message: '游戏语言已切换，并写入游戏设置。', data: { current: args.value ?? 0, languages } })
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()

    const section = wrapper.get('.game-language-section')
    const select = section.get('select[name="game-language"]')
    expect(select.findAll('option').map((option) => option.text())).toEqual([
      '简体中文 - 简体中文',
      '法语 - Français',
      '波兰语 - Język polski',
    ])
    const shortcutHint = section.get('.language-shortcut-hint').text()
    expect(shortcutHint).toContain('Ctrl+A')
    expect(shortcutHint).toContain('上一种')
    expect(shortcutHint).toContain('Ctrl+D')
    expect(shortcutHint).toContain('下一种')
    expect((select.element as HTMLSelectElement).value).toBe('5')

    await select.setValue('0')
    await flushPromises()

    expect(cheatCommand).toHaveBeenCalledWith('cheat.queryGameLanguages', {})
    expect(cheatCommand).toHaveBeenCalledWith('cheat.setGameLanguage', { value: 0 })
  })

  it('switches the language dropdown with the mouse wheel', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 1, name: 'English', code: 'en-US', displayName: 'English' },
      { value: 5, name: 'French', code: 'fr', displayName: 'Français' },
    ]
    const cheatCommand = vi.fn(async (command: string, args: { value?: number } = {}) => command === 'cheat.queryGameLanguages'
      ? { success: true, message: '已读取游戏可用语言。', data: { current: 0, languages } }
      : { success: true, message: '游戏语言已切换。', data: { current: Number(args.value ?? 0), languages } })
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()
    const select = wrapper.get('select[name="game-language"]')
    expect((select.element as HTMLSelectElement).value).toBe('0')

    const down = dispatchWheel(select.element, 120)
    expect(down.defaultPrevented).toBe(true)
    await flushPromises()
    expect((select.element as HTMLSelectElement).value).toBe('1')
    expect(cheatCommand).toHaveBeenLastCalledWith('cheat.setGameLanguage', { value: 1 })

    const up = dispatchWheel(select.element, -120)
    expect(up.defaultPrevented).toBe(true)
    await flushPromises()
    expect((select.element as HTMLSelectElement).value).toBe('0')
    expect(cheatCommand).toHaveBeenLastCalledWith('cheat.setGameLanguage', { value: 0 })

    const switchCalls = cheatCommand.mock.calls.filter((call) => call[0] === 'cheat.setGameLanguage')
    const boundary = dispatchWheel(select.element, -120)
    expect(boundary.defaultPrevented).toBe(false)
    await flushPromises()
    expect(cheatCommand.mock.calls.filter((call) => call[0] === 'cheat.setGameLanguage')).toHaveLength(switchCalls.length)
  })

  it('updates the language dropdown when host status reports an in-game switch', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 1, name: 'English', code: 'en-US', displayName: 'English' },
      { value: 5, name: 'French', code: 'fr', displayName: 'Français' },
    ]
    const cheatCommand = vi.fn(async () => ({
      success: true,
      message: '已读取游戏可用语言。',
      data: { current: 5, languages },
    }))
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()
    const select = wrapper.get('select[name="game-language"]')
    expect((select.element as HTMLSelectElement).value).toBe('5')

    store.applySnapshot({ ...store.snapshot!, status: { gameLanguage: 1 } as never })
    await nextTick()

    expect((select.element as HTMLSelectElement).value).toBe('1')
  })

  it('queues rapid mouse-wheel changes while a language switch is pending', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 1, name: 'English', code: 'en-US', displayName: 'English' },
      { value: 2, name: 'Japanese', code: 'ja-JP', displayName: '日本語' },
    ]
    let releaseFirst!: () => void
    const firstPending = new Promise<void>((resolve) => { releaseFirst = resolve })
    let switchCount = 0
    const cheatCommand = vi.fn(async (command: string, args: { value?: number } = {}) => {
      if (command === 'cheat.queryGameLanguages') {
        return { success: true, message: '已读取游戏可用语言。', data: { current: 0, languages } }
      }
      switchCount += 1
      if (switchCount === 1) await firstPending
      return { success: true, message: '游戏语言已切换。', data: { current: Number(args.value ?? 0), languages } }
    })
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()
    const select = wrapper.get('select[name="game-language"]')
    dispatchWheel(select.element, 120)
    await nextTick()
    expect((select.element as HTMLSelectElement).value).toBe('1')
    dispatchWheel(select.element, 120)
    await nextTick()
    expect((select.element as HTMLSelectElement).value).toBe('2')
    expect(cheatCommand.mock.calls.filter((call) => call[0] === 'cheat.setGameLanguage')).toHaveLength(1)

    releaseFirst()
    await flushPromises()
    expect(cheatCommand.mock.calls
      .filter((call) => call[0] === 'cheat.setGameLanguage')
      .map((call) => call[1])).toEqual([{ value: 1 }, { value: 2 }])
    expect((select.element as HTMLSelectElement).value).toBe('2')
  })

  it('switches the language with Ctrl+A and Ctrl+D shortcuts', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 1, name: 'English', code: 'en-US', displayName: 'English' },
      { value: 5, name: 'French', code: 'fr', displayName: 'Français' },
    ]
    const cheatCommand = vi.fn(async (command: string, args: { value?: number } = {}) => command === 'cheat.queryGameLanguages'
      ? { success: true, message: '已读取游戏可用语言。', data: { current: 0, languages } }
      : { success: true, message: '游戏语言已切换。', data: { current: Number(args.value ?? 0), languages } })
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage, { attachTo: document.body })
    await flushPromises()
    const select = wrapper.get('select[name="game-language"]')

    const next = dispatchShortcut(select.element, 'd')
    expect(next.defaultPrevented).toBe(true)
    await flushPromises()
    expect((select.element as HTMLSelectElement).value).toBe('1')
    expect(cheatCommand).toHaveBeenLastCalledWith('cheat.setGameLanguage', { value: 1 })

    const previous = dispatchShortcut(window, 'a')
    expect(previous.defaultPrevented).toBe(true)
    await flushPromises()
    expect((select.element as HTMLSelectElement).value).toBe('0')
    expect(cheatCommand).toHaveBeenLastCalledWith('cheat.setGameLanguage', { value: 0 })

    const languageCalls = () => cheatCommand.mock.calls.filter((call) => call[0] === 'cheat.setGameLanguage')
    const callsAtBoundary = languageCalls().length
    const boundary = dispatchShortcut(window, 'a')
    expect(boundary.defaultPrevented).toBe(true)
    await flushPromises()
    expect(languageCalls()).toHaveLength(callsAtBoundary)

    const withoutCtrl = dispatchShortcut(window, 'd', false)
    expect(withoutCtrl.defaultPrevented).toBe(false)
    await flushPromises()
    expect(languageCalls()).toHaveLength(callsAtBoundary)

    const input = document.createElement('input')
    document.body.appendChild(input)
    try {
      const editable = dispatchShortcut(input, 'd')
      expect(editable.defaultPrevented).toBe(false)
      await flushPromises()
      expect(languageCalls()).toHaveLength(callsAtBoundary)
    } finally {
      input.remove()
    }
  })

  it('opens the in-game wish panel from the launch row', async () => {
    const cheatCommand = vi.fn(async () => ({ success: true, message: '正在打开愿望单界面。' }))
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      plugin: {
        state: 'enabled', bepInExPresent: true, bepInExCompatible: true,
        pluginVersion: '0.6.76', detail: '插件已启用',
      },
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()
    const button = wrapper.get('.wishlist-button')

    expect(button.text()).toContain('打开愿望单')
    expect(button.attributes('disabled')).toBeUndefined()
    await button.trigger('click')
    await flushPromises()

    expect(cheatCommand).toHaveBeenCalledWith('cheat.openWishPanel', {})
  })

  it('switches the wish panel win/lose branch before opening it', async () => {
    const cheatCommand = vi.fn(async () => ({ success: true, message: '已在游戏内打开愿望单界面。' }))
    window.loopstructorDesktop = {
      listEditorInstances: vi.fn(async () => []),
      cheatCommand,
    } as unknown as DesktopApi
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.147',
      settings: {} as never,
      connection: { trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive: false },
      logs: [],
    }
    store.connected = true

    const wrapper = mountWithTooltip(GamePage)
    await flushPromises()
    const branch = wrapper.get('.wishlist-branch')

    expect(branch.findAll('button').map((item) => item.text())).toEqual(['仅打开', '胜利', '失败'])
    await branch.get('[data-outcome="lose"]').trigger('click')
    await wrapper.get('.wishlist-button').trigger('click')
    await flushPromises()
    expect(cheatCommand).toHaveBeenCalledWith('cheat.openWishPanel', { outcome: 'lose' })

    await branch.get('[data-outcome="win"]').trigger('click')
    await wrapper.get('.wishlist-button').trigger('click')
    await flushPromises()
    expect(cheatCommand).toHaveBeenCalledWith('cheat.openWishPanel', { outcome: 'win' })
  })

  it('shows the selected Unity project, Bridge ownership, and Editor instances', () => {
    const store = useAppStore()
    store.snapshot = {
      protocolVersion: 1,
      version: '0.6.76',
      settings: {} as never,
      editorProject: {
        path: 'D:\\Unity Project\\Loopstructor2', valid: true, unityVersion: '2022.3.62f3c1',
        bridgeInstalled: true, message: 'Unity 工程可用，Editor 连接组件已安装。',
      },
      editorInstances: [{
        instanceId: 'editor-4321', kind: 'editor', processId: 4321,
        displayName: 'Unity Editor · Loopstructor2', projectPath: 'D:\\Unity Project\\Loopstructor2',
        unityVersion: '2022.3.62f3c1', gameVersion: '1.390', sceneName: 'StartGameScene',
        mode: 'editor-edit', runtimeReady: false, lastSeenAt: new Date().toISOString(),
      }],
      connection: { trusted: false, label: '等待选择游戏', reason: '', cheatAvailable: false, autoplayActive: false },
      logs: [],
    }

    const wrapper = mountWithTooltip(GamePage)

    expect(wrapper.get('.editor-section').text()).toContain('D:\\Unity Project\\Loopstructor2')
    expect(wrapper.get('.editor-section').text()).toContain('2022.3.62f3c1')
    expect(wrapper.get('.editor-instance-list').text()).toContain('Unity Editor · Loopstructor2')
    expect(wrapper.get('.editor-instance-list').text()).toContain('Edit Mode')
    expect(wrapper.get('.editor-instance-list').get('button').text()).toBe('连接')
  })
})
