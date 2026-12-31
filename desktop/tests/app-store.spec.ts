import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { useAppStore } from '../src/stores/app'
import { useUiStore } from '../src/stores/ui'
import type { DesktopApi, HostSnapshot, SaveBackupEntry } from '../src/types'

function snapshot(autoplayActive = false): HostSnapshot {
  return {
    protocolVersion: 1,
    version: '0.6.76',
    settings: {
      gameRoot: '', profileName: 'Default', continueExistingProfile: false, gameMode: 'normal',
      overrideGameSpeed: false, speedState: 0, maxRunMinutes: 60, skipStory: false,
      decisionPriority: 0, uiScaleMode: 'system', customUiScalePercent: 100, characterCfgIndex: 0,
      activeRoute: 'game', sidebarCollapsed: false, skinId: 'skyspine', gitHubOwner: 'yingyu4451',
      gitHubRepository: 'Loopstructor-2-QA-Tool',
    },
    connection: {
      trusted: true, label: '已连接游戏', reason: '', cheatAvailable: true, autoplayActive,
    },
    logs: [],
  }
}

describe('desktop application store', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('clears cached live cheat state when the game disconnects', () => {
    const store = useAppStore()
    store.applySnapshot(snapshot())
    store.cheatState = { enabled: true, baseGodMode: true }

    const disconnected = snapshot()
    disconnected.connection.trusted = false
    store.applySnapshot(disconnected)

    expect(store.cheatState).toBeUndefined()
    expect(store.cheatEnabled).toBe(false)
  })

  it('blocks mutation RPCs while an old automation session is active', async () => {
    const cheatCommand = vi.fn()
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot(true))

    const result = await store.command('cheat.grantVehicle', { vehicleId: 'Shell_L1' })

    expect(result).toBeUndefined()
    expect(cheatCommand).not.toHaveBeenCalled()
    expect(useUiStore().activeToast?.kind).toBe('warning')
  })

  it('blocks the reward chest bypass while automation is active', async () => {
    const cheatCommand = vi.fn()
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot(true))

    const result = await store.command('cheat.skipRewardChests')

    expect(result).toBeUndefined()
    expect(cheatCommand).not.toHaveBeenCalled()
  })

  it('persists the enemy hit flash duration', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const saved = await store.setEnemyHitFlash(1.2)

    expect(saved).toBeTruthy()
    expect(saveSettings).toHaveBeenCalledOnce()
    expect((saveSettings.mock.calls[0][0] as { enemyHitFlashSeconds?: number }).enemyHitFlashSeconds).toBe(1.2)
    expect(store.settings?.enemyHitFlashSeconds).toBe(1.2)
  })

  it('persists the reward chest bypass switch', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const saved = await store.setRewardChestBypass(true)

    expect(saved).toBeTruthy()
    expect(saveSettings).toHaveBeenCalledOnce()
    expect((saveSettings.mock.calls[0][0] as { rewardChestBypassEnabled?: boolean }).rewardChestBypassEnabled).toBe(true)
    expect(store.settings?.rewardChestBypassEnabled).toBe(true)
  })

  it('persists the game speed override and clamps the multiplier', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const cheatCommand = vi.fn(async () => ({ success: true, message: '', data: { timeSpeed: 20 } }))
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const saved = await store.setGameSpeed(true, 99)
    const override = saveSettings.mock.calls[0][0] as { gameSpeedOverrideEnabled?: boolean; gameSpeedValue?: number }

    expect(saved).toBeTruthy()
    expect(override.gameSpeedOverrideEnabled).toBe(true)
    expect(override.gameSpeedValue).toBe(20)
    expect(store.settings?.gameSpeedValue).toBe(20)
    expect(useUiStore().activeToast?.message ?? '').toContain('游戏速度')

    await store.setGameSpeed(false)
    const follow = saveSettings.mock.calls.at(-1)![0] as { gameSpeedOverrideEnabled?: boolean }
    expect(follow.gameSpeedOverrideEnabled).toBe(false)
  })

  it('loads the enabled in-game languages and switches through the cheat channel', async () => {
    const languages = [
      { value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' },
      { value: 5, name: 'French', code: 'fr', displayName: 'Français' },
    ]
    const cheatCommand = vi.fn(async (command: string) => command === 'cheat.queryGameLanguages'
      ? { success: true, message: '已读取游戏可用语言。', data: { current: 5, languages } }
      : { success: true, message: '游戏语言已切换为 简体中文，并写入游戏设置。', data: { current: 0, languages } })
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.refreshGameLanguages()
    expect(store.gameLanguages.map((language) => language.code)).toEqual(['zh', 'fr'])
    expect(store.gameLanguage).toBe(5)

    const switched = await store.setGameLanguage(0)
    expect(switched).toBe(true)
    expect(store.gameLanguage).toBe(0)
    expect(cheatCommand).toHaveBeenLastCalledWith('cheat.setGameLanguage', { value: 0 })
    expect(useUiStore().activeToast?.message ?? '').toContain('游戏语言')
  })

  it('blocks language switching while an automation session is active', async () => {
    const cheatCommand = vi.fn()
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot(true))

    const result = await store.setGameLanguage(0)

    expect(result).toBe(false)
    expect(cheatCommand).not.toHaveBeenCalled()
  })

  it('syncs the selected language from host status updates', () => {
    const store = useAppStore()
    const initial = snapshot()
    initial.status = { gameLanguage: 0 } as unknown as HostSnapshot['status']
    store.applySnapshot(initial)
    expect(store.gameLanguage).toBe(0)

    const switched = snapshot()
    switched.status = { gameLanguage: 5 } as unknown as HostSnapshot['status']
    store.applySnapshot(switched)

    expect(store.gameLanguage).toBe(5)
  })

  it('opens the in-game wish panel through the cheat channel', async () => {
    const cheatCommand = vi.fn(async () => ({
      success: true,
      message: '正在打开愿望单界面。',
      data: { wishPanelOpen: true, pending: true },
    }))
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const opened = await store.openWishPanel()

    expect(opened).toBe(true)
    expect(cheatCommand).toHaveBeenCalledWith('cheat.openWishPanel', {})
    expect(useUiStore().activeToast?.message ?? '').toContain('愿望单')
  })

  it('passes the selected win or lose branch when opening the wish panel', async () => {
    const cheatCommand = vi.fn(async () => ({
      success: true,
      message: '已在游戏内打开愿望单界面。',
      data: { wishPanelOpen: true },
    }))
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.openWishPanel('win')
    await store.openWishPanel('lose')

    expect(cheatCommand).toHaveBeenNthCalledWith(1, 'cheat.openWishPanel', { outcome: 'win' })
    expect(cheatCommand).toHaveBeenNthCalledWith(2, 'cheat.openWishPanel', { outcome: 'lose' })
  })

  it('blocks opening the wish panel while an automation session is active', async () => {
    const cheatCommand = vi.fn()
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot(true))

    const opened = await store.openWishPanel()

    expect(opened).toBe(false)
    expect(cheatCommand).not.toHaveBeenCalled()
  })

  it('persists route changes through the typed preload API', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.setRoute('settings')

    expect(store.route).toBe('settings')
    expect(saveSettings).toHaveBeenCalledOnce()
  })

  it('persists the game hotkey preference and refreshes plugin state', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const cheatCommand = vi.fn(async () => ({ success: true, message: '', data: { enabled: true, hotkeysEnabled: true } }))
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const saved = await store.setGameHotkeys(true)

    expect(saved?.gameHotkeysEnabled).toBe(true)
    expect(saveSettings).toHaveBeenCalledOnce()
    expect((saveSettings.mock.calls[0][0] as { gameHotkeysEnabled?: boolean }).gameHotkeysEnabled).toBe(true)
    expect(store.snapshot?.settings.gameHotkeysEnabled).toBe(true)
    expect(store.cheatState?.hotkeysEnabled).toBe(true)
    expect(useUiStore().activeToast?.message ?? '').toContain('快捷键')
  })

  it('persists the catalog pool preference and refreshes the cheat catalog', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const cheatCommand = vi.fn(async (command: string) => command === 'cheat.queryCatalog'
      ? { success: true, message: '', data: { poolMode: 'configured' } }
      : { success: true, message: '', data: { enabled: true } })
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const saved = await store.setCatalogPoolMode('configured')

    expect(saved?.catalogPoolMode).toBe('configured')
    expect((saveSettings.mock.calls[0][0] as { catalogPoolMode?: string }).catalogPoolMode).toBe('configured')
    expect(cheatCommand.mock.calls.map(call => call[0])).toEqual(['cheat.queryCatalog', 'cheat.queryState'])
    expect(store.catalog?.poolMode).toBe('configured')
    expect(useUiStore().activeToast?.message ?? '').toContain('游戏配置池')
  })

  it('persists persistent cheat toggles in display order', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.setPersistentCheat('enemyBuffsVisible', true)
    await store.setPersistentCheat('baseGodMode', true)
    await store.setPersistentCheat('mapSkipEnabled', true)
    await store.setPersistentCheat('baseGodMode', false)

    const last = saveSettings.mock.calls.at(-1)![0] as { persistentCheats?: string[] }
    expect(last.persistentCheats).toEqual(['mapSkipEnabled', 'enemyBuffsVisible'])
    expect(store.snapshot?.settings.persistentCheats).toEqual(['mapSkipEnabled', 'enemyBuffsVisible'])
  })

  it('serializes settings payloads before they cross the Electron bridge', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const cheatCommand = vi.fn(async () => ({ success: true, message: '', data: {} }))
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    const hostSnapshot = snapshot()
    hostSnapshot.settings.persistentCheats = ['mapSkipEnabled']
    store.applySnapshot(hostSnapshot)

    await store.setRoute('battle')
    await store.setCatalogPoolMode('configured')

    const payloads = saveSettings.mock.calls.map(call => call[0])
    expect(payloads.length).toBeGreaterThanOrEqual(2)
    for (const payload of payloads) {
      expect(() => structuredClone(payload)).not.toThrow()
      expect((payload as { persistentCheats?: string[] }).persistentCheats).toEqual(['mapSkipEnabled'])
    }
  })

  it('loads cheat catalogs silently when entering a cheat page', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const cheatCommand = vi.fn(async (command: string) => command === 'cheat.queryCatalog'
      ? { success: true, message: '', data: { relics: [] } }
      : { success: true, message: '', data: { enabled: true } })
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.setRoute('relics')

    expect(cheatCommand.mock.calls.map(call => call[0])).toEqual(['cheat.queryCatalog', 'cheat.queryState'])
    expect(store.catalog).toEqual({ relics: [] })
    expect(store.cheatState).toEqual({ enabled: true })
    expect(useUiStore().activeToast).toBeUndefined()
  })

  it('refreshes the relic catalog even when another cheat catalog is already cached', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    const relic = { id: 'Relic_Compass', enumName: 'Relic_Compass', name: '远行罗盘' }
    const cheatCommand = vi.fn(async (command: string) => command === 'cheat.queryCatalog'
      ? { success: true, message: '', data: { relics: [relic] } }
      : { success: true, message: '', data: { enabled: true, ownedRelics: [] } })
    window.loopstructorDesktop = { saveSettings, cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())
    store.catalog = { vehicles: [] }

    await store.setRoute('relics')

    expect(cheatCommand.mock.calls.map(call => call[0])).toEqual(['cheat.queryCatalog', 'cheat.queryState'])
    expect(store.catalogItems('relics')).toEqual([relic])
  })

  it('loads cheat catalogs when a game connects while a cheat page is open', async () => {
    const cheatCommand = vi.fn(async (command: string) => command === 'cheat.queryCatalog'
      ? { success: true, message: '', data: { vehicles: [] } }
      : { success: true, message: '', data: { enabled: true } })
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    const disconnected = snapshot()
    disconnected.settings.activeRoute = 'vehicles'
    disconnected.connection.trusted = false
    store.applySnapshot(disconnected)

    store.applySnapshot(snapshot())
    await vi.waitFor(() => expect(cheatCommand).toHaveBeenCalledTimes(2))

    expect(cheatCommand.mock.calls.map(call => call[0])).toEqual(['cheat.queryCatalog', 'cheat.queryState'])
    expect(useUiStore().activeToast).toBeUndefined()
  })

  it('keeps the selected route when a stale Host snapshot arrives', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.setRoute('settings')
    store.applySnapshot(snapshot())

    expect(store.route).toBe('settings')
  })

  it('does not navigate away when route persistence fails', async () => {
    const saveSettings = vi.fn(async () => { throw new Error('disk unavailable') })
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.setRoute('saves')

    expect(store.route).toBe('saves')
  })

  it('preserves the renderer route when saving a stale settings draft', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())
    await store.setRoute('settings')

    const staleDraft = { ...store.settings!, activeRoute: 'game' as const }
    await store.saveSettings(staleDraft, false)

    expect(store.route).toBe('settings')
    expect(saveSettings.mock.calls.at(-1)?.[0].activeRoute).toBe('settings')
    expect(store.settings?.activeRoute).toBe('settings')
  })

  it('persists the selected skin with the current renderer route', async () => {
    const saveSettings = vi.fn(async (settings) => settings)
    window.loopstructorDesktop = { saveSettings } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())
    await store.setRoute('settings')

    await store.saveSettings({ ...store.settings!, skinId: 'skyspine' }, false)

    expect(saveSettings.mock.calls.at(-1)?.[0].skinId).toBe('skyspine')
    expect(saveSettings.mock.calls.at(-1)?.[0].activeRoute).toBe('settings')
    expect(store.settings?.skinId).toBe('skyspine')
  })

  it('exposes the restored automation controls through the preload API', async () => {
    const startAutomation = vi.fn(async () => ({ success: true, message: 'started' }))
    window.loopstructorDesktop = { startAutomation } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const response = await store.startAutomation()

    expect(response?.success).toBe(true)
    expect(startAutomation).toHaveBeenCalledOnce()
  })

  it('confirms one selected backup before sending the restore request', async () => {
    const backup: SaveBackupEntry = {
      id: '第01章-第003关-20260901-120000', chapter: 1, level: 3,
      createdAt: '2026-09-01T12:00:00+08:00', fileCount: 4, totalBytes: 1024, isLatest: true,
    }
    const restoreSaveBackup = vi.fn(async () => ({
      success: true, backupId: backup.id, targetDirectory: 'C:\\Saves', gameRestarted: true,
      message: '读档完成', backups: [backup],
    }))
    window.loopstructorDesktop = { restoreSaveBackup } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    const pending = store.restoreSaveBackup(backup)
    expect(useUiStore().confirmDialog?.title).toBe('关闭游戏并读取存档')
    useUiStore().resolveConfirm(true)
    await pending

    expect(restoreSaveBackup).toHaveBeenCalledOnce()
    expect(restoreSaveBackup).toHaveBeenCalledWith(backup.id)
  })

  it('asks before closing the entire QA tool to install an update', async () => {
    const inspectUpdateProcesses = vi.fn(async () => ({ gameRunning: false, processIds: [] }))
    const applyUpdate = vi.fn(async () => ({ success: true, message: 'started' }))
    window.loopstructorDesktop = { inspectUpdateProcesses, applyUpdate } as unknown as DesktopApi
    const store = useAppStore()
    const current = snapshot()
    current.update = {
      success: true, currentVersion: '0.6.76', latestVersion: '0.6.77', updateAvailable: true,
      message: 'v0.6.77 可用',
    }
    store.applySnapshot(current)

    const pending = store.installUpdate()
    await vi.waitFor(() => expect(useUiStore().confirmDialog).toBeTruthy())

    expect(useUiStore().confirmDialog).toMatchObject({
      title: '关闭工具并更新',
      confirmText: '关闭工具并更新',
      cancelText: '暂不更新',
    })
    expect(useUiStore().confirmDialog?.message).toContain('后台 Host')
    expect(applyUpdate).not.toHaveBeenCalled()
    useUiStore().resolveConfirm(false)
    await pending
    expect(applyUpdate).not.toHaveBeenCalled()
  })

  it('uses one confirmation before closing the game and the QA tool', async () => {
    const inspectUpdateProcesses = vi.fn(async () => ({ gameRunning: true, processIds: [4321] }))
    const closeGameForUpdate = vi.fn(async () => ({ success: true, remainingProcessIds: [], message: 'closed' }))
    const applyUpdate = vi.fn(async () => ({ success: true, message: 'started' }))
    window.loopstructorDesktop = { inspectUpdateProcesses, closeGameForUpdate, applyUpdate } as unknown as DesktopApi
    const store = useAppStore()
    const current = snapshot()
    current.update = {
      success: true, currentVersion: '0.6.76', latestVersion: '0.6.77', updateAvailable: true,
      message: 'v0.6.77 可用',
    }
    store.applySnapshot(current)

    const pending = store.installUpdate()
    await vi.waitFor(() => expect(useUiStore().confirmDialog?.title).toBe('关闭游戏与工具并更新'))
    expect(useUiStore().confirmDialog?.message).toContain('PID 4321')
    expect(useUiStore().confirmDialog?.cancelText).toBe('暂不更新')
    useUiStore().resolveConfirm(true)
    await pending

    expect(closeGameForUpdate).toHaveBeenCalledOnce()
    expect(applyUpdate).toHaveBeenCalledOnce()
    expect(useUiStore().confirmDialog).toBeUndefined()
  })

  it('loads cached catalog and run data while the game is disconnected', async () => {
    const readDataCache = vi.fn(async () => ({
      available: true,
      updatedAtUtc: '2026-12-29T04:30:00Z',
      sourceKind: 'game',
      sourceRoot: 'C:\\Games\\One',
      buildLabel: '1.493',
      entries: {
        'cheat.queryCatalog': { vehicles: [{ id: 'Shell_L1', name: '猎犬 T-05' }], relics: [{ id: 'R1', name: '遗物' }] },
        'cheat.queryState': { enabled: true, ownedConsumables: [{ disposableId: 'D1', count: 2 }] },
        'cheat.queryVehicles': { vehicles: [{ vehicleId: 7, name: '猎犬 T-05' }] },
        'cheat.queryEnemies': { enemies: [{ runtimeId: 9, name: '普通杂鱼' }] },
        'cheat.queryGameLanguages': { current: 0, languages: [{ value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' }] },
        'cheat.queryRunEvents': { inRun: true, libraries: [] },
        'flow.readProgress': { available: true, progress: { segmentId: 'S1' } },
        'automation.querySetup': { modes: [], characters: [] },
      },
    }))
    window.loopstructorDesktop = { readDataCache } as unknown as DesktopApi
    const store = useAppStore()
    const disconnected = snapshot()
    disconnected.connection.trusted = false
    store.applySnapshot(disconnected)
    store.initialized = true

    store.afterSnapshotApplied(false)
    await vi.waitFor(() => expect(store.cacheActive).toBe(true))

    expect(readDataCache).toHaveBeenCalledOnce()
    expect(store.catalogItems('vehicles')).toEqual([{ id: 'Shell_L1', name: '猎犬 T-05' }])
    expect(store.cheatState).toMatchObject({ enabled: true })
    expect(store.vehicles).toHaveLength(1)
    expect(store.enemies).toHaveLength(1)
    expect(store.gameLanguage).toBe(0)
    expect(store.runEventsCatalog).toMatchObject({ inRun: true })
    expect(store.flowProgress).toMatchObject({ available: true })
    expect(store.automationSetup).toEqual({ modes: [], characters: [] })
    expect(store.cheatEnabled).toBe(false)

    store.applySnapshot(disconnected)
    expect(store.cheatState).toMatchObject({ enabled: true })
    expect(readDataCache).toHaveBeenCalledOnce()
  })

  it('does not send live cheat commands when only cached data is available', async () => {
    const cheatCommand = vi.fn()
    window.loopstructorDesktop = { cheatCommand } as unknown as DesktopApi
    const store = useAppStore()
    const disconnected = snapshot()
    disconnected.connection.trusted = false
    store.applySnapshot(disconnected)

    const result = await store.command('cheat.grantVehicle', { vehicleId: 'Shell_L1' })

    expect(result).toBeUndefined()
    expect(cheatCommand).not.toHaveBeenCalled()
    expect(useUiStore().activeToast?.kind).toBe('warning')
  })

  it('warms every cached page query after a connection', async () => {
    const languageData = { current: 0, languages: [{ value: 0, name: 'SimplifiedChinese', code: 'zh', displayName: '简体中文' }] }
    const setup = { success: true, message: '', data: { modes: [{ id: 'm' }], characters: [] } }
    const flow = { available: true, progress: { segmentId: 'S1' } }
    const cheatCommand = vi.fn(async (command: string) => ({
      success: true,
      message: '',
      data: command === 'cheat.queryCatalog' ? { vehicles: [{ id: 'V1' }] }
        : command === 'cheat.queryState' ? { enabled: true }
          : command === 'cheat.queryVehicles' ? { vehicles: [{ vehicleId: 1 }] }
            : command === 'cheat.queryEnemies' ? { enemies: [{ runtimeId: 2 }] }
              : command === 'cheat.queryGameLanguages' ? languageData
                : command === 'cheat.queryRunEvents' ? { inRun: true }
                  : {},
    }))
    const queryAutomationSetup = vi.fn(async () => setup)
    const readFlowProgress = vi.fn(async () => flow)
    window.loopstructorDesktop = { cheatCommand, queryAutomationSetup, readFlowProgress } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())

    await store.warmOfflineCache()

    expect(cheatCommand.mock.calls.map(call => call[0])).toEqual([
      'cheat.queryCatalog', 'cheat.queryState', 'cheat.queryVehicles', 'cheat.queryEnemies', 'cheat.queryGameLanguages', 'cheat.queryRunEvents',
    ])
    expect(store.catalogItems('vehicles')).toHaveLength(1)
    expect(store.cheatState).toMatchObject({ enabled: true })
    expect(store.vehicles).toHaveLength(1)
    expect(store.enemies).toHaveLength(1)
    expect(store.gameLanguage).toBe(0)
    expect(store.runEventsCatalog).toMatchObject({ inRun: true })
    expect(store.automationSetup).toEqual(setup.data)
    expect(store.flowProgress).toEqual(flow)
    expect(useUiStore().activeToast).toBeUndefined()
  })

  it('keeps live data when refreshCache is called while connected', async () => {
    const readDataCache = vi.fn(async () => ({
      available: true,
      entries: { 'cheat.queryCatalog': { vehicles: [{ id: 'cached' }] } },
    }))
    window.loopstructorDesktop = { readDataCache } as unknown as DesktopApi
    const store = useAppStore()
    store.applySnapshot(snapshot())
    store.catalog = { vehicles: [{ id: 'live' }] }

    await store.refreshCache()

    expect(readDataCache).not.toHaveBeenCalled()
    expect(store.catalogItems('vehicles')[0].id).toBe('live')
  })
})
