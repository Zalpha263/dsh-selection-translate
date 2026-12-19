import crypto from 'node:crypto'
import {
  buildTranslationPrompt,
  extractAssistantText,
  PRESET_ID,
  titleForText,
  userFacingError,
  validateSource
} from './prompt.js'

// One translation Session per running DSH Host. This lives on the process's
// global object (not on disk), so plugin disable/enable and module re-evaluation
// keep using the same Session, while a full DSH restart gets a fresh one.
const TRANSLATION_SESSION_STATE = Symbol.for('dsh-selection-translate.translation-session')

function runtimeTranslationSession() {
  if (globalThis[TRANSLATION_SESSION_STATE] === undefined) {
    globalThis[TRANSLATION_SESSION_STATE] = { sessionId: null, creating: null }
  }
  return globalThis[TRANSLATION_SESSION_STATE]
}

/**
 * Turns authenticated helper requests into ordinary DSH sessions and streams
 * only final assistant text back over the local pipe.
 */
export class TranslationManager {
  constructor(deps) {
    this.deps = deps
    this.requests = new Map()
    this.translationSession = deps.translationSession ?? runtimeTranslationSession()
    this.log = deps.log ?? (() => {})
  }

  #send(message) {
    if (this.deps.send(message) === false) this.log('helper pipe is not connected')
  }

  #active(req, runId) {
    return req.running && req.runToken === runId && !req.cancelled
  }

  /**
   * Handle one message received from the authenticated helper.
   * @param {any} message parsed NDJSON message.
   * @returns {Promise<void> | void}
   */
  handleMessage(message) {
    if (!message || typeof message !== 'object' || typeof message.type !== 'string') return
    if (message.type === 'translate') return this.#translate(message)
    if (message.type === 'retry') return this.#retry(message)
    if (message.type === 'cancel') return this.cancelRequest(message.id)
  }

  async #translate(message) {
    const id = typeof message.id === 'string' ? message.id : ''
    if (!/^[A-Za-z0-9_-]{8,80}$/.test(id)) return
    if (!this.deps.getSettings().enabled) {
      this.#send({ type: 'error', id, message: '划词翻译已在 DSH 设置中停用。', retryable: false })
      return
    }
    // The UI shows one popup at a time. Cancel and forget any previous request
    // so closing/replacing a popup never leaves a background generation running.
    for (const oldId of [...this.requests.keys()]) await this.cancelRequest(oldId)
    const checked = validateSource(message.text, this.deps.getSettings().maxChars)
    if (!checked.ok) {
      this.#send({ type: 'error', id, message: checked.message, retryable: false })
      return
    }
    if (this.requests.has(id)) {
      this.#send({ type: 'error', id, message: '这次翻译请求已经在处理中。', retryable: false })
      return
    }
    const req = {
      id,
      source: checked.text,
      sessionId: null,
      running: false,
      cancelled: false,
      runToken: 0,
      abort: null,
      agent: null,
      releaseTools: null,
      shownText: '',
      streamText: '',
      finalText: '',
      promptRequestId: null
    }
    this.requests.set(id, req)
    await this.#run(req, 'initial')
  }

  async #retry(message) {
    const id = typeof message.id === 'string' ? message.id : ''
    const req = this.requests.get(id)
    if (!req || req.cancelled) {
      if (/^[A-Za-z0-9_-]{8,80}$/.test(id)) {
        this.#send({ type: 'error', id, message: '这次翻译已结束，请重新选中文字再翻译。', retryable: false })
      }
      return
    }
    if (!this.deps.getSettings().enabled) {
      this.#send({ type: 'error', id, message: '划词翻译已在 DSH 设置中停用。', retryable: false })
      return
    }
    if (req.running) {
      this.#send({ type: 'error', id, message: '翻译还在进行中，请稍候。', retryable: true })
      return
    }
    await this.#run(req, 'retry')
  }

  /**
   * Stop a popup's generation. A cancelled popup is forgotten; 1 retry/close
   * after completion starts from a clean record only after an explicit new request.
   * @param {string} id helper request id.
   */
  async cancelRequest(id) {
    const req = this.requests.get(id)
    if (!req) return
    const wasRunning = req.running
    req.cancelled = true
    req.runToken += 1
    req.running = false
    const abort = req.abort
    req.abort = null
    this.#releaseTools(req)
    if (abort) abort.abort()
    this.requests.delete(id)
    // A finished request is kept for retry, but it must not cancel a newer
    // translation (or a user turn) that now shares its long-lived Session.
    if (wasRunning) await this.#cancelSession(req)
  }

  /** Cancel every in-flight generation, e.g. when the helper disconnects. */
  async cancelAll() {
    for (const id of [...this.requests.keys()]) await this.cancelRequest(id)
  }

  async #cancelSession(req) {
    if (!req.sessionId) return
    try {
      await this.deps.sessionController.cancel({ sessionId: req.sessionId })
    } catch (error) {
      this.log('session cancel failed', error)
    }
  }

  async #ensureSession(req, runId) {
    const memo = this.translationSession
    if (memo.sessionId) {
      const cached = memo.sessionId
      const resolved = await this.deps.sessionController.resolveAgent(cached)
      if (resolved && !resolved.error && resolved.agent) {
        req.sessionId = cached
        return
      }
      if (resolved?.error?.code !== 'session/not-found') {
        const reason = resolved?.error?.message ?? '无法访问已有翻译会话'
        throw new Error(`准备翻译会话失败：${reason}`)
      }
      if (memo.sessionId === cached) memo.sessionId = null
      this.log('cached translation session is gone; creating a new one')
    }

    // Multiple translations can arrive while the first one is still preparing.
    // Share one create promise so they cannot turn into two fresh Sessions.
    if (!memo.creating) {
      memo.creating = this.#createSession(req, runId)
        .then((sessionId) => {
          memo.sessionId = sessionId
          return sessionId
        })
        .finally(() => { memo.creating = null })
    }
    req.sessionId = await memo.creating
  }

  async #createSession(req, runId) {
    let workspaceId
    try {
      const workspace = await this.deps.workspaceRegistry.resolveByPath(this.deps.workingDirectory.defaultDirectory)
      if (workspace && typeof workspace.id === 'string') workspaceId = workspace.id
    } catch (error) {
      this.log('default workspace unavailable; using an ungrouped session', error)
    }
    const created = await this.deps.sessionController.create({
      ...(workspaceId === undefined ? {} : { workspaceId }),
      agentPreset: PRESET_ID
    })
    if (!created || typeof created.sessionId !== 'string') throw new Error('DSH 没有返回新会话的编号。')
    if (created.agentPreset !== PRESET_ID) {
      throw new Error('无工具的划词翻译预设没有加载，已取消本次翻译。请重新启用插件或检查预设冲突。')
    }
    if (!this.#active(req, runId)) return created.sessionId
    try {
      await this.deps.sessionController.rename({ sessionId: created.sessionId, title: titleForText(req.source) })
    } catch (error) {
      // A cosmetic title must never block translation.
      this.log('session rename failed', error)
    }
    return created.sessionId
  }

  async #prepareAgent(req) {
    const resolved = await this.deps.sessionController.resolveAgent(req.sessionId)
    if (!resolved || resolved.error || !resolved.agent) {
      const reason = resolved?.error?.message ?? '无法访问新会话'
      throw new Error(`准备翻译会话失败：${reason}`)
    }
    const agent = resolved.agent
    // Presets do not necessarily hide tools mounted at the deployment root.
    // Pin an explicit empty allow-mask for the duration of the automatic
    // translation turn so selected text can never invoke a tool.
    const tools = agent.ctx?.tools ?? agent.ctx?.get?.('tools')
    if (!tools || typeof tools.restrict !== 'function' || typeof tools.guard !== 'function') {
      throw new Error('无法为划词翻译会话关闭工具权限，已取消本次翻译。')
    }
    const releaseRestriction = tools.restrict({ allow: [] })
    // Some providers register an agent-local tool (for example cua_run_code)
    // directly on agent.ctx, which an inherited allow-mask cannot hide. A
    // monotonic guard also covers those own registrations and denies every
    // attempted call for the duration of the automatic translation turn.
    const releaseGuard = tools.guard(() => '划词翻译会话只输出译文，不能调用工具。')
    req.releaseTools = () => {
      if (typeof releaseGuard === 'function') releaseGuard()
      if (typeof releaseRestriction === 'function') releaseRestriction()
    }
    req.agent = agent
    const override = this.deps.getSettings().modelOverride
    if (override) {
      const selection = { provider: override.provider, model: override.model }
      await this.deps.llm.resolveCallConfig(selection)
      // Use the Agent-owned Session-local selector directly. The public
      // selectModel Remote command also saves the global DSH default model;
      // a plugin override must affect only these translation sessions.
      agent.model.select(selection)
    }
  }

  #releaseTools(req) {
    const release = req.releaseTools
    req.releaseTools = null
    req.agent = null
    if (release) {
      try { release() } catch (error) { this.log('tool restriction release failed', error) }
    }
  }

  async #run(req, mode) {
    const runId = ++req.runToken
    req.running = true
    req.cancelled = false
    req.shownText = ''
    req.streamText = ''
    req.finalText = ''
    req.promptRequestId = null
    this.#send({ type: 'phase', id: req.id, phase: 'preparing' })
    try {
      if (!req.sessionId) await this.#ensureSession(req, runId)
      if (!this.#active(req, runId)) return
      await this.#prepareAgent(req)
      if (!this.#active(req, runId)) {
        this.#releaseTools(req)
        return
      }
      const abort = new AbortController()
      req.abort = abort
      let readyResolve
      let readyReject
      let readySettled = false
      const ready = new Promise((resolve, reject) => {
        readyResolve = resolve
        readyReject = reject
      })
      const iterable = this.deps.sessionController.follow({
        address: { kind: 'session', sessionId: req.sessionId },
        assistantStream: true
      }, abort.signal)
      const consumer = this.#consume(req, runId, iterable, abort, () => {
        if (readySettled) return
        readySettled = true
        readyResolve()
      }).catch((error) => {
        if (!readySettled) {
          readySettled = true
          readyReject(error)
          return
        }
        this.#fail(req, runId, error, true)
      })
      await ready
      if (!this.#active(req, runId)) {
        abort.abort()
        await consumer
        return
      }
      this.#send({ type: 'phase', id: req.id, phase: 'translating' })
      const requestId = `selection-translate-${crypto.randomUUID()}`
      req.promptRequestId = requestId
      await this.deps.sessionController.prompt({
        requestId,
        sessionId: req.sessionId,
        mode: 'queue',
        content: [{ type: 'text', text: buildTranslationPrompt(req.source, { retry: mode === 'retry' }) }]
      }, abort.signal)
      if (!this.#active(req, runId)) {
        abort.abort()
        await consumer
        return
      }
      await consumer
    } catch (error) {
      if (req.cancelled || runId !== req.runToken) return
      this.#fail(req, runId, error, true)
    }
  }

  async #consume(req, runId, iterable, abort, onReady) {
    let ready = false
    let promptSeen = false
    for await (const frame of iterable) {
      if (!this.#active(req, runId) || abort.signal.aborted) return
      if (frame?.type === 'snapshot') {
        req.streamText = ''
        req.shownText = ''
        req.finalText = ''
        if (!ready) {
          ready = true
          onReady()
        }
        continue
      }
      if (!ready) continue
      if (frame?.type === 'assistant-stream') {
        // A reused Session can still be running the user's earlier turn. Its
        // live text is not this translation; only start consuming after our
        // own prompt's rpcId has appeared in a durable user/message event.
        if (!promptSeen) continue
        const live = frame.frame
        if (live?.type === 'start') {
          req.streamText = ''
          continue
        }
        if (live?.type === 'chunk' && live.chunk?.type === 'text-delta' && typeof live.chunk.text === 'string') {
          req.streamText += live.chunk.text
          this.#emitPreview(req, runId, req.streamText, false)
        }
        continue
      }
      if (frame?.type !== 'event') continue
      const event = frame.event
      if (event?.type === 'user/message') {
        if (!promptSeen && req.promptRequestId && event.data?.source?.rpcId === req.promptRequestId) {
          promptSeen = true
          req.streamText = ''
          req.shownText = ''
          req.finalText = ''
        }
        continue
      }
      if (!promptSeen) continue
      if (event?.type === 'assistant/message') {
        const full = extractAssistantText(event.data?.message)
        if (full.length > 0) {
          req.finalText = full
          this.#emitPreview(req, runId, full, true)
        }
        continue
      }
      if (event?.type !== 'turn/end') continue
      const reason = event.data?.reason
      if (reason?.kind === 'completed') {
        const text = req.finalText || req.streamText
        if (!text.trim()) this.#fail(req, runId, new Error('模型没有返回译文。'), true)
        else this.#finish(req, runId, text)
        return
      }
      if (req.cancelled) return
      if (reason?.kind === 'max-tokens') {
        this.#fail(req, runId, new Error('译文达到模型输出长度上限，内容可能不完整。'), true)
      } else if (reason?.kind === 'error') {
        this.#fail(req, runId, reason.error ?? new Error('模型调用失败。'), true)
      } else if (reason?.kind === 'aborted') {
        this.#fail(req, runId, new Error('翻译已中止。'), true)
      } else if (reason?.kind === 'blocked') {
        this.#fail(req, runId, new Error('模型未执行这次翻译。'), true)
      } else {
        this.#fail(req, runId, new Error(`翻译没有正常完成（${reason?.kind ?? 'unknown'}）。`), true)
      }
      return
    }
    if (!this.#active(req, runId) || abort.signal.aborted) return
    if (req.finalText.trim()) this.#finish(req, runId, req.finalText)
    else this.#fail(req, runId, new Error('翻译连接提前结束，请重试。'), true)
  }

  #emitPreview(req, runId, text, authoritative) {
    if (!this.#active(req, runId)) return
    if (text.startsWith(req.shownText)) {
      const suffix = text.slice(req.shownText.length)
      if (suffix.length > 0) {
        req.shownText = text
        this.#send({ type: 'delta', id: req.id, text: suffix })
      }
    } else if (authoritative) {
      // A provider correction can differ from streamed preview. done carries
      // the complete authoritative answer, which replaces the preview in the popup.
      req.shownText = text
    }
  }

  #finish(req, runId, text) {
    if (!this.#active(req, runId)) return
    req.running = false
    req.abort = null
    req.finalText = text
    this.#releaseTools(req)
    this.#send({ type: 'done', id: req.id, text })
  }

  #fail(req, runId, error, retryable) {
    if (!this.#active(req, runId)) return
    req.running = false
    const abort = req.abort
    req.abort = null
    this.#releaseTools(req)
    if (abort) abort.abort()
    const friendly = userFacingError(error)
    this.log('translation request failed', error)
    this.#send({ type: 'error', id: req.id, message: friendly.message, retryable: retryable && friendly.retryable })
  }
}
