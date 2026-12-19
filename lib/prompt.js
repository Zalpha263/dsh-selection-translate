export const PRESET_ID = 'selection-translate'
export const DEFAULT_MAX_CHARS = 6000
export const MIN_MAX_CHARS = 500
export const MAX_MAX_CHARS = 50000

/**
 * Normalize a captured selection without changing its paragraphs or wording.
 * @param {unknown} raw browser/helper supplied text.
 * @param {number} maxChars configured source limit.
 * @returns {{ok: true, text: string} | {ok: false, code: string, message: string}}
 */
export function validateSource(raw, maxChars = DEFAULT_MAX_CHARS) {
  if (typeof raw !== 'string') {
    return { ok: false, code: 'invalid', message: '没有读到可翻译的文字，请重新选择后再试。' }
  }
  // Strip C0 controls except tabs/newlines, and normalize line endings. Keep all printable text.
  const text = raw
    .replace(/\r\n?/g, '\n')
    .replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g, '')
    .trim()
  if (text.length === 0) {
    return { ok: false, code: 'empty', message: '没有读到可翻译的文字，请重新选择后再试。' }
  }
  if (text.length > maxChars) {
    return {
      ok: false,
      code: 'too-long',
      message: `选中内容有 ${text.length} 个字符，超过当前上限 ${maxChars}，未发送翻译。`
    }
  }
  if (!/[A-Za-z]/.test(text)) {
    return { ok: false, code: 'not-english', message: '第一版只支持英文翻译成中文，选中内容里没有英文。' }
  }
  return { ok: true, text }
}

/**
 * Build a user message whose source is JSON-encoded data, never unescaped prompt text.
 * @param {string} source already validated source text.
 * @param {{retry?: boolean}} options retry asks for a fresh, careful translation.
 * @returns {string} complete user prompt for the translator preset.
 */
export function buildTranslationPrompt(source, options = {}) {
  const lead = options.retry === true
    ? '请重新翻译下面 JSON 中 source 字段的英文，给出更准确、自然的简体中文。只输出完整译文。'
    : '请把下面 JSON 中 source 字段的英文翻译成准确、自然的简体中文。只输出译文。'
  return `${lead}\n${JSON.stringify({ source })}`
}

/**
 * Pull only final answer text out of an assistant message; reasoning blocks never pass through.
 * @param {unknown} message DSH assistant message.
 * @returns {string} joined text blocks.
 */
export function extractAssistantText(message) {
  const content = message && typeof message === 'object' ? message.content : undefined
  if (!Array.isArray(content)) return ''
  let text = ''
  for (const block of content) {
    if (block && block.type === 'text' && typeof block.text === 'string') text += block.text
  }
  return text
}

/**
 * A readable sidebar title, not a replacement for the original text in the session log.
 * @param {string} source validated English source.
 * @returns {string} DSH session title.
 */
export function titleForText(source) {
  const flat = source.replace(/\s+/g, ' ').trim()
  const chars = Array.from(flat)
  return `翻译：${chars.length > 32 ? chars.slice(0, 32).join('') + '…' : flat}`
}

/**
 * Turn arbitrary failures into a short message safe to send over the local pipe.
 * @param {unknown} error thrown by DSH, the model or the plugin.
 * @returns {{message: string, retryable: boolean}}
 */
export function userFacingError(error) {
  const message = error && typeof error === 'object' && 'message' in error
    ? String(error.message)
    : String(error ?? '')
  const code = error && typeof error === 'object' && 'code' in error ? String(error.code) : ''
  const combined = `${code} ${message}`.trim()
  const retryable = true
  if (/credential|unauthori[sz]ed|not logged|login|api[ _-]?key|balance|quota|insufficient|401|403|model[^\n]*(unavailable|not found|missing|not configured)|模型.*不可用|未登录|额度/i.test(combined)) {
    return {
      message: '模型当前不可用，请先在 DSH 中检查模型登录、密钥、额度或设置里的模型覆盖。',
      retryable
    }
  }
  if (/timeout|timed out|ETIMEDOUT|超时/i.test(combined)) {
    return { message: '翻译请求超时，请点击重试。', retryable }
  }
  const compact = message.replace(/\s+/g, ' ').trim()
  return {
    message: `翻译失败：${compact.length > 0 ? compact.slice(0, 220) : '暂时无法完成翻译'}`,
    retryable
  }
}
