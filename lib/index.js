import fs from 'node:fs'
import { fileURLToPath } from 'node:url'
import { Remote, TypertRemoteService } from '@deepseek-ai/dsh-typert-protocol'
import { HelperBridge } from './bridge.js'
import { stageHelperExecutable } from './helper-runtime.js'
import { TranslationManager } from './manager.js'
import { MAX_MAX_CHARS, MIN_MAX_CHARS } from './prompt.js'
import { SettingsStore, settingsFile } from './settings.js'

const HELPER_EXE = fileURLToPath(new URL('../bin/win-x64/DSHSelectionHelper.exe', import.meta.url))

function localized(value) {
  if (typeof value === 'string') return value
  if (value && typeof value === 'object') {
    if (typeof value.zh === 'string') return value.zh
    if (typeof value.en === 'string') return value.en
    for (const entry of Object.values(value)) if (typeof entry === 'string') return entry
  }
  return ''
}

function supportsHelper(platform, env) {
  // The bundled helper targets Windows x64. Desktop is the primary host;
  // a Windows `dsh web` profile can use the same private child channel too.
  return platform === 'win32'
}

export class SelectionTranslateService extends TypertRemoteService {
  constructor(ctx) {
    super(ctx, 'localSelectionTranslate')
    this.ctx = ctx
    // The Gateway invokes Remote methods through a service proxy. Native
    // private methods require the real receiver, so pin both entry points.
    this.state = this.state.bind(this)
    this.update = this.update.bind(this)
    this.platform = process.platform
    this.env = process.env
    this.exePath = HELPER_EXE
    this.supported = supportsHelper(this.platform, this.env)
    this.disposed = false
    this.store = new SettingsStore(settingsFile(this.env))
    this.settings = this.store.get()
    this.bridge = null
    this.manager = null
    this.bridgeState = { status: this.supported ? 'starting' : 'unsupported', lastError: '' }
    this.fatal = ''
    this.wasRunning = false
    this.catalogCache = { default: null, groups: [] }
    this.ready = this.#start().catch((error) => {
      this.fatal = error instanceof Error ? error.message : String(error)
      this.bridgeState = { status: 'error', lastError: this.fatal }
      this.#log('service startup failed', error)
    })
    this.ctx.effect(() => () => this.dispose())
  }

  #log(...parts) {
    const text = parts.map((part) => part instanceof Error ? part.message : String(part)).join(' ')
    const logger = this.ctx.logger
    try {
      if (logger && typeof logger.warn === 'function') logger.warn(`selection-translate: ${text}`)
      else console.warn(`selection-translate: ${text}`)
    } catch {
      // Logging must never affect an active translation.
    }
  }

  async #readCatalog() {
    try {
      const controller = this.ctx.get('modelController')
      if (!controller || typeof controller.catalog !== 'function') return { default: null, groups: [] }
      const raw = await controller.catalog()
      const groups = Array.isArray(raw?.groups)
        ? raw.groups.map((group) => ({
          id: String(group.id ?? ''),
          name: localized(group.name) || String(group.id ?? ''),
          models: Array.isArray(group.models)
            ? group.models.map((model) => ({
              id: String(model.id ?? ''),
              name: localized(model.name) || String(model.id ?? '')
            })).filter((model) => model.id.length > 0)
            : []
        })).filter((group) => group.id.length > 0)
        : []
      const d = raw?.default
      const selectedDefault = d && typeof d.provider === 'string' && typeof d.model === 'string'
        ? { provider: d.provider, model: d.model }
        : null
      return { default: selectedDefault, groups }
    } catch (error) {
      this.#log('model catalog unavailable', error)
      return this.catalogCache
    }
  }

  async #start() {
    this.settings = await this.store.load()
    if (this.disposed) return
    this.catalogCache = await this.#readCatalog()
    if (!this.supported) {
      this.bridgeState = {
        status: 'unsupported',
        lastError: '划词助手仅支持 Windows 版 DSH Desktop。'
      }
      return
    }
    // A workspace sandbox may label the bundled executable Low. Launching it
    // directly would make UIPI hide Edge/Word input from the helper. Run the
    // packaged helper from a normal-integrity LocalAppData cache instead.
    const bundledHelper = this.exePath
    try {
      this.exePath = await stageHelperExecutable(bundledHelper, { env: this.env })
      if (this.exePath !== bundledHelper) this.#log('helper launch cache', this.exePath)
    } catch (error) {
      this.#log('helper staging failed; using bundled path', error)
      this.exePath = bundledHelper
    }
    if (!fs.existsSync(this.exePath)) {
      this.bridgeState = {
        status: 'error',
        lastError: '未找到随插件附带的划词助手，请重新安装完整插件包。'
      }
      return
    }
    const sessionController = this.ctx.get('sessionController')
    const workspaceRegistry = this.ctx.get('workspaceRegistry')
    const workingDirectory = this.ctx.get('workingDirectory')
    const llm = this.ctx.get('llm')
    if (!sessionController || !workspaceRegistry || !workingDirectory || !llm) {
      this.bridgeState = {
        status: 'error',
        lastError: 'DSH 会话或模型服务尚未就绪，暂时无法启动划词助手。'
      }
      return
    }
    this.manager = new TranslationManager({
      sessionController,
      workspaceRegistry,
      workingDirectory,
      llm,
      getSettings: () => this.settings,
      send: (message) => this.bridge?.send(message) ?? false,
      log: (...parts) => this.#log(...parts)
    })
    this.bridge = new HelperBridge({
      exePath: this.exePath,
      enabled: this.settings.enabled,
      onMessage: (message) => this.manager?.handleMessage(message),
      onStatus: (state) => this.#onBridgeStatus(state),
      log: (...parts) => this.#log(...parts)
    })
    this.bridge.currentMaxChars = this.settings.maxChars
    this.bridge.start()
    if (!this.settings.enabled) this.bridgeState = { status: 'disabled', lastError: '' }
  }

  #onBridgeStatus(state) {
    this.bridgeState = state
    if (state.status === 'running') {
      this.wasRunning = true
      this.bridge?.send({
        type: 'settings',
        enabled: this.settings.enabled,
        maxChars: this.settings.maxChars
      })
    } else {
      if (this.wasRunning) void this.manager?.cancelAll()
      this.wasRunning = false
    }
  }

  /**
   * Settings-page snapshot: helper health, effective settings and configured models.
   * @returns {Promise<object>} JSON-safe state for the Client settings section.
   */
  async state() {
    await this.ready
    this.catalogCache = await this.#readCatalog()
    return {
      supported: this.supported,
      helper: {
        status: this.bridgeState.status,
        lastError: this.bridgeState.lastError || this.fatal || ''
      },
      settings: {
        enabled: this.settings.enabled,
        maxChars: this.settings.maxChars,
        modelOverride: this.settings.modelOverride ? { ...this.settings.modelOverride } : null
      },
      defaultModel: this.catalogCache.default ? { ...this.catalogCache.default } : null,
      groups: this.catalogCache.groups
    }
  }

  /**
   * Persist settings, validate a chosen model against DSH's catalog, and apply
   * the master switch immediately. Only later translations observe the change.
   * @param {{enabled?: boolean, maxChars?: number, modelOverride?: {provider: string, model: string} | null}} settings changed fields.
   * @returns {Promise<object>} refreshed settings-page snapshot.
   */
  async update(settings) {
    await this.ready
    if (!settings || typeof settings !== 'object' || Array.isArray(settings)) {
      throw new Error('设置格式无效。')
    }
    const patch = {}
    if ('enabled' in settings) {
      if (typeof settings.enabled !== 'boolean') throw new Error('总开关必须是布尔值。')
      patch.enabled = settings.enabled
    }
    if ('maxChars' in settings) {
      if (!Number.isInteger(settings.maxChars) || settings.maxChars < MIN_MAX_CHARS || settings.maxChars > MAX_MAX_CHARS) {
        throw new Error(`字符上限必须是 ${MIN_MAX_CHARS}–${MAX_MAX_CHARS} 之间的整数。`)
      }
      patch.maxChars = settings.maxChars
    }
    if ('modelOverride' in settings) {
      const chosen = settings.modelOverride
      if (chosen === null) {
        patch.modelOverride = null
      } else if (chosen && typeof chosen.provider === 'string' && typeof chosen.model === 'string') {
        this.catalogCache = await this.#readCatalog()
        const known = this.catalogCache.groups.some((group) => group.id === chosen.provider
          && group.models.some((model) => model.id === chosen.model))
        if (!known) throw new Error('所选模型当前不在 DSH 可用模型列表中，请重新选择。')
        patch.modelOverride = { provider: chosen.provider, model: chosen.model }
      } else {
        throw new Error('模型覆盖的格式无效。')
      }
    }
    if (Object.keys(patch).length === 0) return this.state()
    this.settings = await this.store.update(patch)
    if (this.bridge) {
      this.bridge.send({
        type: 'settings',
        enabled: this.settings.enabled,
        maxChars: this.settings.maxChars
      })
      this.bridge.configure(this.settings.enabled)
      if (!this.settings.enabled) this.bridgeState = { status: 'disabled', lastError: '' }
    }
    return this.state()
  }

  async dispose() {
    if (this.disposed) return
    this.disposed = true
    await this.ready
    try {
      await this.manager?.cancelAll()
    } catch (error) {
      this.#log('cancel on dispose failed', error)
    }
    try {
      await this.bridge?.stop()
    } catch (error) {
      this.#log('bridge stop failed', error)
    }
  }
}

// Decorator-syntax-free Remote markers, kept in step with the installed
// typert-protocol. Parameter names are simple identifiers because the Gateway
// derives their wire names from method source.
const proto = SelectionTranslateService.prototype
function markRemote(method) {
  const context = {
    private: false,
    static: false,
    name: method,
    addInitializer(callback) { this.callback = callback }
  }
  Remote(method)(undefined, context)
  context.callback.call(Object.create(proto))
}
markRemote('state')
markRemote('update')

// These Host services are provided by later-starting built-in plugins during a
// cold DSH boot. Declaring them as inject dependencies makes Cordis wait to
// activate this plugin until they exist (otherwise #start used to give up with
// "服务尚未就绪" and never retried until the plugin was toggled).
export const inject = ['sessionController', 'workspaceRegistry', 'workingDirectory', 'llm']

export function apply(ctx) {
  new SelectionTranslateService(ctx)
}
