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
        <a href="#/" className="brand">Family Docs</a>
        {route.page === 'edit' && <span className="title">{route.id}</span>}
        {me && <span className="me">{me.name}</span>}
      </header>
      {route.page === 'edit' ? <EditorPage key={route.id} id={route.id} /> : <DocumentList />}
    </div>
  )
}
