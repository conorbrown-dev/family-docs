import { useCallback, useEffect, useRef, useState } from 'react'
import { api, type DocumentInfo, type NewType } from './api'
import { Dialog } from './Dialog'
import { editHref } from './route'

const ACCEPT = '.docx,.xlsx,.pptx,.odt,.ods,.odp,.doc,.xls,.ppt,.rtf,.txt,.csv,.pdf'

const kindLabel: Record<string, string> = {
  docx: 'Document', doc: 'Document', odt: 'Document', rtf: 'Document', txt: 'Text',
  xlsx: 'Spreadsheet', xls: 'Spreadsheet', ods: 'Spreadsheet', csv: 'Spreadsheet',
  pptx: 'Slides', ppt: 'Slides', odp: 'Slides', pdf: 'PDF',
}

const newLabel: Record<NewType, string> = { docx: 'document', xlsx: 'spreadsheet', pptx: 'slides' }

type Asking =
  | { kind: 'new'; type: NewType }
  | { kind: 'rename'; doc: DocumentInfo }
  | { kind: 'archive'; doc: DocumentInfo }

function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

function formatDate(iso: string) {
  return new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
}

export function DocumentList() {
  const [docs, setDocs] = useState<DocumentInfo[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [uploading, setUploading] = useState(false)
  const [filter, setFilter] = useState('')
  const [asking, setAsking] = useState<Asking | null>(null)
  const fileInput = useRef<HTMLInputElement>(null)

  const load = useCallback(() => {
    api.list().then(setDocs).catch((e: Error) => setError(e.message))
  }, [])

  useEffect(load, [load])

  // A tap anywhere else closes an open menu.
  useEffect(() => {
    const close = (e: PointerEvent) => {
      for (const menu of document.querySelectorAll('details.menu[open]'))
        if (!menu.contains(e.target as Node)) menu.removeAttribute('open')
    }
    document.addEventListener('pointerdown', close)
    return () => document.removeEventListener('pointerdown', close)
  }, [])

  // Errors are shown by the dialog, which stays open so the name can be fixed.
  async function onConfirm(name: string) {
    if (!asking) return
    if (asking.kind === 'new') {
      const created = await api.create(name, asking.type)
      window.location.hash = editHref(created.id)
      return
    }
    if (asking.kind === 'rename') await api.rename(asking.doc.id, name)
    else await api.archive(asking.doc.id)
    setError(null)
    setAsking(null)
    load()
  }

  // Closes the menu the button is in, then asks.
  function ask(next: Asking, button: HTMLElement) {
    button.closest('details')?.removeAttribute('open')
    setAsking(next)
  }

  async function onFiles(files: FileList | null) {
    if (!files?.length) return
    setUploading(true)
    setError(null)
    try {
      for (const file of Array.from(files)) await api.upload(file)
      load()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setUploading(false)
      if (fileInput.current) fileInput.current.value = ''
    }
  }

  const shown = docs?.filter((d) => d.id.toLowerCase().includes(filter.toLowerCase())) ?? []

  return (
    <main className="list">
      <section className="hero">
        <p className="eyebrow">Orange Castle</p>
        <h1>Our family <em>documents</em>.</h1>
        <p className="lede">Write, plan and keep track of things together, at home or on the go.</p>
      </section>

      <div className="toolbar">
        <input
          type="search"
          placeholder="Search documents"
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
        />
        <details className="menu" name="menu">
          <summary className="new">New</summary>
          <div className="menu-items">
            {(Object.keys(newLabel) as NewType[]).map((type) => (
              <button key={type} onClick={(e) => ask({ kind: 'new', type }, e.currentTarget)}>
                New {newLabel[type]}
              </button>
            ))}
          </div>
        </details>
        <button className="secondary" onClick={() => fileInput.current?.click()} disabled={uploading}>
          {uploading ? 'Uploading…' : 'Upload'}
        </button>
        <input
          ref={fileInput}
          type="file"
          accept={ACCEPT}
          multiple
          hidden
          onChange={(e) => onFiles(e.target.files)}
        />
      </div>

      {error && <p className="error">{error}</p>}
      {docs === null && !error && <p className="muted">Loading…</p>}
      {docs?.length === 0 && <p className="muted">No documents yet. Make a new one or upload one.</p>}

      <ul className="docs">
        {shown.map((d) => (
          <li key={d.id}>
            <a href={editHref(d.id)} className="doc">
              <span className={`badge ${d.extension}`}>{d.extension.toUpperCase()}</span>
              <span className="doc-main">
                <span className="doc-name">{d.name}</span>
                <span className="muted">
                  {kindLabel[d.extension] ?? 'File'} · {formatSize(d.sizeBytes)} · {formatDate(d.modifiedUtc)}
                  {d.versionCount > 0 && ` · ${d.versionCount} earlier version${d.versionCount === 1 ? '' : 's'}`}
                </span>
              </span>
            </a>
            <details className="menu" name="menu">
              <summary className="more" aria-label={`Actions for ${d.id}`}>⋯</summary>
              <div className="menu-items">
                <a href={api.downloadUrl(d.id)} download>Download</a>
                <button onClick={(e) => ask({ kind: 'rename', doc: d }, e.currentTarget)}>Rename</button>
                <button onClick={(e) => ask({ kind: 'archive', doc: d }, e.currentTarget)}>Archive</button>
              </div>
            </details>
          </li>
        ))}
      </ul>

      <footer>
        <span>Kept at home, part of Orange Castle.</span>
        <a href="https://orangecastle.net">orangecastle.net</a>
      </footer>

      {asking?.kind === 'new' && (
        <Dialog title={`New ${newLabel[asking.type]}`} name="" action="Create" onConfirm={onConfirm} onClose={() => setAsking(null)} />
      )}
      {asking?.kind === 'rename' && (
        <Dialog title={`Rename ${asking.doc.id}`} name={asking.doc.name} action="Rename" onConfirm={onConfirm} onClose={() => setAsking(null)} />
      )}
      {asking?.kind === 'archive' && (
        <Dialog
          title={`Archive ${asking.doc.id}?`}
          message="It leaves this list. The file and its earlier versions are kept in the library's .archive folder."
          action="Archive"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
    </main>
  )
}
