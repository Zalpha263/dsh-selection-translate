import test from 'node:test'
import assert from 'node:assert/strict'
import { fileURLToPath } from 'node:url'
import { HelperBridge } from '../lib/bridge.js'

const fixture = fileURLToPath(new URL('./fixtures/helper-fixture.mjs', import.meta.url))

function waitFor(predicate, timeoutMs = 4000) {
  return new Promise((resolve, reject) => {
    const started = Date.now()
    const tick = () => {
      if (predicate()) return resolve()
      if (Date.now() - started > timeoutMs) return reject(new Error('timed out waiting for bridge condition'))
      setTimeout(tick, 15)
    }
    tick()
  })
}

test('HelperBridge authenticates its private child channel, exchanges NDJSON and exits cleanly', async () => {
  const messages = []
  const statuses = []
  const bridge = new HelperBridge({
    exePath: process.execPath,
    spawnArgs: [fixture],
    env: process.env,
    enabled: true,
    onMessage: (message) => messages.push(message),
    onStatus: (state) => statuses.push(state)
  })
  try {
    bridge.start()
    await waitFor(() => bridge.getState().status === 'running')
    await waitFor(() => messages.some((m) => m.type === 'echo' && m.message.type === 'settings'))
    const settings = messages.find((m) => m.type === 'echo' && m.message.type === 'settings')
    assert.deepEqual(settings.message, { type: 'settings', enabled: true, maxChars: 6000 })
    assert.equal(bridge.send({ type: 'phase', id: 'abc', phase: 'translating' }), true)
    await waitFor(() => messages.some((m) => m.type === 'echo' && m.message.type === 'phase'))
    assert.equal(JSON.stringify(messages).includes(bridge.token), false, 'the token never comes back from the helper')
  } finally {
    await bridge.stop()
  }
  assert.equal(bridge.getState().status, 'stopped')
  assert.ok(statuses.some((s) => s.status === 'running'))
  assert.equal(bridge.send({ type: 'done', id: 'abc' }), false)
})

test('HelperBridge rejects a child presenting the wrong token', async () => {
  const messages = []
  const statuses = []
  const bridge = new HelperBridge({
    exePath: process.execPath,
    spawnArgs: [fixture],
    env: process.env,
    extraEnv: { FIXTURE_WRONG_TOKEN: '1' },
    enabled: true,
    onMessage: (message) => messages.push(message),
    onStatus: (state) => statuses.push(state)
  })
  try {
    bridge.start()
    await new Promise((resolve) => setTimeout(resolve, 1500))
    assert.notEqual(bridge.getState().status, 'running')
    assert.equal(messages.length, 0)
    assert.equal(bridge.send({ type: 'done', id: 'abc' }), false)
  } finally {
    await bridge.stop()
  }
})

test('HelperBridge disabling stops the helper and enabling starts a fresh one', async () => {
  const messages = []
  const bridge = new HelperBridge({
    exePath: process.execPath,
    spawnArgs: [fixture],
    env: process.env,
    enabled: true,
    onMessage: (message) => messages.push(message)
  })
  try {
    bridge.start()
    await waitFor(() => bridge.getState().status === 'running')
    bridge.configure(false)
    await waitFor(() => bridge.getState().status === 'disabled')
    bridge.configure(true)
    await waitFor(() => bridge.getState().status === 'running')
    bridge.send({ type: 'probe', id: 'after-enable' })
    await waitFor(() => messages.some((m) => m.message?.type === 'probe'))
  } finally {
    await bridge.stop()
  }
})
