import { defineStore } from 'pinia'
import { cloneSettings } from '../settings-clone'
import type { AutomationSetup, CatalogItem, CatalogPoolMode, ControlResponse, EditorBridgeInstance, FlowProgressResponse, GameLanguageOption, HostLogEntry, HostSnapshot, ManagerSettings, OfflineDataCache, PageSearchKey, PersistentCheatOption, RouteKey, SaveBackupCatalog, SaveBackupEntry, SaveRestoreResponse, SpawnDraft, StarredSaveActionResponse, StarredSaveEntry, WishPanelOutcome } from '../types'
import { useUiStore } from './ui'

const persistentCheatOrder: PersistentCheatOption[] = ['baseGodMode', 'mapSkipEnabled', 'enemyIdsVisible', 'enemyBuffsVisible']
const mutationCommands = new Set([
  'cheat.grantVehicle', 'cheat.grantVehicleAllLevels', 'cheat.removeVehicle', 'cheat.clearFieldVehicles', 'cheat.clearBackpackVehicles',
  'cheat.grantDisposable', 'cheat.clearConsumables',
  'cheat.grantCatapultPoint', 'cheat.removeCatapultPoint', 'cheat.clearBackpackCatapultPoints',
  'cheat.removeFieldCatapultPoint', 'cheat.clearFieldCatapultPoints', 'cheat.setFieldCatapultDeleteMode',
  'cheat.setBaseGodMode', 'cheat.endWave', 'cheat.triggerRunEvent', 'cheat.clearEnemies', 'cheat.skipRewardPopup', 'cheat.skipRewardChests',
  'cheat.modifyVehicle', 'cheat.setVehicleEnchantment', 'cheat.modifyEnemy', 'cheat.grantRelic',
  'cheat.grantAllRelics', 'cheat.removeRelic', 'cheat.removeAllRelics', 'cheat.spawnEnemy',
  'cheat.setMapSkipEnabled', 'cheat.setSpawnPointCapture', 'cheat.removeSpawnPoint', 'cheat.clearSpawnPoints',
  'cheat.setCatalogPoolMode', 'cheat.setGameLanguage', 'cheat.openWishPanel',
])
const cheatRoutes = new Set<RouteKey>(['vehicles', 'items', 'relics', 'battle', 'events', 'objects', 'spawn'])
const routeKeys: readonly RouteKey[] = ['game', 'saves', 'autoplay', 'vehicles', 'items', 'relics', 'battle', 'events', 'objects', 'spawn', 'flowtest', 'diagnostics', 'settings']

function isRouteKey(value: unknown): value is RouteKey {
  return typeof value === 'string' && (routeKeys as readonly string[]).includes(value)
}

