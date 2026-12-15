import { useEffect, useState } from 'react'
import { api, type Me } from './api'
import { DocumentList } from './DocumentList'
import { EditorPage } from './EditorPage'
import { useRoute } from './route'

export default function App() {
  const route = useRoute()
  const [me, setMe] = useState<Me | null>(null)

  useEffect(() => {
    api.me().then(setMe).catch(() => setMe(null))
  }, [])

  return (
    <div className="app">
      <header>
        <a href="#/" className="brand" aria-label="Family Docs, all documents">
          <span className="mark">
            <svg width="22" height="22" viewBox="0 0 64 64" aria-hidden="true">
              <path d="M10 54V26l7 5V18l7 5V12h16v11l7-5v13l7-5v28z" fill="currentColor" />
            </svg>
          </span>
          <span>FAMILY<span className="dot">.</span>DOCS</span>
        </a>
        {route.page === 'edit' && <span className="title">{route.id}</span>}
        {me && <span className="me">{me.name}</span>}
      </header>
      {route.page === 'edit' ? <EditorPage key={route.id} id={route.id} /> : <DocumentList />}
    </div>
  )
}
