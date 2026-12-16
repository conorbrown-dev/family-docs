import { useEffect, useRef, useState, type ReactNode } from 'react'
import { api, type DocumentInfo, type FolderInfo, type NewType } from './api'
import { Dialog } from './Dialog'
import { dragProps, useDropTarget } from './dnd'
import { ImportDialog } from './ImportDialog'
import { ACCEPT, byName, folderLabel, isInside, TOP, type Library } from './library'
import { editHref, folderHref } from './route'

const kindLabel: Record<string, string> = {
  docx: 'Document', doc: 'Document', odt: 'Document', rtf: 'Document', txt: 'Text',
  xlsx: 'Spreadsheet', xls: 'Spreadsheet', ods: 'Spreadsheet', csv: 'Spreadsheet',
  pptx: 'Slides', ppt: 'Slides', odp: 'Slides', pdf: 'PDF',
}

const newLabel: Record<NewType, string> = { docx: 'document', xlsx: 'spreadsheet', pptx: 'slides' }

type Asking =
  | { kind: 'new'; type: NewType }
  | { kind: 'newFolder' }
  | { kind: 'import' }
  | { kind: 'rename'; doc: DocumentInfo }
  | { kind: 'move'; doc: DocumentInfo }
  | { kind: 'archive'; doc: DocumentInfo }
  | { kind: 'renameFolder'; folder: FolderInfo }
  | { kind: 'moveFolder'; folder: FolderInfo }
  | { kind: 'deleteFolder'; folder: FolderInfo }

function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

function formatDate(iso: string) {
  return new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
}

