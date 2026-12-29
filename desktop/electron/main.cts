import { app, BrowserWindow, dialog, ipcMain, Menu, nativeImage, session } from 'electron'
import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process'
import { createInterface } from 'node:readline'
import path from 'node:path'
import fs from 'node:fs'
import { cleanupOrphanedHosts, HostClient } from './host-client.cjs'
import {
  applyUpdateAndScheduleManagerExit,
  createElectronUpdaterCleanupHandoffPlan,
  createElectronUpdaterRelocationPlan,
  cleanupElectronUpdaterRuntimeCopy,
  isRuntimeOutsideTarget,
  isStagedUpdaterRun,
  resolveManagerRelaunchExecutable,
  signalUpdaterWindowReady,
  stageElectronUpdaterRuntime,
  stripUpdaterTransportArguments,
} from './updater-relocator.cjs'

let window: BrowserWindow | undefined
let host: HostClient | undefined
let updaterProcess: ChildProcessWithoutNullStreams | undefined
let updaterFinished = false
let updaterRelaunchPending = false
let updateExitScheduled = false
let quitAfterHostShutdown = false
let hostShutdown: Promise<void> | undefined
const isUpdaterMode = process.argv.some(argument => argument.toLowerCase() === '--updater')
const updaterArgumentIndex = process.argv.findIndex(argument => argument.toLowerCase() === '--updater')
const updaterArguments = updaterArgumentIndex >= 0 ? process.argv.slice(updaterArgumentIndex + 1) : []
const updaterCleanupRoot = process.env.LOOPSTRUCTOR_AUTOPLAYER_CLEANUP_UPDATER_RUNTIME

const userDataOverride = process.env.LOOPSTRUCTOR_AUTOPLAYER_DESKTOP_USER_DATA_ROOT
if (userDataOverride) app.setPath('userData', path.resolve(userDataOverride))

if (!isUpdaterMode) {
  const gotLock = app.requestSingleInstanceLock()
  if (!gotLock) app.quit()
}

process.on('unhandledRejection', (reason) => {
  const message = reason instanceof Error ? (reason.stack ?? reason.message) : String(reason)
  console.error('未处理的异步错误。', message)
  window?.webContents.send('host:event', { event: 'hostDiagnostic', payload: { message } })
})

function showExistingWindow(): void {
  if (!window) return
  if (window.isMinimized()) window.restore()
  window.show()
  window.focus()
}

function logUpdateHandoff(stage: string): void {
  try {
    const logPath = path.join(app.getPath('userData'), 'update-handoff.log')
    fs.mkdirSync(path.dirname(logPath), { recursive: true })
    fs.appendFileSync(logPath, `${new Date().toISOString()} pid=${process.pid} ${stage}\n`, 'utf8')
  } catch {
    // Diagnostics must never block the update hand-off.
  }
}

function scheduleManagerExitForUpdate(): void {
  if (updateExitScheduled) return
  updateExitScheduled = true
  logUpdateHandoff('updateStarted received; hiding Manager window and quitting')
  window?.hide()
  setTimeout(() => {
    logUpdateHandoff('app.quit() did not exit within 8s; forcing app.exit(0) so the updater can continue')
    app.exit(0)
  }, 8000)
  setTimeout(() => app.quit(), 200)
}

if (!isUpdaterMode) app.on('second-instance', showExistingWindow)

