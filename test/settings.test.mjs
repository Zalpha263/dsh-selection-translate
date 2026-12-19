import test from 'node:test'
import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import { SettingsStore, defaultSettings, normalizeSettings, settingsFile } from '../lib/settings.js'

test('settingsFile uses the DSH_HOME storages convention', () => {
  assert.equal(settingsFile({ DSH_HOME: 'C:\\dsh-home' }), path.join('C:\\dsh-home', 'storages', 'dsh-selection-translate', 'settings.json'))
})

test('normalizeSettings repairs persisted garbage and preserves omitted fields', () => {
  assert.deepEqual(normalizeSettings({ enabled: 'yes', maxChars: 1, modelOverride: { provider: 2 } }), defaultSettings())
  assert.deepEqual(normalizeSettings({ enabled: false, modelOverride: { provider: 'p', model: 'm' } }), {
    enabled: false,
    maxChars: 6000,
    modelOverride: { provider: 'p', model: 'm' }
  })
})

test('SettingsStore persists updates atomically and reloads them', async () => {
  const dir = await fs.mkdtemp(path.join(os.tmpdir(), 'dsh-selection-settings-'))
  try {
    const file = path.join(dir, 'nested', 'settings.json')
    const store = new SettingsStore(file)
    assert.deepEqual(await store.load(), defaultSettings())
    await store.update({ modelOverride: { provider: 'deepseek', model: 'chat' }, maxChars: 8000 })
    await store.update({ enabled: false })
    assert.deepEqual(store.get(), {
      enabled: false,
      maxChars: 8000,
      modelOverride: { provider: 'deepseek', model: 'chat' }
    })
    const again = new SettingsStore(file)
    assert.deepEqual(await again.load(), store.get())
    await fs.writeFile(file, '{broken', 'utf8')
    assert.deepEqual(await again.load(), defaultSettings())
  } finally {
    await fs.rm(dir, { recursive: true, force: true })
  }
})
