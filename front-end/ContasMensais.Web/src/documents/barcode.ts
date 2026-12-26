import { prepareZXingModule, readBarcodes } from 'zxing-wasm/reader'
import readerWasm from 'zxing-wasm/reader/zxing_reader.wasm?url'
import { parseBoleto } from './boleto'

prepareZXingModule({
  overrides: {
    locateFile: (file, prefix) => (file.endsWith('.wasm') ? readerWasm : prefix + file),
  },
})

export async function readBoletoBars(canvas: HTMLCanvasElement) {
  const pixels = canvas.getContext('2d')?.getImageData(0, 0, canvas.width, canvas.height)
  if (!pixels) return undefined
  const results = await readBarcodes(pixels, { formats: ['ITF'], tryHarder: true, maxNumberOfSymbols: 8 })
  for (const result of results) {
    const boleto = result.text.length === 44 ? parseBoleto(result.text) : undefined
    if (boleto) return boleto
  }
}
