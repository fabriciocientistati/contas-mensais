import workerPath from 'tesseract.js/dist/worker.min.js?url'
import corePath from 'tesseract.js-core/tesseract-core-lstm.wasm.js?url'
import languagePath from '@tesseract.js-data/por/4.0.0_best_int/por.traineddata.gz?url'
import pdfWorker from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import { parsePix, type PixDetails } from './pix'
import { findBoleto, type BoletoDetails } from './boleto'
import { parseOurocard, type OurocardInvoice, type PdfLine } from './ourocard'
import { parsePicPayPdf, type PicPayPdfInvoice } from './picpay-pdf'

const supportedImages = new Set(['image/jpeg', 'image/png', 'image/webp'])
const maxPages = 10

type ReadDocumentResult = {
  text: string
  fingerprint: string
  pix: PixDetails | undefined
  boleto: BoletoDetails | undefined
  ourocard?: OurocardInvoice
  picpayPdf?: PicPayPdfInvoice
}

export class PdfPasswordError extends Error {
  readonly incorrect: boolean

  constructor(incorrect: boolean) {
    super(
      incorrect ? 'A senha está incorreta. Confira e tente novamente.' : 'Este PDF está protegido por senha.',
    )
    this.incorrect = incorrect
  }
}

async function fingerprintOf(bytes: ArrayBuffer) {
  const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))
  return Array.from(hash, (byte) => byte.toString(16).padStart(2, '0')).join('')
}

async function scanPix(canvas: HTMLCanvasElement) {
  const context = canvas.getContext('2d')
  if (!context) return undefined
  const { default: decode } = await import('jsqr')
  const scan = (x: number, y: number, width: number, height: number) => {
    const pixels = context.getImageData(x, y, width, height)
    const code = decode(pixels.data, width, height, { inversionAttempts: 'attemptBoth' })
    return code ? parsePix(code.data) : undefined
  }
  const { width, height } = canvas
  const full = scan(0, 0, width, height)
  if (full || Math.min(width, height) < 400) return full
  // Uma conta pode trazer também o QR da nota fiscal, que compete com o Pix na leitura da página.
  const tileWidth = Math.ceil(width * 0.6)
  const tileHeight = Math.ceil(height * 0.6)
  return (
    scan(0, height - tileHeight, tileWidth, tileHeight) ??
    scan(width - tileWidth, height - tileHeight, tileWidth, tileHeight) ??
    scan(0, 0, tileWidth, tileHeight) ??
    scan(width - tileWidth, 0, tileWidth, tileHeight)
  )
}