app.whenReady().then(() => {
  if (isUpdaterMode) {
    if (!isStagedUpdaterRun(updaterArguments)) {
      try {
        const sourceRoot = path.dirname(process.execPath)
        const plan = createElectronUpdaterRelocationPlan(sourceRoot, process.execPath)
        stageElectronUpdaterRuntime(sourceRoot, plan)
        const relocatedArguments = [
          ...(process.defaultApp ? [path.resolve(__dirname, '..')] : []),
          '--updater',
          ...updaterArguments,
          '--desktop-staged-run',
        ]
        const relocated = spawn(plan.executablePath, relocatedArguments, {
          cwd: plan.workingDirectory,
          detached: true,
          stdio: 'ignore',
          windowsHide: false,
          env: { ...process.env },
        })
        relocated.unref()
        app.quit()
      } catch (error) {
        dialog.showErrorBox('无法启动更新窗口', `无法准备独立的更新运行环境。\n\n${String(error)}`)
        app.quit()
      }
      return
    }
    createUpdaterWindow()
    return
  }
  if (updaterCleanupRoot) {
    setTimeout(() => cleanupElectronUpdaterRuntimeCopy(updaterCleanupRoot, path.dirname(process.execPath)), 3000)
  }
  const managerDirectory = path.dirname(process.execPath)
  const developmentRoot = path.resolve(__dirname, '..', '..')
  const distributionRoot = app.isPackaged ? path.dirname(managerDirectory) : developmentRoot
  // A previously crashed or force-killed Manager can leave its .NET Host behind. Reap those
  // orphans before starting a new one so repeated launches never stack Host processes.
  cleanupOrphanedHosts(managerDirectory, message => console.warn(message))
  host = new HostClient(managerDirectory, distributionRoot)
  try {
    host.start(process.pid)
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error)
    console.error('无法启动 .NET Host。', message)
    dialog.showErrorBox('无法启动 .NET Host', `后台 Host 启动失败，工具无法继续运行。\n\n${message}`)
    host = undefined
    quitAfterHostShutdown = true
    app.exit(1)
    return
  }

  const iconPath = app.isPackaged
    ? path.join(process.resourcesPath, 'branding', 'manager-logo-256.png')
    : path.join(distributionRoot, 'assets', 'branding', 'manager-logo-256.png')
  window = new BrowserWindow({
    width: 1280,
    height: 860,
    minWidth: 980,
    minHeight: 680,
    frame: false,
    show: false,
    backgroundColor: '#080706',
    icon: nativeImage.createFromPath(iconPath),
    webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'),
      sandbox: true,
      contextIsolation: true,
      nodeIntegration: false,
      webSecurity: true,
      spellcheck: false,
    },
  })

  window.webContents.setWindowOpenHandler(() => ({ action: 'deny' }))
  configureSecurity(window)

  const rendererUrl = process.env.VITE_DEV_SERVER_URL
  if (rendererUrl) void window.loadURL(rendererUrl)
  else void window.loadFile(path.join(__dirname, '..', 'dist', 'index.html'))
  window.once('ready-to-show', () => window?.show())
  window.on('closed', () => { window = undefined })

  host.on('event', (event) => {
    window?.webContents.send('host:event', event)
    if ((event as { event?: string }).event === 'updateStarted') {
      scheduleManagerExitForUpdate()
    }
  })
  host.on('exit', (code) => window?.webContents.send('host:event', {
    event: 'hostExit',
    payload: { code },
  }))
  host.on('diagnostic', (message) => window?.webContents.send('host:event', {
    event: 'hostDiagnostic',
    payload: { message },
  }))

  registerIpc()
})

function createUpdaterWindow(): void {
  const managerDirectory = path.dirname(process.execPath)
  const developmentRoot = path.resolve(__dirname, '..', '..')
  const distributionRoot = app.isPackaged ? path.dirname(managerDirectory) : developmentRoot
  const iconPath = app.isPackaged
    ? path.join(process.resourcesPath, 'branding', 'manager-logo-256.png')
    : path.join(distributionRoot, 'assets', 'branding', 'manager-logo-256.png')
  window = new BrowserWindow({
    width: 760,
    height: 600,
    minWidth: 680,
    minHeight: 520,
    frame: false,
    show: false,
    backgroundColor: '#080706',
    icon: nativeImage.createFromPath(iconPath),
    webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'),
      sandbox: true,
      contextIsolation: true,
      nodeIntegration: false,
      webSecurity: true,
      spellcheck: false,
      additionalArguments: ['--loopstructor-updater'],
    },
  })
  configureSecurity(window)
  window.on('close', (event) => {
    if ((updaterProcess && !updaterFinished) || updaterRelaunchPending) event.preventDefault()
  })
  window.once('ready-to-show', () => {
    window?.show()
    window?.focus()
    if (!window?.isVisible()) return
    try {
      signalUpdaterWindowReady(updaterArguments)
    } catch (error) {
      dialog.showErrorBox('更新窗口启动确认失败', String(error))
    }
  })
  loadRenderer(window)
  window.on('closed', () => { window = undefined })
  registerUpdaterIpc(distributionRoot, managerDirectory)
}

