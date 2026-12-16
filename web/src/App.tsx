import { useEffect, useState } from 'react'
import { api, type DocumentInfo, type Me } from './api'
import { hasFiles, useDropTarget } from './dnd'
import { DocumentList } from './DocumentList'
import { EditorPage } from './EditorPage'
import { folderLabel, useLibrary, type Library } from './library'
import { folderHref, useRoute } from './route'
import { Sidebar } from './Sidebar'

export default function App() {
  const route = useRoute()
  const library = useLibrary()
  const [me, setMe] = useState<Me | null>(null)
  const [doc, setDoc] = useState<DocumentInfo | null>(null)
  const [sidebarShown, setSidebarShown] = useState(false)

  useEffect(() => {
    api.me().then(setMe).catch(() => setMe(null))
  }, [])

  // A file that misses a folder would otherwise open in the browser and leave the app.
  useEffect(() => {
    const stop = (e: DragEvent) => {
      if (!hasFiles(e) || e.defaultPrevented) return
      e.preventDefault()
      if (e.dataTransfer) e.dataTransfer.dropEffect = 'none'
    }
    window.addEventListener('dragover', stop)
    window.addEventListener('drop', stop)
    return () => {
      window.removeEventListener('dragover', stop)
      window.removeEventListener('drop', stop)
    }
  }, [])

  // The open document's name and folder, for the header and the way back.
  const editing = route.page === 'edit' ? route.id : null
  useEffect(() => {
    setDoc(null)
    if (editing) api.get(editing).then(setDoc).catch(() => setDoc(null))
  }, [editing])

  return (
    <div className="app">
      <header>
        {route.page === 'list' && (
          <button
            type="button"
            className="secondary sidebar-toggle"
            aria-controls="sidebar"
            aria-expanded={sidebarShown}
            onClick={() => setSidebarShown(!sidebarShown)}
          >
            Folders
          </button>
        )}
        <a
          href={folderHref(route.page === 'edit' ? doc?.folder ?? '' : '')}
          className="brand"
          aria-label={route.page === 'edit' && doc?.folder ? `Family Docs, back to ${doc.folder}` : 'Family Docs, all documents'}
        >
          <span className="mark">
            <svg width="22" height="22" viewBox="0 0 64 64" aria-hidden="true">
              <path d="M10 54V26l7 5V18l7 5V12h16v11l7-5v13l7-5v28z" fill="currentColor" />
            </svg>
          </span>
          <span>FAMILY<span className="dot">.</span>DOCS</span>
        </a>
        {route.page === 'edit' && <span className="title">{doc?.fileName ?? ''}</span>}
        {me && <span className="me">{me.name}</span>}
      </header>
      {route.page === 'edit' ? (
        <EditorPage key={route.id} id={route.id} />
      ) : (
        <div className="shell">
          <Sidebar library={library} current={route.folder} shown={sidebarShown} onNavigate={() => setSidebarShown(false)} />
          <Page folder={route.folder} library={library} />
        </div>
      )}
    </div>
  )
}

/** The list for one folder. Files dropped anywhere on it go into that folder. */
function Page({ folder, library }: { folder: string; library: Library }) {
  const target = useDropTarget(folder, library)
  return (
    <div className={`page${target.over ? ' over' : ''}`} {...target.drop}>
      {target.over && <p className="drop-hint">Drop to put it in {folderLabel(folder)}</p>}
      <DocumentList key={folder} folder={folder} library={library} />
    </div>
  )
}
