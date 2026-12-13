import { useCallback, useEffect, useRef, useState } from 'react'
import { api, type DocumentInfo } from './api'
import { editHref } from './route'

const ACCEPT = '.docx,.xlsx,.pptx,.odt,.ods,.odp,.doc,.xls,.ppt,.rtf,.txt,.csv,.pdf'

const kindLabel: Record<string, string> = {
  docx: 'Document', doc: 'Document', odt: 'Document', rtf: 'Document', txt: 'Text',
  xlsx: 'Spreadsheet', xls: 'Spreadsheet', ods: 'Spreadsheet', csv: 'Spreadsheet',
  pptx: 'Slides', ppt: 'Slides', odp: 'Slides', pdf: 'PDF',
}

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
  const fileInput = useRef<HTMLInputElement>(null)

  const load = useCallback(() => {
    api.list().then(setDocs).catch((e: Error) => setError(e.message))
  }, [])

  useEffect(load, [load])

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
      <div className="toolbar">
        <input
          type="search"
          placeholder="Search documents"
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
        />
        <button onClick={() => fileInput.current?.click()} disabled={uploading}>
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
      {docs?.length === 0 && <p className="muted">No documents yet. Upload one to get started.</p>}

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
            <a className="download" href={api.downloadUrl(d.id)} download title="Download">
              ⬇
            </a>
          </li>
        ))}
      </ul>
    </main>
  )
}