export const useAppStore = defineStore('app', {
  state: () => ({
    snapshot: undefined as HostSnapshot | undefined,
    catalog: undefined as Record<string, any> | undefined,
    cheatState: undefined as Record<string, any> | undefined,
    vehicles: [] as Record<string, any>[],
    enemies: [] as Record<string, any>[],
    runEventsCatalog: undefined as Record<string, any> | undefined,
    dataCache: undefined as OfflineDataCache | undefined,
    cacheLoadAttempted: false,
    initialized: false,
    gameLanguages: [] as GameLanguageOption[],
    gameLanguage: undefined as number | undefined,
    gameLanguageError: '',
    automationSetup: undefined as AutomationSetup | undefined,
    flowProgress: undefined as FlowProgressResponse | undefined,
    saveBackupCatalog: undefined as SaveBackupCatalog | undefined,
    currentRoute: 'game' as RouteKey,
    routeInitialized: false,
    connected: false,
    removeHostEvent: undefined as (() => void) | undefined,
    searchTerms: {
      vehicle: '',
      enchantment: '',
      consumable: '',
      catapult: '',
      relic: '',
      enemy: '',
    } as Record<PageSearchKey, string>,
    spawnSelectedEnemyId: '',
    eventLibraryId: '',
    eventGroupId: '',
    spawnDraft: {
      followLevel: true,
      level: 1,
      count: 1,
      radius: 0,
      showSpawnPoints: true,
      overrides: {
        health: '',
        moveSpeed: '',
        generalAttackDamage: '',
        attackRange: '',
      },
      points: [],
    } as SpawnDraft,
  }),
  getters: {
    settings: (state): ManagerSettings | undefined => state.snapshot?.settings,
    route: (state): RouteKey => state.currentRoute,
    writeLocked: (state): boolean => state.snapshot?.connection.autoplayActive === true,
    cheatEnabled: (state): boolean => state.connected && (state.cheatState?.enabled === true || state.snapshot?.status?.cheatModeEnabled === true),
    cacheActive: (state): boolean => !state.connected && state.dataCache?.available === true,
    catalogItems: (state) => (key: string): CatalogItem[] => (state.catalog?.[key] ?? []) as CatalogItem[],
  },
  actions: {
    async initialize() {
      const ui = useUiStore()
      this.removeHostEvent = window.loopstructorDesktop.onHostEvent((message) => {
        if (message.event === 'snapshot') {
          const wasConnected = this.connected
          this.applySnapshot(message.payload as HostSnapshot)
          this.afterSnapshotApplied(wasConnected)
        }
        else if (message.event === 'log' && this.snapshot) {
          this.snapshot.logs = [...this.snapshot.logs, message.payload as HostLogEntry].slice(-600)
        } else if (message.event === 'hostExit') {
          const connection = this.snapshot?.connection
          this.connected = false
          this.catalog = undefined
          this.cheatState = undefined
          this.vehicles = []
          this.enemies = []
          this.gameLanguages = []
          this.gameLanguage = undefined
          this.gameLanguageError = ''
          this.automationSetup = undefined
          this.flowProgress = undefined
          this.runEventsCatalog = undefined
          this.dataCache = undefined
          if (this.snapshot && connection) {
            this.snapshot = {
              ...this.snapshot,
              connection: { ...connection, trusted: false, label: '.NET Host 已退出', autoplayActive: false },
            }
          }
          ui.toast('.NET Host 已退出，请重新启动工具。', 'error')
        }
        else if (message.event === 'hostDiagnostic') console.warn(message.payload?.message)
      })
      const snapshot = await ui.run(() => window.loopstructorDesktop.getSnapshot())
      this.initialized = true
      if (snapshot) {
        const wasConnected = this.connected
        this.applySnapshot(snapshot)
        this.afterSnapshotApplied(wasConnected)
      }
    },
    applySnapshot(snapshot: HostSnapshot) {
      const becameConnected = !this.connected && snapshot.connection.trusted
      if (!this.routeInitialized) {
        const savedRoute = snapshot.settings.activeRoute
        this.currentRoute = isRouteKey(savedRoute) ? savedRoute : 'game'
        this.routeInitialized = true
      }
      if (!isRouteKey(this.currentRoute)) this.currentRoute = 'game'
      this.snapshot = snapshot
      this.connected = snapshot.connection.trusted
      const statusLanguage = snapshot.status?.gameLanguage
      if (this.connected && typeof statusLanguage === 'number') {
        this.gameLanguage = statusLanguage
        this.gameLanguageError = ''
      }
      if (!snapshot.connection.trusted && !this.dataCache?.available) {
        this.cheatState = undefined
        this.gameLanguages = []
        this.gameLanguage = undefined
        this.gameLanguageError = ''
      }
      if (becameConnected && cheatRoutes.has(this.currentRoute)) {
        void this.refreshCheat(false)
      }
    },
    afterSnapshotApplied(wasConnected: boolean) {
      if (!this.initialized) return
      if (this.connected) {
        this.dataCache = undefined
        this.cacheLoadAttempted = false
        if (!wasConnected) void this.warmOfflineCache()
        return
      }
      if (wasConnected || !this.cacheLoadAttempted) void this.refreshCache()
    },
    applyQueryResponse(command: string, data: any, status?: HostSnapshot['status']) {
      if (status && this.snapshot) this.snapshot.status = status
      if (!data || typeof data !== 'object') return
      if (command === 'cheat.queryCatalog') this.catalog = data
      else if (command === 'cheat.queryState') this.cheatState = data
      else if (command === 'cheat.queryVehicles') this.vehicles = Array.isArray(data.vehicles) ? data.vehicles : []
      else if (command === 'cheat.queryEnemies') this.enemies = Array.isArray(data.enemies) ? data.enemies : []
      else if (command === 'cheat.queryGameLanguages') this.applyGameLanguageData(data)
      else if (command === 'cheat.queryRunEvents') this.runEventsCatalog = data
    },
    async refreshCache() {
      this.cacheLoadAttempted = true
      if (this.connected) return
      const api = window.loopstructorDesktop
      if (!api || typeof api.readDataCache !== 'function') return
      try {
        const cache = await api.readDataCache()
        if (this.connected) return
        if (!cache?.available) {
          this.dataCache = undefined
          return
        }
        this.dataCache = cache
        const entries = cache.entries ?? {}
        if (entries['cheat.queryCatalog']) this.catalog = entries['cheat.queryCatalog']
        if (entries['cheat.queryState']) this.cheatState = entries['cheat.queryState']
        const vehicles = entries['cheat.queryVehicles']
        if (vehicles) this.vehicles = Array.isArray(vehicles.vehicles) ? vehicles.vehicles : []
        const enemies = entries['cheat.queryEnemies']
        if (enemies) this.enemies = Array.isArray(enemies.enemies) ? enemies.enemies : []
        if (entries['cheat.queryGameLanguages']) this.applyGameLanguageData(entries['cheat.queryGameLanguages'])
        if (entries['cheat.queryRunEvents']) this.runEventsCatalog = entries['cheat.queryRunEvents']
        if (entries['flow.readProgress']) this.flowProgress = entries['flow.readProgress'] as FlowProgressResponse
        if (entries['automation.querySetup']) this.automationSetup = entries['automation.querySetup'] as AutomationSetup
      } catch {
        // Host 尚未启动或缓存不可读时保持当前界面。
      }
    },
    async warmOfflineCache() {
      if (!this.connected) return
      const api = window.loopstructorDesktop
      if (!api || typeof api.cheatCommand !== 'function') return
      const commands = cheatRoutes.has(this.currentRoute)
        ? ['cheat.queryVehicles', 'cheat.queryEnemies', 'cheat.queryGameLanguages', 'cheat.queryRunEvents']
        : ['cheat.queryCatalog', 'cheat.queryState', 'cheat.queryVehicles', 'cheat.queryEnemies', 'cheat.queryGameLanguages', 'cheat.queryRunEvents']
      for (const command of commands) {
        if (!this.connected) return
        try {
          const response = await api.cheatCommand(command, {})
          if (response?.success) this.applyQueryResponse(command, response.data, response.status)
        } catch {
          // 某些数据只在特定场景可用（例如事件目录需要进入对局）；失败不影响其它缓存。
        }
      }
      if (!this.connected) return
      if (typeof api.queryAutomationSetup === 'function') {
        try {
          const setup = await api.queryAutomationSetup()
          if (setup?.success && setup.data) this.automationSetup = setup.data as AutomationSetup
        } catch {
          // 连接 Unity Editor 时不支持自动游玩配置。
        }
      }
      if (!this.connected) return
      if (typeof api.readFlowProgress === 'function') {
        try {
          const flow = await api.readFlowProgress()
          this.flowProgress = flow
        } catch {
          // 尚未进入存档时没有流程进度。
        }
      }
    },
    async setRoute(route: RouteKey) {
      if (!this.snapshot) return
      this.currentRoute = route
      const settings = cloneSettings({ ...this.snapshot.settings, activeRoute: route })
      this.snapshot.settings = settings
      try {
        await window.loopstructorDesktop.saveSettings(settings)
      } catch {
        // Navigation is renderer-owned. A failed preference write must not eject the user from the selected page.
      }
      if (this.connected && cheatRoutes.has(route)) await this.refreshCheat(false)
    },
    async saveSettings(settings: ManagerSettings, announce = true) {
      const ui = useUiStore()
      const payload = cloneSettings({
        ...settings,
        activeRoute: this.currentRoute,
        sidebarCollapsed: this.snapshot?.settings.sidebarCollapsed ?? settings.sidebarCollapsed,
      })
      const saved = await ui.run(() => window.loopstructorDesktop.saveSettings(payload), announce ? '设置已保存。' : undefined)
      if (saved && this.snapshot) {
        this.snapshot.settings = { ...saved, activeRoute: this.currentRoute }
      }
      return saved
    },
    async setEnemyHitFlash(seconds: number) {
      if (!this.snapshot) return undefined
      const value = Math.min(5, Math.max(0.05, Math.round(seconds * 100) / 100))
      if ((this.snapshot.settings.enemyHitFlashSeconds ?? 0.5) === value) return this.snapshot.settings
      return await this.saveSettings({ ...this.snapshot.settings, enemyHitFlashSeconds: value }, false)
    },
    async setRewardChestBypass(enabled: boolean) {
      const ui = useUiStore()
      if (!this.snapshot) return undefined
      if ((this.snapshot.settings.rewardChestBypassEnabled === true) === enabled) return this.snapshot.settings
      const saved = await this.saveSettings({ ...this.snapshot.settings, rewardChestBypassEnabled: enabled }, false)
      if (saved) {
        ui.toast(
          enabled
            ? '已开启：每关的奖励箱都不再阻止选关，奖励不会自动领取。'
            : '已关闭：奖励箱会重新阻止选关。',
          'success')
        if (this.connected) await this.refreshState(false)
      }
      return saved
    },
    async setGameSpeed(enabled: boolean, value?: number) {
      const ui = useUiStore()
      if (!this.snapshot) return undefined
      const current = this.snapshot.settings.gameSpeedValue ?? 1
      const next = enabled ? Math.min(20, Math.max(0.05, Math.round((value ?? current) * 1000) / 1000)) : current
      if ((this.snapshot.settings.gameSpeedOverrideEnabled === true) === enabled
        && (!enabled || (this.snapshot.settings.gameSpeedValue ?? 1) === next)) {
        return this.snapshot.settings
      }
      const saved = await this.saveSettings({
        ...this.snapshot.settings,
        gameSpeedOverrideEnabled: enabled,
        gameSpeedValue: next,
      }, false)
      if (saved) {
        ui.toast(enabled ? `游戏速度已设为 ${next} 倍，由工具接管。` : '游戏速度已交还给游戏。', 'success')
        if (this.connected) await this.refreshState(true)
      }
      return saved
    },
    async setGameHotkeys(enabled: boolean) {      const ui = useUiStore()
      if (!this.snapshot) return undefined
      const saved = await this.saveSettings({ ...this.snapshot.settings, gameHotkeysEnabled: enabled }, false)
      if (saved) {
        ui.toast(
          enabled ? '已开启游戏内快捷键：F 清除当前所有怪物，F1 结束当前波次。' : '已关闭游戏内快捷键。',
          'success')
        if (this.connected) await this.refreshState(false)
      }
      return saved
    },
    async setCatalogPoolMode(mode: CatalogPoolMode) {
      const ui = useUiStore()
      if (!this.snapshot) return undefined
      if ((this.snapshot.settings.catalogPoolMode ?? 'all') === mode) return undefined
      const saved = await this.saveSettings({ ...this.snapshot.settings, catalogPoolMode: mode }, false)
      if (saved) {
        ui.toast(mode === 'configured'
          ? '获取池已切换为游戏配置池：只显示当前版本奖励配置里可获取的项目。'
          : '获取池已切换为全部池：所有目录项目均可获取。', 'success')
        if (this.connected) await this.refreshCheat(false)
      }
      return saved
    },
    async setPersistentCheat(option: PersistentCheatOption, enabled: boolean) {
      if (!this.snapshot) return undefined
      const selected = new Set((this.snapshot.settings.persistentCheats ?? []).filter((item) => persistentCheatOrder.includes(item)))
      if (enabled) selected.add(option)
      else selected.delete(option)
      const persistentCheats = persistentCheatOrder.filter((item) => selected.has(item))
      return await this.saveSettings({ ...this.snapshot.settings, persistentCheats }, false)
    },
    async selectGame() {
      const ui = useUiStore()
      const validation = await ui.run(() => window.loopstructorDesktop.selectGameDirectory())
      if (!validation) return undefined
      ui.toast(validation.isValid ? '游戏目录已验证。' : (validation.errors[0] || '游戏目录验证失败。'), validation.isValid ? 'success' : 'error')
      return validation
    },
    async selectUnityProject() {
      const ui = useUiStore()
      const inspection = await ui.run(() => window.loopstructorDesktop.selectUnityProject())
      if (inspection && this.snapshot) this.snapshot.editorProject = inspection
      if (inspection) ui.toast(inspection.valid ? 'Unity 工程已验证。' : (inspection.message || 'Unity 工程验证失败。'), inspection.valid ? 'success' : 'error')
      return inspection
    },
    async installEditorBridge() {
      const ui = useUiStore()
      const result = await ui.run(() => window.loopstructorDesktop.installEditorBridge())
      if (result?.inspection && this.snapshot) this.snapshot.editorProject = result.inspection
      if (result) ui.toast(result.message || (result.success ? 'Editor 连接组件已安装。' : 'Editor 连接组件安装失败。'), result.success ? 'success' : 'error')
      return result
    },
    async uninstallEditorBridge() {
      const ui = useUiStore()
      if (!await ui.confirm({
        title: '卸载 Editor 连接组件',
        message: '从所选 Unity 工程卸载 Loopstructor Editor 连接组件？这不会修改 Assets 或 Player 构建。',
        confirmText: '卸载连接组件',
        cancelText: '保留',
        danger: true,
      })) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.uninstallEditorBridge())
      if (result?.inspection && this.snapshot) this.snapshot.editorProject = result.inspection
      if (result) ui.toast(result.message || (result.success ? 'Editor 连接组件已卸载。' : 'Editor 连接组件卸载失败。'), result.success ? 'success' : 'error')
      return result
    },
    async refreshEditorInstances() {
      try {
        const instances = await window.loopstructorDesktop.listEditorInstances()
        if (this.snapshot) this.snapshot.editorInstances = instances
        return instances
      } catch {
        return [] as EditorBridgeInstance[]
      }
    },
    async connectEditor(instanceId: string) {
      const ui = useUiStore()
      const connection = await ui.run(() => window.loopstructorDesktop.connectEditor(instanceId))
      if (connection && this.snapshot) this.snapshot.editorConnection = connection
      if (connection) ui.toast(connection.message || (connection.success ? 'Unity Editor 已连接。' : 'Unity Editor 连接失败。'), connection.success ? 'success' : 'error')
      return connection
    },
    async disconnectEditor() {
      const ui = useUiStore()
      const result = await ui.run(() => window.loopstructorDesktop.disconnectEditor())
      if (result?.success && this.snapshot) this.snapshot.editorConnection = undefined
      if (result) ui.toast(result.message || (result.success ? 'Unity Editor 已断开。' : 'Unity Editor 断开失败。'), result.success ? 'success' : 'error')
      return result
    },
    async installPlugin() {
      const ui = useUiStore()
      const result = await ui.run(() => window.loopstructorDesktop.installPlugin())
      if (result) ui.toast(result.message || (result.success ? '插件已安装。' : '插件安装失败。'), result.success ? 'success' : 'error')
      return result
    },
    async setPluginEnabled(enabled: boolean) {
      const ui = useUiStore()
      const result = await ui.run(() => window.loopstructorDesktop.setPluginEnabled(enabled))
      if (result) ui.toast(result.message || (result.success ? (enabled ? '插件已启用。' : '插件已停用。') : '插件状态切换失败。'), result.success ? 'success' : 'error')
      return result
    },
    async uninstallPlugin() {
      const ui = useUiStore()
      if (!await ui.confirm({ title: '卸载 AutoPlayer 插件', message: '仅删除 AutoPlayer 插件及其配置，保留共享 BepInEx 运行时。', confirmText: '卸载', danger: true })) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.uninstallPlugin())
      if (result) ui.toast(result.message || (result.success ? '插件已卸载。' : '插件卸载失败。'), result.success ? 'success' : 'error')
      return result
    },
    async launchGame() {
      const ui = useUiStore()
      const result = await ui.run(() => window.loopstructorDesktop.launchGame())
      if (!result) return undefined
      ui.toast(result.attached ? '游戏已在运行，正在连接现有进程。' : '游戏启动请求已发送。', 'success')
      return result
    },
    async refreshSaveBackups(announce = false) {
      const catalog = await useUiStore().run(
        () => window.loopstructorDesktop.listSaveBackups(),
        announce ? '存档列表已刷新。' : undefined,
      )
      if (catalog) this.saveBackupCatalog = catalog
      return catalog
    },
    async restoreSaveBackup(backup: SaveBackupEntry) {
      const ui = useUiStore()
      const confirmed = await ui.confirm({
        title: '关闭游戏并读取存档',
        message: `将读取第 ${backup.chapter} 章、第 ${backup.level} 关的备份。Manager 会先请求 Skyspine 正常关闭，恢复存档后再自动启动游戏。`,
        confirmText: '关闭游戏并读档',
        danger: true,
      })
      if (!confirmed) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.restoreSaveBackup(backup.id))
      if (!result) return undefined
      this.applyRestoreResponse(result)
      ui.toast(result.message, result.gameRestarted ? 'success' : 'warning')
      return result
    },
    async starSaveBackup(backup: SaveBackupEntry) {
      const ui = useUiStore()
      const name = await ui.prompt({
        title: '保存为星标存档',
        message: `把第 ${backup.chapter} 章、第 ${backup.level} 关的备份另存为星标存档。星标存档不会被自动清理、所有游戏版本共用，可以随时读档。`,
        value: `第${String(backup.chapter).padStart(2, '0')}章-第${String(backup.level).padStart(3, '0')}关`,
        confirmText: '保存星标',
        placeholder: '给星标存档起个名字',
      })
      if (name === null) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.starSaveBackup(backup.id, name))
      if (!result) return undefined
      this.applyStarredAction(result)
      ui.toast(`已保存星标存档「${result.starred?.name ?? name}」。`, 'success')
      return result
    },
    async starActiveSave() {
      const ui = useUiStore()
      const name = await ui.prompt({
        title: '立即保存当前存档为星标',
        message: '把游戏正在使用的玩家存档复制一份到独立的星标目录（所有游戏版本共用）。星标存档不会被自动清理，可以随时读档。',
        value: '星标存档',
        confirmText: '保存星标',
        placeholder: '给星标存档起个名字',
      })
      if (name === null) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.starActiveSave(name))
      if (!result) return undefined
      this.applyStarredAction(result)
      ui.toast(`已保存星标存档「${result.starred?.name ?? name}」。`, 'success')
      return result
    },
    async renameStarredSave(entry: StarredSaveEntry) {
      const ui = useUiStore()
      const name = await ui.prompt({
        title: '重命名星标存档',
        message: `修改星标存档「${entry.name}」的名称。`,
        value: entry.name,
        confirmText: '保存名称',
        placeholder: '输入新的名称',
      })
      if (name === null || !name.trim()) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.renameStarredSave(entry.id, name))
      if (!result) return undefined
      this.applyStarredAction(result)
      ui.toast(`已重命名为「${result.starred?.name ?? name}」。`, 'success')
      return result
    },
    async deleteStarredSave(entry: StarredSaveEntry) {
      const ui = useUiStore()
      if (!await ui.confirm({
        title: '删除星标存档',
        message: `将永久删除星标存档「${entry.name}」。此操作无法撤销。`,
        confirmText: '删除',
        danger: true,
      })) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.deleteStarredSave(entry.id))
      if (!result) return undefined
      this.applyStarredAction(result)
      ui.toast('星标存档已删除。', 'success')
      return result
    },
    async restoreStarredSave(entry: StarredSaveEntry) {
      const ui = useUiStore()
      if (!await ui.confirm({
        title: '关闭游戏并读取星标存档',
        message: `将读取星标存档「${entry.name}」。Manager 会先请求 Skyspine 正常关闭，恢复存档后再自动启动游戏。`,
        confirmText: '关闭游戏并读档',
        danger: true,
      })) return undefined
      const result = await ui.run(() => window.loopstructorDesktop.restoreStarredSave(entry.id))
      if (!result) return undefined
      this.applyRestoreResponse(result)
      ui.toast(result.message, result.gameRestarted ? 'success' : 'warning')
      return result
    },
    async openStarredSaves() {
      await useUiStore().run(() => window.loopstructorDesktop.openStarredSaves())
    },
    applyStarredAction(result: StarredSaveActionResponse) {
      const current = this.saveBackupCatalog
      const backups = result.backups ?? current?.backups
      const starred = result.starredSaves ?? current?.starred
      const status = this.snapshot?.saveBackups ?? current?.status ?? {
        enabled: true, maximumBackups: 20, backupCount: backups?.length ?? 0,
        backupRoot: '', latestBackup: '', lastMessage: '', pending: false, busy: false,
      }
      if (backups) this.saveBackupCatalog = { backups, starred, status }
    },
    applyRestoreResponse(result: SaveRestoreResponse) {
      this.saveBackupCatalog = {
        backups: result.backups,
        starred: result.starredSaves ?? this.saveBackupCatalog?.starred,
        status: this.snapshot?.saveBackups ?? this.saveBackupCatalog?.status ?? {
          enabled: true, maximumBackups: 20, backupCount: result.backups.length,
          backupRoot: '', latestBackup: '', lastMessage: result.message, pending: false, busy: false,
        },
      }
    },
    async refreshConnection() {
      const wasConnected = this.connected
      const snapshot = await useUiStore().run(() => window.loopstructorDesktop.refreshConnection())
      if (snapshot) {
        this.applySnapshot(snapshot)
        this.afterSnapshotApplied(wasConnected)
      }
    },
    async installUpdate() {
      const ui = useUiStore()
      const update = this.snapshot?.update
      if (!update?.updateAvailable) return undefined
      const processState = await ui.run(() => window.loopstructorDesktop.inspectUpdateProcesses())
      if (!processState) return undefined
      const proceed = await ui.confirm({
        title: processState.gameRunning ? '关闭游戏与工具并更新' : '关闭工具并更新',
        message: processState.gameRunning
          ? `检测到 Skyspine 仍在运行（PID ${processState.processIds.join('、')}）。继续后会先请求游戏正常关闭；更新窗口显示后，当前 QA 工具窗口和后台 Host 会完全退出。是否继续？`
          : `将从 v${update.currentVersion} 更新到 v${update.latestVersion}。更新窗口显示后，当前 QA 工具窗口和后台 Host 会完全退出。是否关闭工具并继续更新？`,
        confirmText: processState.gameRunning ? '关闭游戏与工具并更新' : '关闭工具并更新',
        cancelText: '暂不更新',
        danger: processState.gameRunning,
      })
      if (!proceed) return undefined
      if (processState.gameRunning) {
        const result = await ui.run(() => window.loopstructorDesktop.closeGameForUpdate())
        if (!result?.success) return undefined
      }
      return await ui.run(() => window.loopstructorDesktop.applyUpdate())
    },
    async command(command: string, args: unknown = {}, announce = true): Promise<ControlResponse | undefined> {
      const ui = useUiStore()
      if (!this.connected) {
        if (announce) ui.toast('游戏未连接，当前仅可查看缓存数据。', 'warning')
        return undefined
      }
      if (this.writeLocked && mutationCommands.has(command)) {
        ui.toast('自动游玩正在运行；停止现有自动游玩后才能修改游戏。', 'warning')
        return undefined
      }
      const response = await ui.run(() => window.loopstructorDesktop.cheatCommand(command, args))
      if (!response) return undefined
      if (response.status && this.snapshot) this.snapshot.status = response.status
      if (response.success) {
        this.applyQueryResponse(command, response.data, response.status)
        if (announce && response.message) ui.toast(response.message, 'success')
      } else ui.toast(response.message || '作弊命令执行失败。', 'error')
      return response
    },
    async refreshCheat(announce = true) {
      const catalog = await this.command('cheat.queryCatalog', {}, false)
      if (catalog?.success && catalog.data) this.catalog = catalog.data
      const state = await this.command('cheat.queryState', {}, false)
      if (state?.success && state.data) this.cheatState = state.data
      if (announce && catalog?.success && state?.success) useUiStore().toast('作弊目录和当前状态已刷新。', 'success')
    },
    async refreshState(silent = false) {
      if (!this.connected) return
      let response: ControlResponse | undefined
      if (silent) {
        try {
          response = await window.loopstructorDesktop.cheatCommand('cheat.queryState', {})
        } catch {
          return
        }
      } else {
        response = await this.command('cheat.queryState', {}, false)
      }
      if (response?.success && response.data) {
        this.cheatState = response.data
        if (response.status && this.snapshot) this.snapshot.status = response.status
      }
    },
    async refreshVehicles() {
      if (!this.connected) return
      const response = await this.command('cheat.queryVehicles', {}, false)
      if (response?.success) this.vehicles = response.data?.vehicles ?? []
    },
    async refreshEnemies() {
      if (!this.connected) return
      const response = await this.command('cheat.queryEnemies', {}, false)
      if (response?.success) this.enemies = response.data?.enemies ?? []
    },
    async refreshGameLanguages() {
      if (!this.connected) return false
      try {
        const response = await window.loopstructorDesktop.cheatCommand('cheat.queryGameLanguages', {})
        if (!response?.success) {
          this.gameLanguages = []
          this.gameLanguage = undefined
          this.gameLanguageError = response?.message || '读取游戏语言失败。'
          return false
        }
        this.applyGameLanguageData(response.data)
        return true
      } catch (error) {
        this.gameLanguages = []
        this.gameLanguage = undefined
        this.gameLanguageError = error instanceof Error ? error.message : String(error)
        return false
      }
    },
    applyGameLanguageData(data: Record<string, any> | undefined) {
      const languages = Array.isArray(data?.languages) ? data.languages : []
      this.gameLanguages = languages
        .filter((item) => item && Number.isInteger(item.value))
        .map((item) => ({
          value: Number(item.value),
          name: String(item.name ?? ''),
          code: String(item.code ?? ''),
          displayName: String(item.displayName || item.name || item.value),
        }))
      const current = Number(data?.current)
      this.gameLanguage = Number.isFinite(current) ? current : undefined
      this.gameLanguageError = ''
    },
    async setGameLanguage(value: number) {
      if (this.gameLanguage === value) return true
      const response = await this.command('cheat.setGameLanguage', { value })
      if (!response?.success) return false
      if (Array.isArray(response.data?.languages)) this.applyGameLanguageData(response.data)
      this.gameLanguage = Number.isFinite(Number(response.data?.current)) ? Number(response.data?.current) : value
      return true
    },
    async openWishPanel(outcome: WishPanelOutcome = 'none') {
      const response = await this.command('cheat.openWishPanel', outcome === 'none' ? {} : { outcome })
      return response?.success === true
    },
    async refreshAutomationSetup() {
      const response = await useUiStore().run(() => window.loopstructorDesktop.queryAutomationSetup())
      if (response?.success && response.data) this.automationSetup = response.data as AutomationSetup
      else this.automationSetup = undefined
      return response
    },
    async refreshFlowProgress(announce = false) {
      if (!this.connected) return this.flowProgress
      if (typeof window.loopstructorDesktop.readFlowProgress !== 'function') {
        this.flowProgress = undefined
        return undefined
      }
      try {
        const response = await window.loopstructorDesktop.readFlowProgress()
        this.flowProgress = response
        if (announce) {
          useUiStore().toast(response.available
            ? '已读取当前流程存档。'
            : (response.reason || '尚未读取到流程存档。'),
          response.available ? 'success' : 'warning')
        }
        return response
      } catch (error) {
        this.flowProgress = undefined
        if (announce) {
          useUiStore().toast(error instanceof Error ? error.message : '读取流程存档失败。', 'error')
        }
        return undefined
      }
    },
    async startAutomation() {
      return await this.automationCommand(() => window.loopstructorDesktop.startAutomation(), '自动游玩已开始。')
    },
    async pauseAutomation() {
      return await this.automationCommand(() => window.loopstructorDesktop.pauseAutomation(), '自动游玩已暂停。')
    },
    async resumeAutomation() {
      return await this.automationCommand(() => window.loopstructorDesktop.resumeAutomation(), '自动游玩已继续。')
    },
    async stopAutomation() {
      return await this.automationCommand(() => window.loopstructorDesktop.stopAutomation(), '自动游玩已停止。')
    },
    async automationCommand(call: () => Promise<ControlResponse>, successMessage: string) {
      const response = await useUiStore().run(call)
      if (!response) return undefined
      if (response.status && this.snapshot) this.snapshot.status = response.status
      useUiStore().toast(response.message || successMessage, response.success ? 'success' : 'error')
      return response
    },
  },
})
