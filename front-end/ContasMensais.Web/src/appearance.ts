export type Appearance = 'system' | 'light' | 'dark'

const storageKey = 'contas-mensais-aparencia'
const systemQuery = '(prefers-color-scheme: dark)'

export function readAppearance(): Appearance {
  try {
    const value = localStorage.getItem(storageKey)
    if (value === 'light' || value === 'dark') return value
  } catch {
    // The preference can still be changed for this session.
  }
  return 'system'
}

let preference: Appearance = 'system'

function updateAppearance(systemDark: boolean) {
  const dark = preference === 'dark' || (preference === 'system' && systemDark)
  document.documentElement.dataset.theme = dark ? 'dark' : 'light'
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', dark ? '#111a22' : '#08785f')
}

export function initializeAppearance() {
  preference = readAppearance()
  const media = window.matchMedia(systemQuery)
  updateAppearance(media.matches)
  media.addEventListener('change', (event) => updateAppearance(event.matches))
}

export function currentAppearance() {
  return preference
}

export function setAppearance(value: Appearance) {
  preference = value
  updateAppearance(window.matchMedia(systemQuery).matches)
  try {
    localStorage.setItem(storageKey, value)
  } catch {
    // The current tab already reflects the selection.
  }
}
