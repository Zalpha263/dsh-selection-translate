import { spawn } from 'node:child_process'
import crypto from 'node:crypto'

const MAX_LINE_BYTES = 4 * 1024 * 1024
const RESTART_BACKOFF_MS = [400, 1000, 2500, 5000, 10000]
const ENV_KEYS = ['SystemRoot', 'SYSTEMROOT', 'windir', 'WINDIR', 'TEMP', 'TMP', 'USERPROFILE', 'LOCALAPPDATA', 'APPDATA', 'PATH']

function sameSecret(a, b) {
  if (typeof a !== 'string' || typeof b !== 'string') return false
  const left = Buffer.from(a)
  const right = Buffer.from(b)
  return left.length === right.length && crypto.timingSafeEqual(left, right)
}

function minimalChildEnv(env, token, extra) {
  const child = {}
  for (const key of ENV_KEYS) if (typeof env[key] === 'string') child[key] = env[key]
  child.DSH_SELECTION_TRANSLATE_TOKEN = token
  return { ...child, ...extra }
}

/**
 * Owns the single helper child and the private NDJSON channel on its stdin/stdout.
 * Using anonymous inherited pipes avoids Windows named-pipe ACL differences
 * between Node and .NET; no other local process can open these handles.
 */
export class HelperBridge {
  constructor(options) {
    this.exePath = options.exePath
    this.spawnArgs = options.spawnArgs ?? []
    this.token = options.token ?? crypto.randomBytes(24).toString('hex')
    this.env = options.env ?? process.env
    this.extraEnv = options.extraEnv ?? {}
    this.onMessage = options.onMessage
    this.onStatus = options.onStatus ?? (() => {})
    this.log = options.log ?? (() => {})
    this.enabled = options.enabled !== false
    this.status = this.enabled ? 'starting' : 'disabled'
    this.lastError = ''
    this.currentMaxChars = 6000
    this.started = false
    this.child = null
    this.authenticated = false
    this.stdoutBuffer = ''
    this.timer = null
    this.stopping = false
    this.restartTimes = []
    this.stderrTail = ''
  }

  start() {
    if (this.started || this.stopping) return
    this.started = true
    if (this.enabled) this.#spawn()
    else this.#setStatus('disabled')
  }

  getState() {
    return { status: this.status, lastError: this.lastError }
  }

  #setStatus(status, lastError = '') {
    if (this.status === status && this.lastError === lastError) return
    this.status = status
    this.lastError = lastError
    this.onStatus({ status, lastError })
  }

  #spawn() {
    if (this.stopping || !this.enabled || this.child) return
    this.#setStatus('starting')
    let child
    try {
      child = spawn(this.exePath, this.spawnArgs, {
        windowsHide: true,
        stdio: ['pipe', 'pipe', 'pipe'],
        env: minimalChildEnv(this.env, this.token, this.extraEnv)
      })
    } catch (error) {
      this.#setStatus('error', `无法启动随插件附带的划词助手：${error.message}`)
      return
    }
    this.child = child
    this.authenticated = false
    this.stdoutBuffer = ''
    this.stderrTail = ''
    let settled = false
    const gone = (reason) => {
      if (settled) return
      settled = true
      this.#onChildGone(child, reason)
    }
    child.stdin.on('error', () => {})
    child.stdout.setEncoding('utf8')
    child.stderr.setEncoding('utf8')
    child.stdout.on('data', (chunk) => this.#onStdout(child, chunk))
    child.stderr.on('data', (chunk) => {
      this.stderrTail = (this.stderrTail + chunk).slice(-2000)
      this.log('helper stderr', chunk.trim().slice(0, 500))
    })
    child.once('error', (error) => gone(`启动或运行失败：${error.message}`))
    child.once('exit', (code, signal) => gone(`异常退出（code=${code ?? 'null'}, signal=${signal ?? 'null'}）`))
  }

  #onStdout(child, chunk) {
    if (this.child !== child) return
    this.stdoutBuffer += chunk
    if (Buffer.byteLength(this.stdoutBuffer, 'utf8') > MAX_LINE_BYTES) {
      this.#terminateChild(child)
      return
    }
    let newline
    while ((newline = this.stdoutBuffer.indexOf('\n')) >= 0) {
      const line = this.stdoutBuffer.slice(0, newline).trim()
      this.stdoutBuffer = this.stdoutBuffer.slice(newline + 1)
      if (line.length === 0) continue
      let message
      try {
        message = JSON.parse(line)
      } catch {
        this.#terminateChild(child)
        return
      }
      if (!this.authenticated) {
        if (message?.type !== 'hello' || message?.protocol !== 1 || !sameSecret(message?.token, this.token)) {
          this.#terminateChild(child)
          return
        }
        this.authenticated = true
        this.restartTimes = []
        this.#setStatus('running')
        this.send({ type: 'settings', enabled: true, maxChars: this.currentMaxChars })
        continue
      }
      try {
        this.onMessage(message)
      } catch (error) {
        this.log('helper message handler failed', error)
      }
    }
  }

  #terminateChild(child) {
    if (this.child !== child) return
    this.authenticated = false
    try { child.kill() } catch {}
  }

  #onChildGone(child, reason) {
    if (this.child !== child) return
    this.child = null
    this.authenticated = false
    if (this.stopping) return
    if (!this.enabled) {
      this.#setStatus('disabled')
      return
    }
    const now = Date.now()
    this.restartTimes = this.restartTimes.filter((time) => now - time < 60_000)
    if (this.restartTimes.length >= RESTART_BACKOFF_MS.length) {
      const suffix = this.stderrTail.trim().length > 0 ? ` ${this.stderrTail.trim().slice(-180)}` : ''
      this.#setStatus('error', `划词助手多次异常退出，已停止自动重启。${reason}${suffix}`)
      return
    }
    const delay = RESTART_BACKOFF_MS[this.restartTimes.length]
    this.restartTimes.push(now)
    this.#setStatus('starting', '划词助手正在重新启动…')
    this.timer = setTimeout(() => {
      this.timer = null
      this.#spawn()
    }, delay)
    this.timer.unref?.()
  }

  /** @param {object} message NDJSON message for the authenticated helper. */
  send(message) {
    if (message?.type === 'settings' && Number.isInteger(message.maxChars)) this.currentMaxChars = message.maxChars
    const stdin = this.child?.stdin
    if (!this.authenticated || !stdin || stdin.destroyed || !stdin.writable) return false
    try {
      stdin.write(JSON.stringify(message) + '\n')
      return true
    } catch {
      return false
    }
  }

  /** @param {boolean} enabled apply the settings master switch immediately. */
  configure(enabled) {
    if (this.stopping) return
    if (enabled === this.enabled) return
    this.enabled = enabled
    if (!enabled) {
      if (this.timer) clearTimeout(this.timer)
      this.timer = null
      this.authenticated = false
      if (this.child) this.#terminateChild(this.child)
      this.#setStatus('disabled')
    } else {
      this.restartTimes = []
      this.lastError = ''
      if (!this.started) this.start()
      else this.#spawn()
    }
  }

  async stop() {
    if (this.stopping) return
    this.stopping = true
    this.enabled = false
    if (this.timer) clearTimeout(this.timer)
    this.timer = null
    this.authenticated = false
    const child = this.child
    if (child) {
      await new Promise((resolve) => {
        let done = false
        const finish = () => {
          if (done) return
          done = true
          resolve()
        }
        child.once('exit', finish)
        const timer = setTimeout(finish, 1500)
        timer.unref?.()
        try { child.kill() } catch { finish() }
      })
    }
    this.#setStatus('stopped')
  }
}