function loadRenderer(target: BrowserWindow): void {
  const rendererUrl = process.env.VITE_DEV_SERVER_URL
  if (rendererUrl) void target.loadURL(rendererUrl)
  else void target.loadFile(path.join(__dirname, '..', 'dist', 'index.html'))
}

function configureSecurity(target: BrowserWindow): void {
  target.webContents.setWindowOpenHandler(() => ({ action: 'deny' }))
  target.webContents.on('preload-error', (_event, preloadPath, error) => {
    console.error(`Preload 加载失败：${preloadPath}`, error)
  })
  target.webContents.on('will-navigate', (event, targetUrl) => {
    const current = target.webContents.getURL()
    if (targetUrl !== current) event.preventDefault()
  })
  session.defaultSession.webRequest.onHeadersReceived((details, callback) => {
    callback({
      responseHeaders: {
        ...details.responseHeaders,
        'Content-Security-Policy': [
          "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; object-src 'none'; frame-src 'none'; base-uri 'none'",
        ],
      },
    })
  })
}

function registerUpdaterIpc(distributionRoot: string, managerDirectory: string): void {
  ipcMain.handle('window:minimize', () => window?.minimize())
  ipcMain.handle('window:toggleMaximize', () => window?.isMaximized() ? window.unmaximize() : window?.maximize())
  ipcMain.handle('window:close', () => {
    if ((updaterProcess && !updaterFinished) || updaterRelaunchPending) return false
    window?.close()
    return true
  })
  ipcMain.handle('updater:start', () => {
    if (updaterProcess || updaterRelaunchPending) return { success: true, message: '更新已经在执行。' }
    const configured = process.env.LOOPSTRUCTOR_AUTOPLAYER_UPDATER_PATH
    const candidates = [
      configured,
      path.join(managerDirectory, 'Loopstructor.AutoPlayer.Updater.exe'),
      path.join(distributionRoot, 'src', 'Loopstructor.AutoPlayer.Updater', 'bin', 'Release', 'net8.0', 'Loopstructor.AutoPlayer.Updater.exe'),
      path.join(distributionRoot, 'src', 'Loopstructor.AutoPlayer.Updater', 'bin', 'Debug', 'net8.0', 'Loopstructor.AutoPlayer.Updater.exe'),
    ].filter((candidate): candidate is string => Boolean(candidate))
    const executable = candidates.find(candidate => fs.existsSync(candidate))
    if (!executable) return { success: false, message: '找不到 .NET 更新事务组件。' }
    const args = stripUpdaterTransportArguments(updaterArguments)
    if (!args.some(argument => argument.toLowerCase() === 'apply')) args.unshift('apply')
    if (!args.some(argument => argument.toLowerCase() === '--json-stream')) args.push('--json-stream')
    const targetRoot = readUpdaterArgument(args, '--target')
    if (targetRoot
        && isRuntimeOutsideTarget(process.execPath, targetRoot)
        && !args.some(argument => argument.toLowerCase() === '--staged-run')) {
      args.push('--staged-run')
    }
    updaterFinished = false
    let latestVersion = ''
    let failureHandled = false
    const handleFailure = (message: string): void => {
      if (failureHandled) return
      failureHandled = true
      updaterFinished = true
      updaterProcess = undefined
      window?.webContents.send('updater:event', { event: 'error', payload: { message } })
      scheduleManagerRelaunchAfterUpdateFailure(targetRoot)
    }
    let child: ChildProcessWithoutNullStreams
    try {
      child = spawn(executable, args, {
        cwd: path.dirname(executable),
        windowsHide: true,
        env: { ...process.env },
      })
    } catch (error) {
      const message = `无法启动更新事务：${error instanceof Error ? error.message : String(error)}`
      handleFailure(message)
      return { success: false, message }
    }
    updaterProcess = child
    const lines = createInterface({ input: child.stdout })
    lines.on('line', (line) => {
      try {
        const message = JSON.parse(line) as { event?: string; payload?: unknown }
        if (message.event) {
          if (message.event === 'result' && typeof (message.payload as { latestVersion?: unknown })?.latestVersion === 'string') {
            latestVersion = (message.payload as { latestVersion: string }).latestVersion
          }
          window?.webContents.send('updater:event', message)
        } else window?.webContents.send('updater:event', { event: 'result', payload: message })
      } catch {
        window?.webContents.send('updater:event', { event: 'log', payload: { message: line } })
      }
    })
    child.stderr.on('data', (chunk) => {
      window?.webContents.send('updater:event', { event: 'stderr', payload: { message: String(chunk) } })
    })
    child.on('error', (error) => {
      handleFailure(`更新事务启动或运行失败：${error.message}`)
    })
    child.on('exit', (code, signal) => {
      updaterFinished = true
      updaterProcess = undefined
      window?.webContents.send('updater:event', { event: 'exit', payload: { code, signal } })
      if (code === 0 && !failureHandled) {
        if (targetRoot) {
          handoffCleanupAndRestart(targetRoot, latestVersion || readUpdaterArgument(args, '--current-version') || '0.0.0')
        } else {
          window?.webContents.send('updater:event', { event: 'error', payload: { message: '更新完成，但没有找到安装根目录，已停止自动重启。' } })
        }
        return
      }
      handleFailure(`更新事务未成功完成（退出码 ${code ?? '无'}${signal ? `，信号 ${signal}` : ''}），正在尝试恢复 Manager。`)
    })
    return { success: true, message: '更新事务已启动。' }
  })
  ipcMain.handle('updater:close', () => {
    if ((updaterProcess && !updaterFinished) || updaterRelaunchPending) return false
    window?.close()
    return true
  })
}

