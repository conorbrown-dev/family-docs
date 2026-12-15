import { useEffect, useState } from 'react'
import { api, type DocumentInfo, type Me } from './api'
import { DocumentList } from './DocumentList'
import { EditorPage } from './EditorPage'
import { folderHref, useRoute } from './route'

export default function App() {
  const route = useRoute()
  const [me, setMe] = useState<Me | null>(null)
  const [doc, setDoc] = useState<DocumentInfo | null>(null)

  useEffect(() => {
    api.me().then(setMe).catch(() => setMe(null))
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
      {route.page === 'edit' ? <EditorPage key={route.id} id={route.id} /> : <DocumentList key={route.folder} folder={route.folder} />}
    </div>
  )
}
