import test from 'node:test'
import assert from 'node:assert/strict'
import { TranslationManager } from '../lib/manager.js'
import { PRESET_ID } from '../lib/prompt.js'
import { defaultSettings } from '../lib/settings.js'

class AsyncQueue {
  constructor() {
    this.items = []
    this.waiters = []
    this.closed = false
  }
  push(value) {
    if (this.closed) return
    const waiter = this.waiters.shift()
    if (waiter) waiter.resolve({ value, done: false })
    else this.items.push(value)
  }
  close() {
    this.closed = true
    for (const waiter of this.waiters.splice(0)) waiter.resolve({ value: undefined, done: true })
  }
  next() {
    if (this.items.length > 0) return Promise.resolve({ value: this.items.shift(), done: false })
    if (this.closed) return Promise.resolve({ value: undefined, done: true })
    return new Promise((resolve) => this.waiters.push({ resolve }))
  }
}

function completedFrames(text, { streamed = [text], extra = [] } = {}) {
  const frames = []
  for (const chunk of streamed) frames.push({ type: 'assistant-stream', frame: { type: 'chunk', chunk: { type: 'text-delta', index: 0, text: chunk } } })
  frames.push({
    type: 'event',
    event: {
      type: 'assistant/message',
      data: { turn: 1, step: 1, message: { role: 'assistant', content: [...extra, { type: 'text', text }] }, stream: [] }
    }
  })
  frames.push({ type: 'event', event: { type: 'turn/end', data: { turn: 1, reason: { kind: 'completed' } } } })
  return frames
}

class FakeSessions {
  constructor() {
    this.created = []
    this.prompts = []
    this.cancels = []
    this.renames = []
    this.follows = []
    this.modelSelections = []
    this.toolRestrictions = []
    this.toolGuards = []
    this.toolsReleased = 0
    this.onPrompt = null
    this.onFollow = null
    this.createError = null
    this.counter = 0
    this.missing = new Set()
  }
  async create(request) {
    if (this.createError) throw this.createError
    this.counter += 1
    this.created.push(request)
    return { sessionId: `session-${this.counter}`, agentPreset: request.agentPreset }
  }
  async rename(request) {
    this.renames.push(request)
    return { title: request.title, seq: 1 }
  }
  async resolveAgent(sessionId) {
    if (this.missing.has(sessionId)) {
      return { error: { code: 'session/not-found', message: `session "${sessionId}" not found` } }
    }
    return {
      agent: {
        model: { select: (selection) => this.modelSelections.push(selection) },
        ctx: {
          tools: {
            restrict: (filter) => {
              this.toolRestrictions.push(filter)
              return () => { this.toolsReleased += 1 }
            },
            guard: (guard) => {
              this.toolGuards.push(guard)
              return () => { this.toolsReleased += 1 }
            }
          }
        }
      }
    }
  }
  async prompt(request) {
    this.prompts.push(request)
    const follower = this.follows.at(-1)
    assert.ok(follower, 'follow must be opened before prompt')
    const push = follower.queue.push.bind(follower.queue)
    const turn = this.prompts.length
    // DSH persists turn/start then our prompt's user/message; source.rpcId is
    // the requestId passed to prompt and is what the manager uses to own a turn.
    push({ type: 'event', event: { type: 'turn/start', data: { turn } } })
    push({ type: 'event', event: { type: 'user/message', data: { role: 'user', source: { kind: 'user', rpcId: request.requestId }, content: request.content } } })
    this.onPrompt?.(push, request, turn)
  }
  cancel(request) {
    this.cancels.push(request)
    return { accepted: true }
  }
  follow(request, signal) {
    const queue = new AsyncQueue()
    const follower = { request, queue }
    this.follows.push(follower)
    this.onFollow?.(follower)
    const onAbort = () => queue.close()
    signal.addEventListener('abort', onAbort, { once: true })
    return (async function* () {
      yield { type: 'snapshot', cursor: 0, records: [], projections: {} }
      try {
        while (!signal.aborted) {
          const next = await queue.next()
          if (next.done) return
          yield next.value
        }
      } finally {
        signal.removeEventListener('abort', onAbort)
        queue.close()
      }
    })()
  }
}

