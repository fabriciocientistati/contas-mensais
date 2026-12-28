import { useState } from 'react'
import { Monitor, Moon, Sun } from 'lucide-react'
import { currentAppearance, setAppearance, type Appearance } from '../appearance'

const choices = [
  { value: 'system', label: 'Do dispositivo', Icon: Monitor },
  { value: 'light', label: 'Claro', Icon: Sun },
  { value: 'dark', label: 'Escuro', Icon: Moon },
] as const

export default function AppearanceSettings() {
  const [selected, setSelected] = useState<Appearance>(currentAppearance)

  return (
    <section className="panel">
      <div className="panel-head">
        <h2>Aparência</h2>
      </div>
      <div className="panel-body">
        <fieldset className="theme-options">
          <legend>Tema do aplicativo</legend>
          <p className="muted">Sua escolha vale neste navegador, em todos os espaços.</p>
          <div className="theme-choices">
            {choices.map(({ value, label, Icon }) => (
              <label key={value}>
                <input
                  type="radio"
                  name="appearance"
                  value={value}
                  checked={selected === value}
                  onChange={() => {
                    setSelected(value)
                    setAppearance(value)
                  }}
                />
                <Icon aria-hidden="true" />
                {label}
              </label>
            ))}
          </div>
        </fieldset>
      </div>
    </section>
  )
}
