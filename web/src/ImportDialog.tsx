import { useEffect, useRef, useState, type FormEvent } from 'react'
import { api, type ImportResult } from './api'
import { folderHref } from './route'

// Cloudflare takes at most 100 MB in one request, so a zip goes up in pieces.
const PIECE = 50 * 1024 * 1024

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

/** Sends one piece, trying again a few times if the connection drops. */
async function sendPiece(id: string, offset: number, piece: Blob): Promise<number> {
  for (let attempt = 1; ; attempt++) {
    try {
      return (await api.sendPiece(id, offset, piece)).received
    } catch (e) {
      if (attempt >= 4) throw e
      await wait(2000 * attempt)
    }
  }
}

interface Props {
  /** The folder the page is showing; the import goes in a new folder inside it. */
  parent: string
  onDone: () => void
  onClose: () => void
}

export function ImportDialog({ parent, onDone, onClose }: Props) {
  const ref = useRef<HTMLDialogElement>(null)
  const [name, setName] = useState('From Google')
  const [zip, setZip] = useState<File | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [result, setResult] = useState<ImportResult | null>(null)
  const [stage, setStage] = useState('')

  useEffect(() => {
    if (!ref.current?.open) ref.current?.showModal()
  }, [])

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (!zip) return
    setBusy(true)
    setError(null)
    try {
      const { id } = await api.startUpload()
      let sent = 0
      while (sent < zip.size) {
        setStage(`Sending the zip: ${Math.floor((sent / zip.size) * 100)}%`)
        sent = await sendPiece(id, sent, zip.slice(sent, sent + PIECE))
      }

      let job = await api.finishUpload(id, parent, name)
      while (job.status === 'running') {
        setStage(job.filesTotal ? `Bringing in files: ${job.filesDone} of ${job.filesTotal}` : 'Opening the zip…')
        await wait(1500)
        job = await api.importJob(id)
      }
      if (job.status === 'failed' || !job.result) throw new Error(job.error ?? 'The import stopped.')
      setResult(job.result)
      onDone()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  // Closing while it runs would hide the result, so it waits.
  const close = () => {
    if (!busy) onClose()
  }

  return (
    <dialog ref={ref} onClose={close} onCancel={(e) => busy && e.preventDefault()} className="import">
      {result ? (
        <div>
          <h2>Brought in {result.imported} document{result.imported === 1 ? '' : 's'}</h2>
          <p>
            They're in <a href={folderHref(result.folder)} onClick={onClose}>{result.folder.split('/').join(' › ')}</a>, with
            Drive's folders kept.
            {result.alreadyThere > 0 && ` ${result.alreadyThere} were already there and were left as they are.`}
          </p>
          {result.skippedCount > 0 && (
            <>
              <p>
                {result.skippedCount} file{result.skippedCount === 1 ? ' was' : 's were'} left out
                {result.skippedCount > result.skipped.length && `, the first ${result.skipped.length} shown here`}:
              </p>
              <ul className="skipped">
                {result.skipped.map((s) => (
                  <li key={s.path}>
                    <span>{s.path}</span> <span className="muted">{s.reason}</span>
                  </li>
                ))}
              </ul>
            </>
          )}
          <div className="actions">
            <button type="button" onClick={onClose}>Done</button>
          </div>
        </div>
      ) : (
        <form onSubmit={submit}>
          <h2>Import from Google</h2>
          <p>
            Pick a zip from Google: a Takeout of Drive from{' '}
            <a href="https://takeout.google.com" target="_blank" rel="noreferrer">takeout.google.com</a>, or a folder you
            downloaded from Drive. Docs, Sheets and Slides come in as Word, Excel and PowerPoint files, and Drive's
            folders are kept. Nothing in Google changes.
          </p>
          <p className="muted">
            A big Takeout comes in several zips; import each one into the same folder. Anything already there with
            the same name is left alone, so importing a zip twice does no harm.
          </p>
          <label>
            Put it in a folder called
            <input required maxLength={80} value={name} onChange={(e) => setName(e.target.value)} />
          </label>
          <input
            type="file"
            accept=".zip,application/zip"
            required
            aria-label="Zip from Google"
            onChange={(e) => setZip(e.target.files?.[0] ?? null)}
          />
          {busy && <p className="muted">{stage || 'Starting…'} A big zip can take a while. Keep this page open.</p>}
          {error && <p className="error">{error}</p>}
          <div className="actions">
            <button type="button" className="secondary" onClick={close} disabled={busy}>Cancel</button>
            <button type="submit" disabled={busy || !zip}>{busy ? 'Importing…' : 'Import'}</button>
          </div>
        </form>
      )}
    </dialog>
  )
}
