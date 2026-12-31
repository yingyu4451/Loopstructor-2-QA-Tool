export type RouteKey = 'game' | 'saves' | 'autoplay' | 'vehicles' | 'items' | 'relics' | 'battle' | 'events' | 'objects' | 'spawn' | 'flowtest' | 'diagnostics' | 'settings'
export type ToastKind = 'success' | 'info' | 'warning' | 'error'
export type SkinId = 'skyspine'
export type CatalogPoolMode = 'all' | 'configured'
export type WishPanelOutcome = 'none' | 'win' | 'lose'
export type PersistentCheatOption = 'baseGodMode' | 'mapSkipEnabled' | 'enemyIdsVisible' | 'enemyBuffsVisible'
export type PageSearchKey = 'vehicle' | 'enchantment' | 'consumable' | 'catapult' | 'relic' | 'enemy'

export interface SpawnPointDraft {
  id: string
  pointId: string
  x: number | ''
  y: number | ''
  z: number | ''
}

export interface SpawnDraft {
  followLevel: boolean
  level: number
  count: number
  radius: number
  showSpawnPoints: boolean
  overrides: {
    health: number | ''
    moveSpeed: number | ''
    generalAttackDamage: number | ''
    attackRange: number | ''
  }
  points: SpawnPointDraft[]
}

export interface GameLanguageOption {
  value: number
  name: string
  code: string
  displayName: string
}

export interface ManagerSettings {
  gameRoot: string
  unityProjectRoot?: string
  profileName: string
  continueExistingProfile: boolean
  gameMode: string
  overrideGameSpeed: boolean
  speedState: number
  maxRunMinutes: number
  skipStory: boolean
  decisionPriority: string | number
  uiScaleMode: 'system' | 'custom'
  customUiScalePercent: number
  characterCfgIndex: number
  automaticSaveBackupEnabled?: boolean
  maximumSaveBackups?: number
  restartGameAfterRestore?: boolean
  activeRoute: RouteKey
  sidebarCollapsed: boolean
  skinId?: SkinId
  gameHotkeysEnabled?: boolean
  rewardChestBypassEnabled?: boolean
    enemyHitFlashSeconds?: number
    catalogPoolMode?: CatalogPoolMode
    gameSpeedOverrideEnabled?: boolean
    gameSpeedValue?: number
    persistentCheats?: PersistentCheatOption[]
  gitHubOwner: string
  gitHubRepository: string
}

export interface GameValidation {
  isValid: boolean
  gameRoot: string
  executablePath: string
  assemblySha256: string
  assemblyMvid: string
  productName: string
  productVersion: string
  steamAppId: string
  errors: string[]
  warnings: string[]
}

export interface PluginStatus {
  state: 'notInstalled' | 'enabled' | 'disabled' | 'incomplete'
  bepInExPresent: boolean
  bepInExCompatible: boolean
  pluginVersion: string
  detail: string
}

export interface UnityProjectInspection {
  path: string
  valid: boolean
  unityVersion: string
  bridgeInstalled: boolean
  message: string
}

export interface EditorBridgeInstance {
  instanceId: string
  kind: 'editor'
  processId: number
  displayName: string
  projectPath: string
  unityVersion: string
  gameVersion: string
  sceneName: string
  mode: 'editor-edit' | 'editor-play'
  runtimeReady: boolean
  lastSeenAt: string
}

export interface EditorBridgeConnection {
  success: boolean
  message: string
  instanceId: string
  processId: number
  mode: 'editor-edit' | 'editor-play'
  runtimeReady: boolean
  sceneName: string
  assemblySha256: string
}

export interface ConnectionState {
  trusted: boolean
  label: string
  reason: string
  processId?: number
  target?: 'none' | 'player' | 'editor'
  cheatAvailable: boolean
  autoplayActive: boolean
}