function makeHarness(overrides = {}) {
  const controller = new FakeSessions()
  const sent = []
  let settings = { ...defaultSettings(), ...(overrides.settings ?? {}) }
  const llmCalls = []
  const translationSession = overrides.translationSession ?? { sessionId: null, creating: null }
  const deps = {
    sessionController: controller,
    workspaceRegistry: { resolveByPath: async () => ({ id: 'workspace-default' }) },
    workingDirectory: { defaultDirectory: 'D:\\Default' },
    llm: { resolveCallConfig: async (selection) => { llmCalls.push(selection); return selection } },
    getSettings: () => settings,
    send: (message) => { sent.push(message); return true },
    log: () => {},
    translationSession
  }
  const manager = new TranslationManager(deps)
  controller.onPrompt = overrides.onPrompt ?? ((push) => { for (const frame of completedFrames('你好，世界。')) push(frame) })
  return { manager, controller, sent, llmCalls, deps, translationSession, setSettings: (next) => { settings = { ...settings, ...next } } }
}

test('one click creates a default-workspace, tool-less preset session and streams only final text', async () => {
  const h = makeHarness({
    onPrompt: (push) => {
      push({ type: 'assistant-stream', frame: { type: 'chunk', chunk: { type: 'reasoning-delta', text: 'SECRET' } } })
      for (const frame of completedFrames('你好，世界。', { streamed: ['你好', '，世界。'], extra: [{ type: 'reasoning', text: 'SECRET' }] })) push(frame)
    }
  })
  await h.manager.handleMessage({ type: 'translate', id: 'request-0001', text: '  Hello, world.\r\n  ' })
  assert.deepEqual(h.controller.created, [{ workspaceId: 'workspace-default', agentPreset: PRESET_ID }])
  assert.equal(h.controller.renames[0].title, '翻译：Hello, world.')
  assert.equal(h.controller.prompts.length, 1)
  assert.equal(h.controller.prompts[0].mode, 'queue')
  assert.deepEqual(JSON.parse(h.controller.prompts[0].content[0].text.split('\n').at(-1)), { source: 'Hello, world.' })
  assert.deepEqual(h.sent, [
    { type: 'phase', id: 'request-0001', phase: 'preparing' },
    { type: 'phase', id: 'request-0001', phase: 'translating' },
    { type: 'delta', id: 'request-0001', text: '你好' },
    { type: 'delta', id: 'request-0001', text: '，世界。' },
    { type: 'done', id: 'request-0001', text: '你好，世界。' }
  ])
  assert.equal(JSON.stringify(h.sent).includes('SECRET'), false)
  assert.deepEqual(h.controller.toolRestrictions, [{ allow: [] }])
  assert.equal(h.controller.toolGuards.length, 1)
  assert.match(h.controller.toolGuards[0]({}), /只输出译文/)
  assert.equal(h.controller.toolsReleased, 2)
})

test('invalid input and disabled settings never create a session', async () => {
  const h = makeHarness()
  await h.manager.handleMessage({ type: 'translate', id: 'request-0002', text: '只有中文' })
  await h.manager.handleMessage({ type: 'translate', id: 'request-0003', text: 'a'.repeat(6001) })
  assert.equal(h.controller.created.length, 0)
  assert.equal(h.sent.at(-1).retryable, false)
  h.setSettings({ enabled: false })
  await h.manager.handleMessage({ type: 'translate', id: 'request-0004', text: 'hello' })
  assert.equal(h.controller.created.length, 0)
  assert.match(h.sent.at(-1).message, /停用/)
})

test('model override is Session-local and does not call the default-saving selectModel command', async () => {
  const h = makeHarness({ settings: { modelOverride: { provider: 'provider-a', model: 'model-b' } } })
  assert.equal('selectModel' in h.controller, false)
  await h.manager.handleMessage({ type: 'translate', id: 'request-0005', text: 'English text' })
  assert.deepEqual(h.llmCalls, [{ provider: 'provider-a', model: 'model-b' }])
  assert.deepEqual(h.controller.modelSelections, [{ provider: 'provider-a', model: 'model-b' }])
  assert.equal(h.sent.at(-1).type, 'done')
})