function readUpdaterArgument(args: string[], name: string): string | undefined {
  const index = args.findIndex(argument => argument.toLowerCase() === name.toLowerCase())
  const value = index >= 0 ? args[index + 1] : undefined
  return value && !value.startsWith('--') ? value : undefined
}

function scheduleManagerRelaunchAfterUpdateFailure(targetRoot: string | undefined): void {
  const development = app.isPackaged
    ? undefined
    : { executablePath: process.execPath, appDirectory: path.resolve(__dirname, '..') }
  const plan = resolveManagerRelaunchExecutable(targetRoot, development)
  if (!plan) {
    window?.webContents.send('updater:event', {
      event: 'log',
      payload: { message: '更新未完成，且未找到可重新启动的 Manager。请手动重新启动工具。' },
    })
    return
  }
  updaterRelaunchPending = true
  setTimeout(() => {
    try {
      const relaunch = spawn(plan.executablePath, plan.arguments, {
        cwd: plan.workingDirectory,
        detached: true,
        stdio: 'ignore',
        windowsHide: true,
        env: { ...process.env },
      })
      relaunch.once('error', (error) => {
        updaterRelaunchPending = false
        window?.webContents.send('updater:event', {
          event: 'error',
          payload: { message: `自动重新启动 Manager 失败：${error.message}` },
        })
      })
      relaunch.once('spawn', () => {
        relaunch.unref()
        updaterRelaunchPending = false
        window?.webContents.send('updater:event', {
          event: 'log',
          payload: { message: '更新未完成，已重新启动原版本 Manager。' },
        })
        setTimeout(() => app.quit(), 250)
      })
    } catch (error) {
      updaterRelaunchPending = false
      window?.webContents.send('updater:event', {
        event: 'error',
        payload: { message: `自动重新启动 Manager 失败：${String(error)}` },
      })
    }
  }, 1500)
}