export interface AutoPlayerStatus {
  runState: string
  outcome: string
  stage: string
  stageDetail: string
  scene: string
  pluginVersion: string
  gameVersion: string
  unityVersion: string
  assemblySha256: string
  fingerprintAccepted: boolean
  runtimeContractAvailable: boolean
  evidenceDirectory: string
  artifactDirectory: string
  cheatModeEnabled: boolean
  cheatUsed: boolean
  enemyIdsVisible: boolean
  enemyBuffsVisible: boolean
  enemyHitFlashSeconds: number
  baseGodModeEnabled: boolean
  mapSkipEnabled: boolean
  rewardChestBypassEnabled: boolean
  gameLanguage?: number | null
  lastMessage: string
  currentFps: number
  onePercentLowFps: number
  frameTimeP99Ms: number
  lastRuntimeCommand: string
  lastRuntimeCommandDurationMs: number
  wavesStarted: number
  wavesCompleted: number
  currentChapter: number
  currentMapLayer: number
  needsProcessRestart?: boolean
  timeline?: Array<{ timestampUtc: string; stage: string; kind: string; message: string }>
  [key: string]: unknown
}

export interface AutomationModeSetup {
  mode: string
  displayName: string
  available: boolean
  reason: string
}

export interface AutomationCharacterSetup {
  cfgIndex: number
  runtimeIndex: number
  difficultyIndex: number
  superModuleIndex: number
  displayName: string
  available?: boolean
  reason?: string
}

export interface AutomationSetup {
  modes: AutomationModeSetup[]
  characters: AutomationCharacterSetup[]
}

export interface HostLogEntry {
  timestampUtc: string
  level: string
  message: string
}

export interface UpdateStatus {
  success: boolean
  updateAvailable: boolean
  currentVersion: string
  latestVersion: string
  message: string
}

export interface SaveBackupStatus {
  enabled: boolean
  maximumBackups: number
  backupCount: number
  backupRoot: string
  latestBackup: string
  lastMessage: string
  lastBackupUtc?: string
  pending: boolean
  busy: boolean
}

export interface SaveBackupEntry {
  id: string
  chapter: number
  level: number
  createdAt: string
  fileCount: number
  totalBytes: number
  isLatest: boolean
}

export interface StarredSaveEntry {
  id: string
  name: string
  chapter: number
  level: number
  createdAt: string
  sourceBackupId: string
  fileCount: number
  totalBytes: number
}

export interface SaveBackupCatalog {
  backups: SaveBackupEntry[]
  starred?: StarredSaveEntry[]
  status: SaveBackupStatus
}

export interface StarredSaveActionResponse {
  success: boolean
  starred?: StarredSaveEntry
  starredSaves?: StarredSaveEntry[]
  backups?: SaveBackupEntry[]
  message?: string
}

export interface SaveRestoreResponse {
  success: boolean
  backupId: string
  targetDirectory: string
  gameRestarted: boolean
  message: string
  backups: SaveBackupEntry[]
  starredSaves?: StarredSaveEntry[]
}

export interface HostSnapshot {
  protocolVersion: number
  version: string
  settings: ManagerSettings
  game?: GameValidation
  plugin?: PluginStatus
  editorProject?: UnityProjectInspection
  editorInstances?: EditorBridgeInstance[]
  editorConnection?: EditorBridgeConnection
  connection: ConnectionState
  hello?: Record<string, unknown>
  status?: AutoPlayerStatus
  saveBackups?: SaveBackupStatus
  update?: UpdateStatus
  logs: HostLogEntry[]
}

export interface CatalogItem {
  id: string
  enumName?: string
  name?: string
  fallbackName?: string
  description?: string
  iconBase64?: string
  iconDataUrl?: string
  typeKey?: string
  typeName?: string
  typeOrder?: number
  familyKey?: string
  familyName?: string
  familyOrder?: number
  level?: number
  itemOrder?: number
  /** 战车自带的初始羁绊（BasicVehicleComponent.InitFetterModule），用于搜索与展示。 */
  initialFetters?: { id: string; name: string; iconDataUrl?: string; iconFile?: string; iconSha256?: string }[]
  tags?: string[]
  count?: number
  [key: string]: unknown
}

export interface ControlResponse {
  id?: string
  success: boolean
  message: string
  status?: AutoPlayerStatus
  hello?: Record<string, unknown>
  data?: Record<string, any>
}

export interface OfflineDataCache {
  available: boolean
  updatedAtUtc?: string
  sourceKind?: string
  sourceRoot?: string
  buildLabel?: string
  buildHash?: string
  entries: Record<string, any>
}

