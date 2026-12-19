import test from 'node:test'
import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import vm from 'node:vm'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const source = fs.readFileSync(path.join(root, 'lib', 'client.js'), 'utf8')

test('Client module uses the loader format and registers the settings section', async () => {
  let definition
  const elements = {
    head: { appendChild(node) { this.child = node } },
    createElement(tag) { return { tag, attributes: {}, textContent: '', removed: false, setAttribute(name, value) { this.attributes[name] = value }, remove() { this.removed = true } } }
  }
  const context = {
    window: { __ModuleLoader__: { load(module) { definition = module } } },
    document: elements,
    console,
    setTimeout,
    clearTimeout,
    Promise,
    Object,
    Array,
    String,
    JSON
  }
  vm.runInNewContext(source, context, { filename: 'lib/client.js' })
  assert.equal(definition.id, 'dsh-selection-translate')
  const React = {
    createElement: (type, props, ...children) => ({ type, props, children }),
    useState: (initial) => [typeof initial === 'function' ? initial() : initial, () => {}],
    useEffect: () => {},
    useRef: (value) => ({ current: value }),
    useCallback: (fn) => fn
  }
  const exports = definition.factory((name) => {
    assert.equal(name, 'react')
    return React
  })
  assert.equal(typeof exports.apply, 'function')
  assert.deepEqual(Array.from(exports.inject), ['slots', 'remote', 'locale'])

  const registrations = []
  let mounted
  const disposers = []
  const ctx = {
    effect(fn) { const dispose = fn(); if (typeof dispose === 'function') disposers.push(dispose) },
    get(name) {
      if (name === 'slots') return {
        inject(owner, callback) { const dispose = callback(); return dispose },
        register(options, render) { registrations.push({ options, render }); return () => {} }
      }
      return undefined
    },
    locale: { register: () => () => {}, bind: () => (key) => key },
    remote: { $mount: async (contribution) => { mounted = contribution; return async () => {} } }
  }
  await exports.apply(ctx)
  assert.ok(mounted && mounted.descriptors.length === 2)
  assert.deepEqual(Array.from(mounted.descriptors, (d) => d.method), ['state', 'update'])
  assert.equal(mounted.descriptors[1].parameters[0].name, 'settings')
  assert.equal(registrations.length, 1)
  assert.equal(registrations[0].options.name, 'settings.section')
  assert.equal(registrations[0].options.id, 'local-selection-translate')
  const rendered = registrations[0].render({ close() {} })
  assert.equal(rendered.type.name, 'SettingsSection')
  for (const dispose of disposers.reverse()) await dispose()
})

test('Client source uses host theme tokens and no forbidden Harness UI package imports', () => {
  assert.ok(source.includes('var(--dsw-alias-'))
  assert.equal(source.includes('dsh-client-ui-primitives'), false)
  assert.equal(source.includes('document.body'), false)
  assert.match(source, /settings\.section/)
  assert.match(source, /role:\s*"switch"/)
})