export function DocumentList({ folder, library }: { folder: string; library: Library }) {
  const { docs, folders, error, setError, load } = library
  const [filter, setFilter] = useState('')
  const [asking, setAsking] = useState<Asking | null>(null)
  const fileInput = useRef<HTMLInputElement>(null)
  const uploading = library.progress !== null

  // A tap anywhere else closes an open menu.
  useEffect(() => {
    const close = (e: PointerEvent) => {
      for (const menu of document.querySelectorAll('details.menu[open]'))
        if (!menu.contains(e.target as Node)) menu.removeAttribute('open')
    }
    document.addEventListener('pointerdown', close)
    return () => document.removeEventListener('pointerdown', close)
  }, [])

  // Errors are shown by the dialog, which stays open so the choice can be fixed.
  async function onConfirm(value: string) {
    if (!asking) return
    switch (asking.kind) {
      case 'new': {
        const created = await api.create(value, asking.type, folder)
        window.location.hash = editHref(created.id)
        return
      }
      case 'newFolder': await api.createFolder(folder, value); break
      case 'import': return
      case 'rename': await api.rename(asking.doc.id, value); break
      case 'move': await api.move(asking.doc.id, value); break
      case 'archive': await api.archive(asking.doc.id); break
      case 'renameFolder':
      case 'moveFolder': {
        const old = asking.folder.path
        const changed = asking.kind === 'renameFolder'
          ? await api.renameFolder(old, value)
          : await api.moveFolder(old, value)
        // If the page is showing that folder or one inside it, follow it to its new place.
        if (isInside(folder, old)) {
          setAsking(null)
          window.location.hash = folderHref(changed.path + folder.slice(old.length))
          return
        }
        break
      }
      case 'deleteFolder': await api.deleteFolder(asking.folder.path); break
    }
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
    await library.upload(folder, { folders: [], files: Array.from(files).map((file) => ({ file, folder: '' })) })
    if (fileInput.current) fileInput.current.value = ''
  }

  const here = folders.find((f) => f.path === folder)
  const missing = docs !== null && folder !== '' && !here
  const query = filter.trim().toLowerCase()

  // A search looks in every folder; otherwise the page shows what's in this one.
  const shownFolders = query
    ? folders.filter((f) => f.name.toLowerCase().includes(query)).sort(byName)
    : folders.filter((f) => f.parent === folder).sort(byName)
  const shownDocs = query
    ? (docs ?? []).filter((d) => d.name.toLowerCase().includes(query) || d.folder.toLowerCase().includes(query))
    : (docs ?? []).filter((d) => d.folder === folder)

  const crumbs = folder ? folder.split('/').map((name, i, all) => ({ name, path: all.slice(0, i + 1).join('/') })) : []

  // Where a document can go: the top and every folder.
  const allChoices = [{ value: '', label: TOP }, ...folders.map((f) => ({ value: f.path, label: folderLabel(f.path) }))]
  // A folder can't go inside itself or one of its own folders.
  const choicesFor = (f: FolderInfo) => allChoices.filter((c) => !isInside(c.value, f.path))

  return (
    <main className="list">
      <section className="hero">
        <p className="eyebrow">Orange Castle</p>
        <h1>Our family <em>documents</em>.</h1>
        <p className="lede">Write, plan and keep track of things together, at home or on the go.</p>
      </section>

      <nav className="crumbs" aria-label="Folders">
        {folder ? <Crumb path="" name={TOP} library={library} /> : <span aria-current="page">{TOP}</span>}
        {crumbs.map((c, i) => (
          <span key={c.path}>
            <span className="sep" aria-hidden="true">›</span>
            {i === crumbs.length - 1 ? <span aria-current="page">{c.name}</span> : <Crumb path={c.path} name={c.name} library={library} />}
          </span>
        ))}
      </nav>

      <div className="toolbar">
        <input
          type="search"
          placeholder="Search every folder"
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
        />
        <details className="menu" name="menu">
          <summary className="new">New</summary>
          <div className="menu-items">
            <button onClick={(e) => ask({ kind: 'newFolder' }, e.currentTarget)} disabled={missing}>New folder</button>
            {(Object.keys(newLabel) as NewType[]).map((type) => (
              <button key={type} onClick={(e) => ask({ kind: 'new', type }, e.currentTarget)} disabled={missing}>
                New {newLabel[type]}
              </button>
            ))}
            <button onClick={(e) => ask({ kind: 'import' }, e.currentTarget)} disabled={missing}>Import from Google…</button>
          </div>
        </details>
        <button className="secondary" onClick={() => fileInput.current?.click()} disabled={uploading || missing}>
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

      {error && <p className="error" role="alert">{error}</p>}
      {library.progress && <p className="muted" role="status">{library.progress} Keep this page open.</p>}
      {library.problems.length > 0 && (
        <div className="problems" role="alert">
          <p>{library.problems.length === 1 ? 'One thing was' : `${library.problems.length} things were`} left out:</p>
          <ul>
            {library.problems.map((p, i) => <li key={i}>{p}</li>)}
          </ul>
          <button type="button" className="secondary" onClick={library.dismissProblems}>OK</button>
        </div>
      )}
      {docs === null && !error && <p className="muted">Loading…</p>}
      {missing && !query && (
        <p className="muted">
          This folder isn't here any more. <a href={folderHref('')}>Go to {TOP.toLowerCase()}</a>.
        </p>
      )}
      {docs !== null && !missing && !query && shownFolders.length === 0 && shownDocs.length === 0 && (
        <p className="muted">
          {folder ? 'This folder is empty. Make something new here, upload a file or move one in.' : 'No documents yet. Make a new one or upload one.'}
        </p>
      )}
      {docs !== null && query && shownFolders.length === 0 && shownDocs.length === 0 && (
        <p className="muted">Nothing matches that, in any folder.</p>
      )}

      <ul className="docs">
        {shownFolders.map((f) => (
          <FolderRow key={`folder:${f.path}`} path={f.path} library={library}>
            <a href={folderHref(f.path)} className="doc" onClick={() => setFilter('')} {...dragProps({ kind: 'folder', path: f.path, parent: f.parent })}>
              <span className="badge folder" aria-hidden="true">
                <svg width="20" height="16" viewBox="0 0 20 16"><path d="M1 3a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2z" fill="currentColor" /></svg>
              </span>
              <span className="doc-main">
                <span className="doc-name">{f.name}</span>
                <span className="muted">
                  Folder · {countIn(f.path, docs, folders)}
                  {query && f.parent && ` · in ${folderLabel(f.parent)}`}
                </span>
              </span>
            </a>
            <details className="menu" name="menu">
              <summary className="more" aria-label={`Actions for the ${f.name} folder`}>⋯</summary>
              <div className="menu-items">
                <button onClick={(e) => ask({ kind: 'renameFolder', folder: f }, e.currentTarget)}>Rename</button>
                <button onClick={(e) => ask({ kind: 'moveFolder', folder: f }, e.currentTarget)}>Move to…</button>
                <button onClick={(e) => ask({ kind: 'deleteFolder', folder: f }, e.currentTarget)}>Remove</button>
              </div>
            </details>
          </FolderRow>
        ))}
        {shownDocs.map((d) => (
          <li key={d.id}>
            <a href={editHref(d.id)} className="doc" {...dragProps({ kind: 'doc', id: d.id, folder: d.folder })}>
              <span className={`badge ${d.extension}`}>{d.extension.toUpperCase()}</span>
              <span className="doc-main">
                <span className="doc-name">{d.name}</span>
                <span className="muted">
                  {query && `${folderLabel(d.folder)} · `}
                  {kindLabel[d.extension] ?? 'File'} · {formatSize(d.sizeBytes)} · {formatDate(d.modifiedUtc)}
                  {d.versionCount > 0 && ` · ${d.versionCount} earlier version${d.versionCount === 1 ? '' : 's'}`}
                </span>
              </span>
            </a>
            <details className="menu" name="menu">
              <summary className="more" aria-label={`Actions for ${d.fileName}`}>⋯</summary>
              <div className="menu-items">
                <a href={api.downloadUrl(d.id)} download>Download</a>
                <button onClick={(e) => ask({ kind: 'rename', doc: d }, e.currentTarget)}>Rename</button>
                <button onClick={(e) => ask({ kind: 'move', doc: d }, e.currentTarget)}>Move to…</button>
                <button onClick={(e) => ask({ kind: 'archive', doc: d }, e.currentTarget)}>Archive</button>
              </div>
            </details>
          </li>
        ))}
      </ul>

      {!missing && <p className="muted drag-tip">Drag files or folders here from your computer, or drag things onto a folder to move them.</p>}

      <footer>
        <span>Kept at home, part of Orange Castle.</span>
        <a href="https://orangecastle.net">orangecastle.net</a>
      </footer>

      {asking?.kind === 'new' && (
        <Dialog
          title={`New ${newLabel[asking.type]}`}
          message={folder ? `It goes in ${folderLabel(folder)}.` : undefined}
          name=""
          action="Create"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
      {asking?.kind === 'newFolder' && (
        <Dialog
          title="New folder"
          message={folder ? `It goes in ${folderLabel(folder)}.` : undefined}
          name=""
          action="Create"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
      {asking?.kind === 'import' && <ImportDialog parent={folder} onDone={load} onClose={() => setAsking(null)} />}
      {asking?.kind === 'rename' && (
        <Dialog title={`Rename ${asking.doc.fileName}`} name={asking.doc.name} action="Rename" onConfirm={onConfirm} onClose={() => setAsking(null)} />
      )}
      {asking?.kind === 'move' && (
        <Dialog
          title={`Move ${asking.doc.fileName}`}
          message="Its earlier versions go with it."
          name={asking.doc.folder}
          choices={allChoices}
          action="Move"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
      {asking?.kind === 'archive' && (
        <Dialog
          title={`Archive ${asking.doc.fileName}?`}
          message="It leaves this list. The file and its earlier versions are kept in the library's .archive folder."
          action="Archive"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
      {asking?.kind === 'renameFolder' && (
        <Dialog title={`Rename the ${asking.folder.name} folder`} name={asking.folder.name} action="Rename" onConfirm={onConfirm} onClose={() => setAsking(null)} />
      )}
      {asking?.kind === 'moveFolder' && (
        <Dialog
          title={`Move the ${asking.folder.name} folder`}
          message="Everything in it goes with it."
          name={asking.folder.parent}
          choices={choicesFor(asking.folder)}
          action="Move"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
      {asking?.kind === 'deleteFolder' && (
        <Dialog
          title={`Remove the ${asking.folder.name} folder?`}
          message="Only an empty folder can be removed, so no document is ever deleted this way."
          action="Remove"
          onConfirm={onConfirm}
          onClose={() => setAsking(null)}
        />
      )}
    </main>
  )
}

function Crumb({ path, name, library }: { path: string; name: string; library: Library }) {
  const target = useDropTarget(path, library)
  return <a href={folderHref(path)} className={target.over ? 'over' : undefined} {...target.drop}>{name}</a>
}

function FolderRow({ path, library, children }: { path: string; library: Library; children: ReactNode }) {
  const target = useDropTarget(path, library)
  return <li className={target.over ? 'over' : undefined} {...target.drop}>{children}</li>
}

/** "3 documents, 1 folder" for what's directly in a folder. */
function countIn(path: string, docs: DocumentInfo[] | null, folders: FolderInfo[]) {
  const d = (docs ?? []).filter((x) => x.folder === path).length
  const f = folders.filter((x) => x.parent === path).length
  if (d === 0 && f === 0) return 'empty'
  const parts = []
  if (d) parts.push(`${d} document${d === 1 ? '' : 's'}`)
  if (f) parts.push(`${f} folder${f === 1 ? '' : 's'}`)
  return parts.join(', ')
}