function handoffCleanupAndRestart(targetRoot: string, version: string): void {
  try {
    const plan = createElectronUpdaterCleanupHandoffPlan(
      targetRoot,
      path.dirname(process.execPath),
      process.pid,
      version,
    )
    const cleanup = spawn(plan.executablePath, plan.arguments, {
      cwd: plan.workingDirectory,
      detached: true,
      stdio: 'ignore',
      windowsHide: true,
      env: plan.environment,
    })
    cleanup.once('error', (error) => {
      window?.webContents.send('updater:event', { event: 'error', payload: { message: `更新交接失败：${error.message}` } })
    })
    cleanup.once('spawn', () => {
      cleanup.unref()
      window?.webContents.send('updater:event', { event: 'log', payload: { message: '新版已安装，正在清理旧文件并重启 Manager。' } })
      setTimeout(() => app.quit(), 250)
    })
  } catch (error) {
    window?.webContents.send('updater:event', { event: 'error', payload: { message: `更新交接失败：${String(error)}` } })
  }
}

function invoke(method: string, params?: unknown): Promise<unknown> {
  if (!host) throw new Error('.NET Host 尚未启动。')
  return host.invoke(method, params)
}

function unwrapValidation<T>(response: unknown): T {
  if (response && typeof response === 'object' && 'validation' in response) {
    return (response as { validation?: T }).validation as T
  }
  return response as T
}

