import { useRef, useState } from 'react'
import { errorMessage } from '../finance'
import { notify } from '../utils/notify'
import api from '../services/api'

export function useSubmission(afterSave: () => void) {
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const operation = useRef({ key: '', requestId: '' })
  const busy = useRef(false)

  async function save(path: string, body: object, message: string, method: 'post' | 'put' = 'post') {
    if (busy.current) return
    busy.current = true
    setPending(true)
    setError('')
    try {
      const key = JSON.stringify([path, body])
      // Se a resposta se perder, repetir os mesmos dados mantém o mesmo identificador.
      if (key !== operation.current.key) operation.current = { key, requestId: crypto.randomUUID() }
      await api[method](path, { ...body, requestId: operation.current.requestId })
      operation.current = { key: '', requestId: '' }
      afterSave()
      notify(message)
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setPending(false)
      busy.current = false
    }
  }
  return { save, pending, error, setError }
}
