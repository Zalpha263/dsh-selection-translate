// Reproducible Windows x64 helper build. Run by maintainers before publishing;
// end users receive bin/win-x64 in the package and never run this script.
//
// dotnet publish is directed to a fresh staging directory, never over the live
// bin/win-x64 directory: publishing in place can partially replace files and
// leave an incomplete helper if a running DSH instance has a DLL locked.
import { spawnSync } from 'node:child_process'
import fs from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

if (process.platform !== 'win32') {
  console.error('The helper is a Windows x64 WPF program; run this build on Windows.')
  process.exit(1)
}

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const helper = path.join(root, 'helper')
const binRoot = path.join(root, 'bin')
const staging = path.join(binRoot, '.staging')
const destination = path.join(binRoot, 'win-x64')
const previous = path.join(binRoot, '.previous')
const expected = [
  'DSHSelectionHelper.exe',
  'D3DCompiler_47_cor3.dll',
  'PenImc_cor3.dll',
  'PresentationNative_cor3.dll',
  'vcruntime140_cor3.dll',
  'wpfgfx_cor3.dll'
]

// Never touch bin/win-x64 while DSH has loaded the helper.
const running = spawnSync('tasklist', ['/FI', 'IMAGENAME eq DSHSelectionHelper.exe', '/NH'], {
  encoding: 'utf8',
  windowsHide: true
})
if ((running.stdout ?? '').toLowerCase().includes('dshselectionhelper.exe')) {
  console.error('DSHSelectionHelper.exe is running. Disable the plugin in DSH (or quit DSH) and rerun the build. bin/win-x64 was not changed.')
  process.exit(1)
}

await fs.mkdir(binRoot, { recursive: true })
await fs.rm(staging, { recursive: true, force: true })
await fs.rm(previous, { recursive: true, force: true })

const result = spawnSync('dotnet', [
  'publish',
  '-c', 'Release',
  '-r', 'win-x64',
  '--self-contained', 'true',
  '-p:PublishSingleFile=true',
  '-p:IncludeNativeLibrariesForSelfExtract=false',
  '-o', staging,
  '--nologo'
], { cwd: helper, stdio: 'inherit' })
if (result.error) {
  console.error(result.error.message)
  process.exit(1)
}
if (result.status !== 0) process.exit(result.status ?? 1)

const built = new Set(await fs.readdir(staging))
const missing = expected.filter((name) => !built.has(name))
if (missing.length > 0) {
  console.error(`Published helper is incomplete; missing: ${missing.join(', ')}. Existing bin/win-x64 was not changed.`)
  process.exit(1)
}

let movedOld = false
try {
  try {
    await fs.rename(destination, previous)
    movedOld = true
  } catch (error) {
    if (error?.code !== 'ENOENT') throw error
  }
  await fs.rename(staging, destination)
  if (movedOld) await fs.rm(previous, { recursive: true, force: true })
  console.log(`Published ${expected.length} helper files to ${destination}`)
} catch (error) {
  if (movedOld) {
    // Best-effort rollback to the previous complete helper.
    try { await fs.rename(previous, destination) } catch {}
  }
  console.error(`Could not replace bin/win-x64: ${error instanceof Error ? error.message : error}. Stop DSH or disable the plugin and retry.`)
  process.exit(1)
}
