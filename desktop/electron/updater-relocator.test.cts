import assert from 'node:assert/strict'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import test from 'node:test'
import {
  applyUpdateAndScheduleManagerExit,
  createElectronUpdaterCleanupHandoffPlan,
  createElectronUpdaterRelocationPlan,
  cleanupElectronUpdaterRuntimeCopy,
  cleanupElectronUpdaterRuntimeCopies,
  signalUpdaterWindowReady,
  stripUpdaterTransportArguments,
  isRuntimeOutsideTarget,
  isStagedUpdaterRun,
  resolveManagerRelaunchExecutable,
  stageElectronUpdaterRuntime,
} from './updater-relocator.cjs'

test('signals a visible updater window and strips transport-only arguments', () => {
  const temporary = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-updater-ready-test-'))
  try {
    const signalPath = path.join(temporary, 'ready-test.signal')
    const args = ['apply', '--window-ready-file', signalPath, '--desktop-staged-run', '--target', 'release']

    assert.equal(signalUpdaterWindowReady(args, temporary, 4321), signalPath)
    assert.equal(fs.readFileSync(signalPath, 'utf8'), '4321')
    assert.deepEqual(stripUpdaterTransportArguments(args), ['apply', '--target', 'release'])
  } finally {
    fs.rmSync(temporary, { recursive: true, force: true })
  }
})

test('schedules Manager exit when the Host confirms updater startup', async () => {
  let exits = 0
  const response = await applyUpdateAndScheduleManagerExit(
    async () => ({ success: true, message: 'updater started' }),
    () => { exits += 1 },
  )

  assert.deepEqual(response, { success: true, message: 'updater started' })
  assert.equal(exits, 1)
})

test('keeps Manager open when updater startup is not confirmed', async () => {
  let exits = 0
  const response = await applyUpdateAndScheduleManagerExit(
    async () => ({ success: false, message: 'updater failed' }),
    () => { exits += 1 },
  )

  assert.deepEqual(response, { success: false, message: 'updater failed' })
  assert.equal(exits, 0)
})

