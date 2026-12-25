export function notify(text: string, kind: 'success' | 'error' = 'success') {
  window.dispatchEvent(new CustomEvent('toast', { detail: { text, kind } }))
}