test('retry reuses the same session and an error turn stays retryable', async () => {
  let calls = 0
  const h = makeHarness({
    onPrompt: (push) => {
      calls += 1
      if (calls === 1) {
        push({ type: 'event', event: { type: 'turn/end', data: { turn: 1, reason: { kind: 'error', error: { message: 'upstream reset' } } } } })
      } else {
        for (const frame of completedFrames('重试成功')) push(frame)
      }
    }
  })
  await h.manager.handleMessage({ type: 'translate', id: 'request-0006', text: 'Retry me' })
  assert.equal(h.sent.at(-1).type, 'error')
  assert.equal(h.sent.at(-1).retryable, true)
  await h.manager.handleMessage({ type: 'retry', id: 'request-0006' })
  assert.equal(h.controller.created.length, 1)
  assert.equal(h.controller.prompts.length, 2)
  assert.match(h.controller.prompts[1].content[0].text, /重新翻译/)
  assert.equal(h.sent.at(-1).type, 'done')
  assert.equal(h.sent.at(-1).text, '重试成功')
  assert.equal(h.controller.toolRestrictions.length, 2)
  assert.equal(h.controller.toolsReleased, 4)
})

test('authoritative message replaces divergent preview only via done', async () => {
  const h = makeHarness({
    onPrompt: (push) => {
      push({ type: 'assistant-stream', frame: { type: 'chunk', chunk: { type: 'text-delta', index: 0, text: '临时预览' } } })
      for (const frame of completedFrames('最终译文', { streamed: [] })) push(frame)
    }
  })
  await h.manager.handleMessage({ type: 'translate', id: 'request-0007', text: 'Preview' })
  assert.deepEqual(h.sent.filter((m) => m.type === 'delta'), [{ type: 'delta', id: 'request-0007', text: '临时预览' }])
  assert.deepEqual(h.sent.at(-1), { type: 'done', id: 'request-0007', text: '最终译文' })
})

test('closing an in-flight popup cancels its DSH turn and discards the request', async () => {
  const h = makeHarness({ onPrompt: () => {} })
  const task = h.manager.handleMessage({ type: 'translate', id: 'request-0008', text: 'Cancel me' })
  await new Promise((resolve) => setTimeout(resolve, 15))
  await h.manager.cancelRequest('request-0008')
  await task
  assert.deepEqual(h.controller.cancels, [{ sessionId: 'session-1' }])
  assert.equal(h.manager.requests.size, 0)
  assert.equal(h.sent.some((m) => m.type === 'done'), false)
})

test('a new translation cancels the previous one and a missing preset aborts before prompt', async () => {
  const h = makeHarness({ onPrompt: () => {} })
  const first = h.manager.handleMessage({ type: 'translate', id: 'request-0009', text: 'First text' })
  await new Promise((resolve) => setTimeout(resolve, 15))
  const second = h.manager.handleMessage({ type: 'translate', id: 'request-000A', text: 'Second text' })
  await new Promise((resolve) => setTimeout(resolve, 15))
  assert.ok(h.controller.cancels.some((c) => c.sessionId === 'session-1'))
  await h.manager.cancelRequest('request-000A')
  await Promise.all([first, second])

  const broken = makeHarness()
  broken.controller.create = async (request) => {
    broken.controller.created.push(request)
    return { sessionId: 'session-broken', agentPreset: 'standard' }
  }
  await broken.manager.handleMessage({ type: 'translate', id: 'request-000B', text: 'No preset' })
  assert.equal(broken.controller.prompts.length, 0)
  assert.equal(broken.sent.at(-1).type, 'error')
  assert.match(broken.sent.at(-1).message, /预设/)
})