test('hands cleanup to the installed updater after the Electron window exits', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-electron-cleanup-handoff-test-'))
  try {
    const target = path.join(root, 'release')
    const installedUpdater = path.join(target, 'manager', 'Loopstructor.AutoPlayer.Updater.exe')
    const temporaryRuntime = path.join(root, 'temporary', 'electron-runtime')
    fs.mkdirSync(path.dirname(installedUpdater), { recursive: true })
    fs.mkdirSync(temporaryRuntime, { recursive: true })
    fs.writeFileSync(installedUpdater, 'updater')

    const plan = createElectronUpdaterCleanupHandoffPlan(
      target,
      temporaryRuntime,
      4321,
      '0.6.76',
      { TEST_ENVIRONMENT: 'preserved' },
    )

    assert.equal(plan.executablePath, installedUpdater)
    assert.equal(plan.workingDirectory, path.dirname(installedUpdater))
    assert.deepEqual(plan.arguments, [
      'cleanup',
      '--target', target,
      '--current-version', '0.6.76',
      '--wait-pid', '4321',
      '--restart-manager',
      '--json',
    ])
    assert.equal(plan.environment.TEST_ENVIRONMENT, 'preserved')
    assert.equal(plan.environment.LOOPSTRUCTOR_AUTOPLAYER_CLEANUP_UPDATER_RUNTIME, temporaryRuntime)
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('copies the complete Electron runtime outside the installation tree', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-electron-relocator-test-'))
  try {
    const source = path.join(root, 'release', 'manager')
    const temporary = path.join(root, 'temporary')
    fs.mkdirSync(path.join(source, 'resources'), { recursive: true })
    const executable = path.join(source, 'Loopstructor-2-QA-Tool.exe')
    fs.writeFileSync(executable, 'manager')
    fs.writeFileSync(path.join(source, 'resources', 'app.asar'), 'asar')

    const plan = createElectronUpdaterRelocationPlan(source, executable, temporary)
    stageElectronUpdaterRuntime(source, plan)

    assert.ok(plan.destinationRoot.startsWith(path.resolve(temporary) + path.sep))
    assert.equal(fs.readFileSync(plan.executablePath, 'utf8'), 'manager')
    assert.equal(fs.readFileSync(path.join(plan.destinationRoot, 'resources', 'app.asar'), 'utf8'), 'asar')
    assert.equal(isStagedUpdaterRun(['apply', '--desktop-staged-run']), true)
    assert.equal(isStagedUpdaterRun(['apply']), false)
    assert.equal(isRuntimeOutsideTarget(plan.executablePath, path.join(root, 'release')), true)
    assert.equal(isRuntimeOutsideTarget(executable, path.join(root, 'release')), false)

    cleanupElectronUpdaterRuntimeCopy(plan.destinationRoot, source, temporary)
    assert.equal(fs.existsSync(plan.destinationRoot), false)

    const current = path.join(temporary, 'electron-current')
    fs.mkdirSync(current, { recursive: true })
    cleanupElectronUpdaterRuntimeCopy(current, current, temporary)
    assert.equal(fs.existsSync(current), true)
    cleanupElectronUpdaterRuntimeCopies(source, temporary)
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('copies the launcher executable while hard-linking the remaining runtime', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-electron-relocator-lock-test-'))
  try {
    const source = path.join(root, 'release', 'manager')
    const temporary = path.join(root, 'temporary')
    fs.mkdirSync(path.join(source, 'resources'), { recursive: true })
    const executable = path.join(source, 'Loopstructor-2-QA-Tool.exe')
    const asar = path.join(source, 'resources', 'app.asar')
    fs.writeFileSync(executable, 'manager')
    fs.writeFileSync(asar, 'asar')

    const plan = createElectronUpdaterRelocationPlan(source, executable, temporary)
    stageElectronUpdaterRuntime(source, plan)

    assert.notEqual(fs.statSync(plan.executablePath).ino, fs.statSync(executable).ino)
    assert.equal(fs.statSync(path.join(plan.destinationRoot, 'resources', 'app.asar')).ino, fs.statSync(asar).ino)
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('relaunches the installed root launcher without updater arguments', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-manager-relaunch-launcher-test-'))
  try {
    const target = path.join(root, 'Loopstructor-2-QA-Tool')
    const launcher = path.join(target, 'Loopstructor-2-QA-Tool.exe')
    const manager = path.join(target, 'manager', 'Loopstructor-2-QA-Tool.exe')
    fs.mkdirSync(path.dirname(manager), { recursive: true })
    fs.writeFileSync(launcher, 'launcher')
    fs.writeFileSync(manager, 'manager')

    const plan = resolveManagerRelaunchExecutable(target)

    assert.ok(plan)
    assert.equal(plan.executablePath, launcher)
    assert.equal(plan.workingDirectory, target)
    assert.deepEqual(plan.arguments, [])
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('relaunches the manager executable when only the manager directory is installed', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-manager-relaunch-manager-test-'))
  try {
    const target = path.join(root, 'Loopstructor-2-QA-Tool')
    const manager = path.join(target, 'manager', 'Loopstructor-2-QA-Tool.exe')
    fs.mkdirSync(path.dirname(manager), { recursive: true })
    fs.writeFileSync(manager, 'manager')

    const plan = resolveManagerRelaunchExecutable(target)

    assert.ok(plan)
    assert.equal(plan.executablePath, manager)
    assert.equal(plan.workingDirectory, path.dirname(manager))
    assert.deepEqual(plan.arguments, [])
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('does not relaunch when the target root or installed executable is missing', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-manager-relaunch-missing-test-'))
  try {
    const emptyTarget = path.join(root, 'empty')
    const missingTarget = path.join(root, 'missing')
    const development = {
      executablePath: path.join(root, 'electron.exe'),
      appDirectory: path.join(root, 'desktop'),
    }
    fs.mkdirSync(emptyTarget, { recursive: true })
    fs.mkdirSync(development.appDirectory, { recursive: true })
    fs.writeFileSync(development.executablePath, 'electron')

    assert.equal(resolveManagerRelaunchExecutable(undefined), undefined)
    assert.equal(resolveManagerRelaunchExecutable('   '), undefined)
    assert.equal(resolveManagerRelaunchExecutable(missingTarget), undefined)
    assert.equal(resolveManagerRelaunchExecutable(emptyTarget), undefined)
    assert.equal(resolveManagerRelaunchExecutable(undefined, development), undefined)
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})

test('relaunches the development Electron app when no installed executable exists', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'loopstructor-manager-relaunch-dev-test-'))
  try {
    const target = path.join(root, 'repository')
    const development = {
      executablePath: path.join(root, 'node_modules', 'electron', 'dist', 'electron.exe'),
      appDirectory: path.join(target, 'desktop'),
    }
    fs.mkdirSync(development.appDirectory, { recursive: true })
    fs.mkdirSync(path.dirname(development.executablePath), { recursive: true })
    fs.writeFileSync(development.executablePath, 'electron')

    const plan = resolveManagerRelaunchExecutable(target, development)

    assert.ok(plan)
    assert.equal(plan.executablePath, development.executablePath)
    assert.equal(plan.workingDirectory, development.appDirectory)
    assert.deepEqual(plan.arguments, [development.appDirectory])
    assert.equal(plan.arguments.some(argument => argument.toLowerCase() === '--updater'), false)
    assert.equal(
      resolveManagerRelaunchExecutable(target, {
        executablePath: development.executablePath,
        appDirectory: path.join(root, 'missing-desktop'),
      }),
      undefined,
    )
  } finally {
    fs.rmSync(root, { recursive: true, force: true })
  }
})
