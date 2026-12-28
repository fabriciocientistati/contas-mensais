import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '@fontsource-variable/inter'
import { registerSW } from 'virtual:pwa-register'
import './index.css'
import './App.css'
import './appearance.css'
import { initializeAppearance } from './appearance'
import App from './App'
import ErrorBoundary from './components/ErrorBoundary'

initializeAppearance()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary root>
      <App />
    </ErrorBoundary>
  </StrictMode>,
)
if (import.meta.env.VITE_DEMO !== 'true') {
  const update = registerSW({
    immediate: true,
    onNeedRefresh() {
      window.dispatchEvent(new CustomEvent('app:update', { detail: update }))
    },
  })
}
