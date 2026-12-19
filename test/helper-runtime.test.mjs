import test from 'node:test'
import assert from 'node:assert/strict'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { HELPER_FILES, helperCacheRoot, stageHelperExecutable } from '../lib/helper-runtime.js'

function fixture(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'dsh-selection-translate-helper-test-'))
  t.after(() => fs.rmSync(root, { recursive: true, force: true }))
  const source = path.join(root, 'workspace', 'win-x64')
  fs.mkdirSync(source, { recursive: true })
  for (const name of HELPER_FILES) fs.writeFileSync(path.join(source, name), `content:${name}`)
  fs.writeFileSync(path.join(source, 'helper.log'), 'do not copy this')
  fs.writeFileSync(path.join(source, 'other.txt'), 'do not copy this')
  return { root, source, exe: path.join(source, 'DSHSelectionHelper.exe'), cache: path.join(root, 'cache') }
}

test('stages all six helper files in the normal-integrity cache', async (t) => {
  const f = fixture(t)
  const staged = await stageHelperExecutable(f.exe, { cacheRoot: f.cache })
  assert.notEqual(path.resolve(staged), path.resolve(f.exe))
  assert.ok(staged.startsWith(f.cache + path.sep))
  for (const name of HELPER_FILES) {
    assert.equal(fs.readFileSync(path.join(path.dirname(staged), name), 'utf8'), `content:${name}`)
  }
  assert.equal(fs.existsSync(path.join(path.dirname(staged), 'helper.log')), false)
  assert.equal(fs.existsSync(path.join(path.dirname(staged), 'other.txt')), false)
  assert.equal(await stageHelperExecutable(f.exe, { cacheRoot: f.cache }), staged)
})

test('keeps a missing bundled helper path unchanged so the caller can report it', async () => {
  const missing = path.join(os.tmpdir(), 'no-such-dsh-selection-translate-helper.exe')
  assert.equal(await stageHelperExecutable(missing, { cacheRoot: os.tmpdir() }), missing)
})

test('derives the default cache from LOCALAPPDATA', () => {
  assert.equal(helperCacheRoot({ LOCALAPPDATA: 'C:\\Users\\example\\AppData\\Local' }), path.join('C:\\Users\\example\\AppData\\Local', 'dsh-selection-translate', 'helper'))
})
