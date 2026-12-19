// Node stand-in for the native helper, used only by bridge tests.
const token = process.env.DSH_SELECTION_TRANSLATE_TOKEN
if (!token) process.exit(2)
const wrong = process.env.FIXTURE_WRONG_TOKEN === '1'
let buffer = ''
process.stdout.write(JSON.stringify({ type: 'hello', protocol: 1, token: wrong ? 'wrong' : token }) + '\n')
if (wrong) setTimeout(() => process.exit(3), 20)
process.stdin.setEncoding('utf8')
process.stdout.setEncoding('utf8')
process.stdin.on('data', (chunk) => {
  if (wrong) return
  buffer += chunk
  let newline
  while ((newline = buffer.indexOf('\n')) >= 0) {
    const line = buffer.slice(0, newline).trim()
    buffer = buffer.slice(newline + 1)
    if (!line) continue
    process.stdout.write(JSON.stringify({ type: 'echo', message: JSON.parse(line) }) + '\n')
  }
})
process.stdin.on('end', () => process.exit(0))
