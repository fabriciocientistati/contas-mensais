export type PixDetails = { merchant: string; message?: string; amountCents?: number; code: string }

function fields(bytes: Uint8Array) {
  const result = new Map<string, Uint8Array>()
  const decoder = new TextDecoder('ascii')
  let offset = 0
  while (offset < bytes.length) {
    const header = decoder.decode(bytes.subarray(offset, offset + 4))
    if (!/^\d{4}$/.test(header)) return undefined
    const tag = header.slice(0, 2)
    const start = offset + 4
    offset = start + Number(header.slice(2))
    if (offset > bytes.length || result.has(tag) || offset === start) return undefined
    result.set(tag, bytes.subarray(start, offset))
  }
  return result
}

export function parsePix(payload: string): PixDetails | undefined {
  const code = payload.trim()
  const check = /6304([0-9a-f]{4})$/i.exec(code)
  if (!check || code.length > 1024 || /\p{Cc}/u.test(code)) return undefined
  const bytes = new TextEncoder().encode(code)
  let crc = 0xffff
  for (const byte of bytes.subarray(0, bytes.length - 4)) {
    crc ^= byte << 8
    for (let bit = 0; bit < 8; bit++) crc = ((crc << 1) ^ (crc & 0x8000 ? 0x1021 : 0)) & 0xffff
  }
  if (crc !== parseInt(check[1], 16)) return undefined

  const root = fields(bytes)
  const decoder = new TextDecoder()
  if (
    !root ||
    [...root.keys()].pop() !== '63' ||
    decoder.decode(root.get('00')) !== '01' ||
    decoder.decode(root.get('53')) !== '986' ||
    decoder.decode(root.get('58')) !== 'BR'
  )
    return undefined
  const account = [...root]
    .filter(([tag]) => Number(tag) >= 26 && Number(tag) <= 51)
    .map(([, value]) => fields(value))
    .find(
      (entry) =>
        decoder.decode(entry?.get('00')).toLowerCase() === 'br.gov.bcb.pix' &&
        (entry?.has('01') || entry?.has('25')),
    )
  const merchant = decoder.decode(root.get('59')).trim()
  if (!account || !merchant) return undefined
  const message =
    account.has('01') && !account.has('25')
      ? decoder.decode(account.get('02')).replace(/\s+/g, ' ').trim().slice(0, 120)
      : ''
  const details: PixDetails = { merchant, code, ...(message ? { message } : {}) }
  const amount = decoder.decode(root.get('54'))
  if (!amount) return details
  if (!/^\d+(?:\.\d{1,2})?$/.test(amount)) return undefined
  const [whole, fraction = ''] = amount.split('.')
  const amountCents = Number(whole) * 100 + Number(fraction.padEnd(2, '0'))
  return amountCents > 0 && amountCents <= 9_999_999_999 ? { ...details, amountCents } : details
}
