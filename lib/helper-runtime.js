import crypto from 'node:crypto'
import fs from 'node:fs'
import fsp from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'

// This is the helper's publish layout. Keep the list closed so a log file from
// a running dev helper is never copied into the launch cache.
export const HELPER_FILES = [
  'DSHSelectionHelper.exe',
  'D3DCompiler_47_cor3.dll',
  'PenImc_cor3.dll',
  'PresentationNative_cor3.dll',
  'vcruntime140_cor3.dll',
  'wpfgfx_cor3.dll'
]

export function helperCacheRoot(env = process.env) {
  const base = env.LOCALAPPDATA && env.LOCALAPPDATA.length > 0
    ? env.LOCALAPPDATA
    : path.join(os.homedir(), 'AppData', 'Local')
  return path.join(base, 'dsh-selection-translate', 'helper')
}

function sha256File(file) {
  return new Promise((resolve, reject) => {
    const hash = crypto.createHash('sha256')
    const input = fs.createReadStream(file)
    input.on('error', reject)
    input.on('data', (chunk) => hash.update(chunk))
    input.on('end', () => resolve(hash.digest('hex')))
  })
}

function hasHelperFiles(dir) {
  return HELPER_FILES.every((name) => {
    try {
      const stat = fs.statSync(path.join(dir, name))
      return stat.isFile() && stat.size > 0
    } catch {
      return false
    }
  })
}

/**
 * DSH's workspace-write sandbox labels the workspace Low. Windows gives a
 * process launched directly from such a directory a Low-integrity token, and
 * UIPI then makes global input observation of an Edge/Word window return zero.
 * Stage the packaged helper in the user's normal-integrity LocalAppData cache
 * and launch that copy instead. The source directory remains untouched.
 *
 * @param {string} sourceExe absolute path to bin/win-x64/DSHSelectionHelper.exe.
 * @param {{env?: NodeJS.ProcessEnv, cacheRoot?: string}} [options]
 * @returns {Promise<string>} the executable path that the bridge should spawn.
 */
export async function stageHelperExecutable(sourceExe, options = {}) {
  if (!fs.existsSync(sourceExe)) return sourceExe
  const sourceDir = path.dirname(sourceExe)
  const cacheRoot = options.cacheRoot ?? helperCacheRoot(options.env)
  const digest = await sha256File(sourceExe)
  const finalDir = path.join(cacheRoot, digest)
  const finalExe = path.join(finalDir, path.basename(sourceExe))
  if (hasHelperFiles(finalDir)) return finalExe

  await fsp.mkdir(cacheRoot, { recursive: true })
  const tempDir = `${finalDir}.${process.pid}.${Date.now()}.tmp`
  try {
    await fsp.mkdir(tempDir, { recursive: true })
    for (const name of HELPER_FILES) {
      await fsp.copyFile(path.join(sourceDir, name), path.join(tempDir, name))
    }
    try {
      await fsp.rename(tempDir, finalDir)
    } catch (error) {
      // Another host instance may have staged the same content first.
      if (!hasHelperFiles(finalDir)) throw error
      await fsp.rm(tempDir, { recursive: true, force: true })
    }
  } catch (error) {
    await fsp.rm(tempDir, { recursive: true, force: true }).catch(() => {})
    throw error
  }
  return finalExe
}