function registerIpc(): void {
  ipcMain.handle('app:getSnapshot', () => invoke('app.getSnapshot'))
  ipcMain.handle('settings:save', (_event, settings) => invoke('settings.save', settings))
  ipcMain.handle('game:selectDirectory', async () => {
    const result = await dialog.showOpenDialog(window!, { properties: ['openDirectory'], title: '选择 Loopstructor 2: Skyspine 游戏目录' })
    if (result.canceled || result.filePaths.length === 0) return null
    return unwrapValidation(await invoke('game.validate', { path: result.filePaths[0] }))
  })
  ipcMain.handle('game:validate', async (_event, gamePath: string) => unwrapValidation(await invoke('game.validate', { path: gamePath })))
  ipcMain.handle('editor:selectProject', async () => {
    const result = await dialog.showOpenDialog(window!, { properties: ['openDirectory'], title: '选择 Loopstructor 2 Unity 工程' })
    return result.canceled || result.filePaths.length === 0 ? null : invoke('editor.validateProject', { path: result.filePaths[0] })
  })
  ipcMain.handle('editor:validateProject', (_event, projectPath: string) => invoke('editor.validateProject', { path: projectPath }))
  ipcMain.handle('editor:installBridge', () => invoke('editor.installBridge'))
  ipcMain.handle('editor:uninstallBridge', () => invoke('editor.uninstallBridge'))
  ipcMain.handle('editor:listInstances', () => invoke('editor.listInstances'))
  ipcMain.handle('editor:connect', (_event, instanceId: string) => invoke('editor.connect', { instanceId }))
  ipcMain.handle('editor:disconnect', () => invoke('editor.disconnect'))
  ipcMain.handle('plugin:install', () => invoke('plugin.install'))
  ipcMain.handle('plugin:setEnabled', (_event, enabled: boolean) => invoke('plugin.setEnabled', { enabled }))
  ipcMain.handle('plugin:uninstall', () => invoke('plugin.uninstall'))
  ipcMain.handle('game:launch', () => invoke('game.launch'))
  ipcMain.handle('connection:refresh', () => invoke('connection.refresh'))
  ipcMain.handle('cheat:command', (_event, command: string, args: unknown) => invoke('cheat.command', { command, arguments: args ?? {} }))
  ipcMain.handle('cache:read', () => invoke('cache.read'))
  ipcMain.handle('flow:readProgress', () => invoke('flow.readProgress'))
  ipcMain.handle('automation:querySetup', () => invoke('automation.querySetup'))
  ipcMain.handle('automation:start', () => invoke('automation.start'))
  ipcMain.handle('automation:pause', () => invoke('automation.pause'))
  ipcMain.handle('automation:resume', () => invoke('automation.resume'))
  ipcMain.handle('automation:stop', () => invoke('automation.stop'))
  ipcMain.handle('update:check', () => invoke('update.check'))
  ipcMain.handle('update:inspectProcesses', () => invoke('update.inspectProcesses'))
  ipcMain.handle('update:closeGame', () => invoke('update.closeGame'))
  ipcMain.handle('update:apply', () => applyUpdateAndScheduleManagerExit(
    () => invoke('update.apply', { desktopProcessId: process.pid }),
    scheduleManagerExitForUpdate,
  ))
  ipcMain.handle('diagnostics:openEvidence', () => invoke('diagnostics.openEvidence'))
  ipcMain.handle('backups:open', () => invoke('backups.open'))
  ipcMain.handle('backups:list', () => invoke('backups.list'))
  ipcMain.handle('backups:star', (_event, backupId: string, name?: string) => invoke('backups.star', { backupId, name }))
  ipcMain.handle('backups:starActive', (_event, name?: string) => invoke('backups.starActive', { name }))
  ipcMain.handle('backups:renameStarred', (_event, starredId: string, name: string) => invoke('backups.renameStarred', { starredId, name }))
  ipcMain.handle('backups:deleteStarred', (_event, starredId: string) => invoke('backups.deleteStarred', { starredId }))
  ipcMain.handle('backups:restoreStarred', (_event, starredId: string) => {
    if (!host) throw new Error('.NET Host 尚未启动。')
    return host.invoke('backups.restoreStarred', { starredId }, 120000)
  })
  ipcMain.handle('backups:openStarred', () => invoke('backups.openStarred'))
  ipcMain.handle('backups:restore', (_event, backupId: string) => {
    if (!host) throw new Error('.NET Host 尚未启动。')
    return host.invoke('backups.restore', { backupId }, 120000)
  })
  ipcMain.handle('logs:clear', () => invoke('logs.clear'))
  ipcMain.handle('window:minimize', () => window?.minimize())
  ipcMain.handle('window:toggleMaximize', () => window?.isMaximized() ? window.unmaximize() : window?.maximize())
  ipcMain.handle('window:close', () => window?.close())
  ipcMain.handle('window:setZoom', (_event, factor: number) => {
    const normalized = Math.min(2, Math.max(0.75, factor))
    window?.webContents.setZoomFactor(normalized)
    return normalized
  })
  ipcMain.on('window:systemMenu', (_event, point: { x: number; y: number }) => {
    const menu = Menu.buildFromTemplate([
      { label: '最小化', click: () => window?.minimize() },
      { label: window?.isMaximized() ? '还原' : '最大化', click: () => window?.isMaximized() ? window.unmaximize() : window?.maximize() },
      { type: 'separator' },
      { label: '关闭', click: () => window?.close() },
    ])
    menu.popup({ window, x: Math.round(point.x), y: Math.round(point.y) })
  })
}

app.on('before-quit', (event) => {
  if (quitAfterHostShutdown || !host) return
  event.preventDefault()
  if (hostShutdown) return
  if (updateExitScheduled) logUpdateHandoff('before-quit received; stopping .NET Host before exit')
  const activeHost = host
  hostShutdown = activeHost.stop()
    .catch(error => console.error('等待 .NET Host 退出失败。', error))
    .finally(() => {
      host = undefined
      quitAfterHostShutdown = true
      if (updateExitScheduled) logUpdateHandoff('Host stopped; quitting after update hand-off')
      app.quit()
      if (updateExitScheduled) {
        setTimeout(() => {
          logUpdateHandoff('post-handoff app.quit() did not exit within 2s; forcing app.exit(0)')
          app.exit(0)
        }, 2000)
      }
    })
})
app.on('window-all-closed', () => app.quit())
