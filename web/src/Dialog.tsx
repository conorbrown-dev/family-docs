import { useEffect, useRef, useState, type FormEvent } from 'react'

interface Props {
  title: string
  message?: string
  /** Set to ask for a name, starting with this one. With choices, the one picked first. */
  name?: string
  /** Set to pick from a list instead of typing a name. */
  choices?: { value: string; label: string }[]
  action: string
  onConfirm: (name: string) => Promise<void>
  onClose: () => void
}

export function Dialog({ title, message, name, choices, action, onConfirm, onClose }: Props) {
  const ref = useRef<HTMLDialogElement>(null)
  const [value, setValue] = useState(name ?? '')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!ref.current?.open) ref.current?.showModal()
  }, [])

  async function submit(event: FormEvent) {
    event.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await onConfirm(value)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <dialog ref={ref} onClose={onClose}>
      <form onSubmit={submit}>
        <h2>{title}</h2>
        {message && <p>{message}</p>}
        {choices && (
          <select aria-label="Folder" value={value} onChange={(e) => setValue(e.target.value)}>
            {choices.map((c) => (
              <option key={c.value} value={c.value}>{c.label}</option>
            ))}
          </select>
        )}
        {name !== undefined && !choices && (
          <input
            autoFocus
            required
            aria-label="Name"
            placeholder="Name"
            maxLength={150}
            value={value}
            onChange={(e) => setValue(e.target.value)}
          />
        )}
        {error && <p className="error">{error}</p>}
        <div className="actions">
          <button type="button" className="secondary" onClick={onClose}>Cancel</button>
          <button type="submit" disabled={busy}>{action}</button>
        </div>
      </form>
    </dialog>
  )
}