export async function readDocument(
  file: File,
  progress: (label: string) => void,
  signal: AbortSignal,
  password?: string,
): Promise<ReadDocumentResult> {
  const isPdf = file.type === 'application/pdf' || /\.pdf$/i.test(file.name)
  if (!file.size || file.size > 15 * 1024 * 1024 || (!isPdf && !supportedImages.has(file.type)))
    throw new Error('Escolha um PDF, JPEG, PNG ou WebP de até 15 MB.')

  const bytes = await file.arrayBuffer()
  const fingerprint = await fingerprintOf(bytes)
  const startOcr = async () => {
    progress('Preparando a leitura da imagem…')
    const { createWorker, OEM } = await import('tesseract.js')
    signal.throwIfAborted()
    return new Promise<Awaited<ReturnType<typeof createWorker>>>((resolve, reject) => {
      const failure = () =>
        reject(new Error('O leitor de imagens não iniciou. Tente outra foto ou tente novamente com conexão.'))
      const timeout = window.setTimeout(failure, 25000)
      void createWorker('por', OEM.LSTM_ONLY, {
        workerPath,
        corePath,
        langPath: new URL('.', new URL(languagePath, window.location.href)).href,
        workerBlobURL: false,
        cacheMethod: 'none',
        errorHandler: failure,
      }).then(
        (worker) => {
          window.clearTimeout(timeout)
          if (signal.aborted) {
            void worker.terminate()
            reject(signal.reason)
          } else resolve(worker)
        },
        () => {
          window.clearTimeout(timeout)
          failure()
        },
      )
    })
  }
  let ocr: Awaited<ReturnType<typeof startOcr>> | undefined
  async function recognize(canvas: HTMLCanvasElement, label: string, hasCode: boolean) {
    try {
      ocr ??= await startOcr()
      progress(label)
      return (await ocr.recognize(canvas)).data.text
    } catch (error) {
      if (!hasCode || signal.aborted) throw error
      return ''
    }
  }
  const scanBoleto = (canvas: HTMLCanvasElement) =>
    import('./barcode').then(({ readBoletoBars }) => readBoletoBars(canvas)).catch(() => undefined)
  try {
    if (!isPdf) {
      const image = await createImageBitmap(file)
      try {
        const scale = Math.min(1, 2600 / Math.max(image.width, image.height))
        const canvas = document.createElement('canvas')
        canvas.width = Math.max(1, Math.round(image.width * scale))
        canvas.height = Math.max(1, Math.round(image.height * scale))
        const context = canvas.getContext('2d', { alpha: false })
        if (!context) throw new Error('Seu navegador não conseguiu preparar a imagem.')
        context.fillStyle = '#fff'
        context.fillRect(0, 0, canvas.width, canvas.height)
        context.drawImage(image, 0, 0, canvas.width, canvas.height)
        progress('Procurando Pix e código de barras…')
        const [pix, bars] = await Promise.all([scanPix(canvas), scanBoleto(canvas)])
        signal.throwIfAborted()
        const text = await recognize(canvas, 'Lendo o texto da imagem…', !!(pix || bars))
        signal.throwIfAborted()
        return { text, fingerprint, pix, boleto: bars ?? findBoleto(text) }
      } finally {
        image.close()
      }
    }

    const { getDocument, GlobalWorkerOptions, PasswordException, PasswordResponses } = await import(
      'pdfjs-dist'
    )
    GlobalWorkerOptions.workerSrc = pdfWorker
    const task = getDocument({ data: bytes, password, useWasm: false, enableXfa: false })
    try {
      const pdf = await task.promise
      if (pdf.numPages > maxPages)
        throw new Error('Divida o PDF em arquivos de até 10 páginas e envie um por vez.')
      const pageLines: PdfLine[][] = []
      for (let index = 1; index <= pdf.numPages; index++) {
        signal.throwIfAborted()
        progress('Lendo página ' + index + ' de ' + pdf.numPages + '…')
        const page = await pdf.getPage(index)
        const content = await page.getTextContent()
        const lines: PdfLine[] = []
        for (const item of content.items) {
          if (!('str' in item) || !item.str.trim()) continue
          const [x, y] = item.transform.slice(4)
          let line = lines.find((candidate) => Math.abs(candidate.y - y) < 2)
          if (!line) {
            line = { y, parts: [] }
            lines.push(line)
          }
          line.parts.push({ x, text: item.str })
        }
        lines.sort((a, b) => b.y - a.y)
        for (const line of lines) line.parts.sort((a, b) => a.x - b.x)
        pageLines.push(lines)
        page.cleanup()
      }
      const textPages = pageLines.map((lines) =>
        lines.map((line) => line.parts.map((part) => part.text).join(' ')).join('\n'),
      )
      const ourocard = parseOurocard(pageLines)
      if (ourocard) {
        const identity = new TextEncoder().encode(JSON.stringify(['ourocard', ourocard.due, ourocard.rows]))
        return {
          text: '',
          fingerprint: await fingerprintOf(identity.buffer),
          pix: undefined,
          boleto: undefined,
          ourocard,
        }
      }
      const picpayPdf = parsePicPayPdf(pageLines)
      if (picpayPdf) {
        const identity = new TextEncoder().encode(
          JSON.stringify(['picpay-pdf', picpayPdf.due, picpayPdf.rows]),
        )
        return {
          text: '',
          fingerprint: await fingerprintOf(identity.buffer),
          pix: undefined,
          boleto: undefined,
          picpayPdf,
        }
      }
      const pages: string[] = []
      let pix: PixDetails | undefined
      let boleto: BoletoDetails | undefined
      for (const [index, text] of textPages.entries()) {
        signal.throwIfAborted()
        const hasText = /\p{L}/u.test(text) && /\d/.test(text) && text.trim().length >= 25
        pages.push(text)
        boleto ??= findBoleto(text)
        if (!hasText || !pix || !boleto) {
          const page = await pdf.getPage(index + 1)
          const base = page.getViewport({ scale: 1 })
          const viewport = page.getViewport({ scale: Math.min(3, 2400 / Math.max(base.width, base.height)) })
          const canvas = document.createElement('canvas')
          canvas.width = Math.ceil(viewport.width)
          canvas.height = Math.ceil(viewport.height)
          try {
            await page.render({ canvas, viewport }).promise
            signal.throwIfAborted()
            pix ??= await scanPix(canvas)
            boleto ??= await scanBoleto(canvas)
            if (!hasText) {
              const recognized = await recognize(
                canvas,
                'Reconhecendo o texto da página ' + (index + 1) + '…',
                !!(pix || boleto),
              )
              pages.push(recognized)
              boleto ??= findBoleto(recognized)
            }
          } catch (error) {
            if (!hasText || signal.aborted) throw error
          } finally {
            canvas.width = 0
            page.cleanup()
          }
        }
      }
      signal.throwIfAborted()
      return { text: pages.join('\n'), fingerprint, pix, boleto }
    } catch (error) {
      if (error instanceof PasswordException)
        throw new PdfPasswordError(error.code === PasswordResponses.INCORRECT_PASSWORD)
      throw error
    } finally {
      await task.destroy()
    }
  } finally {
    await ocr?.terminate()
  }
}