test('subsequent translations reuse one session for the lifetime of this DSH launch', async () => {
  const outputs = ['第一段译文', '第二段译文']
  let call = 0
  const h = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames(outputs[call++])) push(frame) } })
  await h.manager.handleMessage({ type: 'translate', id: 'request-1001', text: 'First English sentence.' })
  await h.manager.handleMessage({ type: 'translate', id: 'request-1002', text: 'Second English sentence.' })
  assert.equal(h.controller.created.length, 1)
  assert.deepEqual(h.controller.prompts.map((p) => p.sessionId), ['session-1', 'session-1'])
  assert.equal(h.controller.renames.length, 1)
  assert.equal(h.controller.cancels.length, 0, 'a completed request must not cancel its reused Session')
  assert.deepEqual(h.sent.filter((m) => m.type === 'done').map((m) => m.text), outputs)
  assert.equal(h.controller.toolRestrictions.length, 2)
})

test('re-enabling the plugin in the same DSH process still uses the same translation session', async () => {
  const h = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames('译文')) push(frame) } })
  await h.manager.handleMessage({ type: 'translate', id: 'request-1003', text: 'Before reload.' })
  await h.manager.cancelAll()
  const reloaded = new TranslationManager(h.deps)
  await reloaded.handleMessage({ type: 'translate', id: 'request-1004', text: 'After reload.' })
  assert.equal(h.controller.created.length, 1)
  assert.deepEqual(h.controller.prompts.map((p) => p.sessionId), ['session-1', 'session-1'])
})

test('a fresh process-level session state starts a new translation session after a full DSH restart', async () => {
  const before = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames('译文一')) push(frame) } })
  await before.manager.handleMessage({ type: 'translate', id: 'request-1005', text: 'Before restart.' })
  const after = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames('译文二')) push(frame) } })
  await after.manager.handleMessage({ type: 'translate', id: 'request-1006', text: 'After restart.' })
  assert.equal(before.controller.created.length, 1)
  assert.equal(after.controller.created.length, 1)
  assert.equal(after.controller.prompts[0].sessionId, 'session-1')
})

test('a cached translation session that was deleted is replaced and the replacement is remembered', async () => {
  let call = 0
  const h = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames(`译文${++call}`)) push(frame) } })
  await h.manager.handleMessage({ type: 'translate', id: 'request-1007', text: 'First.' })
  h.controller.missing.add('session-1')
  await h.manager.handleMessage({ type: 'translate', id: 'request-1008', text: 'Second after deletion.' })
  assert.equal(h.controller.created.length, 2)
  assert.equal(h.controller.prompts.at(-1).sessionId, 'session-2')
  assert.equal(h.translationSession.sessionId, 'session-2')
  assert.equal(h.controller.renames.length, 2)
})

test('events from an older turn are ignored while waiting for this prompt requestId', async () => {
  const h = makeHarness({ onPrompt: (push) => { for (const frame of completedFrames('本次译文')) push(frame) } })
  const originalPrompt = h.controller.prompt.bind(h.controller)
  h.controller.prompt = async (request) => {
    const queue = h.controller.follows.at(-1).queue
    queue.push({ type: 'assistant-stream', frame: { type: 'chunk', chunk: { type: 'text-delta', index: 0, text: '旧 turn 预览' } } })
    queue.push({ type: 'event', event: { type: 'assistant/message', data: { turn: 99, step: 1, message: { role: 'assistant', content: [{ type: 'text', text: '旧 turn 结果' }] } } } })
    queue.push({ type: 'event', event: { type: 'turn/end', data: { turn: 99, reason: { kind: 'completed' } } } })
    await originalPrompt(request)
  }
  await h.manager.handleMessage({ type: 'translate', id: 'request-1009', text: 'Only this prompt.' })
  assert.deepEqual(h.sent.filter((m) => m.type === 'delta').map((m) => m.text), ['本次译文'])
  assert.deepEqual(h.sent.at(-1), { type: 'done', id: 'request-1009', text: '本次译文' })
  assert.equal(JSON.stringify(h.sent).includes('旧 turn'), false)
})

