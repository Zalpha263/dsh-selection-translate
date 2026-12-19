import fs from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import { DEFAULT_MAX_CHARS, MAX_MAX_CHARS, MIN_MAX_CHARS } from './prompt.js'

/**
 * @returns {{enabled: boolean, maxChars: number, modelOverride: {provider: string, model: string} | null}}
 */
export function defaultSettings() {
  return { enabled: true, maxChars: DEFAULT_MAX_CHARS, modelOverride: null }
}

/**
 * Validate persisted or remote-supplied settings. Invalid user choices throw;
 * malformed persisted records are repaired by the loader.
 * @param {unknown} input candidate settings.
 * @param {ReturnType<typeof defaultSettings>} base values for omitted fields.
 */
export function normalizeSettings(input, base = defaultSettings()) {
  const next = { ...base }
  if (!input || typeof input !== 'object') return next
  if (typeof input.enabled === 'boolean') next.enabled = input.enabled
  if (Number.isInteger(input.maxChars) && input.maxChars >= MIN_MAX_CHARS && input.maxChars <= MAX_MAX_CHARS) {
    next.maxChars = input.maxChars
  }
  if (input.modelOverride === null) {
    next.modelOverride = null
  } else if (input.modelOverride && typeof input.modelOverride === 'object'
    && typeof input.modelOverride.provider === 'string' && input.modelOverride.provider.length > 0
    && typeof input.modelOverride.model === 'string' && input.modelOverride.model.length > 0) {
    next.modelOverride = { provider: input.modelOverride.provider, model: input.modelOverride.model }
  }
  return next
}

/**
 * Settings live under DSH's per-plugin storage directory, never inside the plugin package.
 * @param {NodeJS.ProcessEnv} env process environment.
 */
export function settingsFile(env = process.env) {
  const home = env.DSH_HOME && env.DSH_HOME.length > 0 ? env.DSH_HOME : path.join(os.homedir(), '.dsh')
  return path.join(home, 'storages', 'dsh-selection-translate', 'settings.json')
}

export class SettingsStore {
  /** @param {string} file absolute JSON path. */
  constructor(file) {
    this.file = file
    this.value = defaultSettings()
    this.chain = Promise.resolve()
  }

  async load() {
    try {
      const parsed = JSON.parse(await fs.readFile(this.file, 'utf8'))
      this.value = normalizeSettings(parsed)
    } catch (error) {
      this.value = defaultSettings()
      if (error && error.code !== 'ENOENT') {
        // A damaged settings file must not disable selection translation.
        this.value = defaultSettings()
      }
    }
    return this.get()
  }

  get() {
    return {
      ...this.value,
      modelOverride: this.value.modelOverride ? { ...this.value.modelOverride } : null
    }
  }

  /**
   * Merge and persist one settings patch. Writes are serialized and atomic.
   * @param {Partial<ReturnType<typeof defaultSettings>>} patch fields to update.
   */
  async update(patch) {
    const apply = async () => {
      const next = normalizeSettings(patch, this.value)
      await fs.mkdir(path.dirname(this.file), { recursive: true })
      const temp = `${this.file}.${process.pid}.${Date.now()}.tmp`
      await fs.writeFile(temp, JSON.stringify(next, null, 2) + '\n', 'utf8')
      await fs.rename(temp, this.file)
      this.value = next
      return this.get()
    }
    const pending = this.chain.then(apply, apply)
    this.chain = pending.catch(() => {})
    return pending
  }
}