export interface FlowProgress {
  revision: number
  profileId: string
  segmentId: string
  phase: number
  tutorialDeathCount: number
  hasBattleSave: boolean
  sourceFluid: number
  lastCompletedLayers: number
  unlockedVehicleCount: number
  unlockedCharacters: string[]
  unlockedCharacterCount: number
  characterLevels: Record<string, number>
  upgradeLevels: Record<string, number>
  upgradeCount: number
  upgradeLevelSum: number
  modeUnlockRecordPresent: boolean
  modeUnlockRecordValid: boolean
  endlessAndLeaderboardUnlocked: boolean
  endlessIntroduced: boolean
  leaderboardIntroduced: boolean
  modeUnlockCharacterId: string
}

export interface FlowProgressResponse {
  available: boolean
  saveRoot: string
  profilePath: string
  lastWriteUtc?: string
  reason: string
  progress?: FlowProgress
}

export interface DesktopApi {
  readonly isUpdater: boolean
  getSnapshot(): Promise<HostSnapshot>
  saveSettings(settings: ManagerSettings): Promise<ManagerSettings>
  selectGameDirectory(): Promise<GameValidation | null>
  validateGame(path: string): Promise<GameValidation>
  selectUnityProject(): Promise<UnityProjectInspection | null>
  validateUnityProject(path: string): Promise<UnityProjectInspection>
  installEditorBridge(): Promise<{ success: boolean; message: string; inspection?: UnityProjectInspection }>
  uninstallEditorBridge(): Promise<{ success: boolean; message: string; inspection?: UnityProjectInspection }>
  listEditorInstances(): Promise<EditorBridgeInstance[]>
  connectEditor(instanceId: string): Promise<EditorBridgeConnection>
  disconnectEditor(): Promise<{ success: boolean; message: string }>
  installPlugin(): Promise<{ success: boolean; message: string }>
  setPluginEnabled(enabled: boolean): Promise<{ success: boolean; message: string }>
  uninstallPlugin(): Promise<{ success: boolean; message: string }>
  launchGame(): Promise<{ success: boolean; processId: number; attached: boolean }>
  refreshConnection(): Promise<HostSnapshot>
  cheatCommand(command: string, args?: unknown): Promise<ControlResponse>
  readDataCache(): Promise<OfflineDataCache>
  readFlowProgress(): Promise<FlowProgressResponse>
  queryAutomationSetup(): Promise<ControlResponse>
  startAutomation(): Promise<ControlResponse>
  pauseAutomation(): Promise<ControlResponse>
  resumeAutomation(): Promise<ControlResponse>
  stopAutomation(): Promise<ControlResponse>
  checkUpdates(): Promise<UpdateStatus>
  inspectUpdateProcesses(): Promise<{ gameRunning: boolean; processIds: number[] }>
  closeGameForUpdate(): Promise<{ success: boolean; remainingProcessIds: number[]; message: string }>
  applyUpdate(): Promise<{ success: boolean; message: string }>
  startUpdater(): Promise<{ success: boolean; message: string }>
  closeUpdater(): Promise<boolean>
  onUpdaterEvent(listener: (event: { event: string; payload: any }) => void): () => void
  openEvidence(): Promise<{ path: string }>
  openSaveBackups(): Promise<{ path: string }>
  listSaveBackups(): Promise<SaveBackupCatalog>
  restoreSaveBackup(backupId: string): Promise<SaveRestoreResponse>
  starSaveBackup(backupId: string, name?: string): Promise<StarredSaveActionResponse>
  starActiveSave(name?: string): Promise<StarredSaveActionResponse>
  renameStarredSave(starredId: string, name: string): Promise<StarredSaveActionResponse>
  deleteStarredSave(starredId: string): Promise<StarredSaveActionResponse>
  restoreStarredSave(starredId: string): Promise<SaveRestoreResponse>
  openStarredSaves(): Promise<{ path: string }>
  clearLogs(): Promise<{ success: boolean }>
  minimize(): Promise<void>
  toggleMaximize(): Promise<void>
  close(): Promise<void>
  setZoom(factor: number): Promise<number>
  showSystemMenu(point: { x: number; y: number }): void
  onHostEvent(listener: (event: { event: string; payload: any }) => void): () => void
}
