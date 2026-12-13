import { useEffect, useState } from 'react'
import { api } from './api'

declare global {
  interface Window {
    DocsAPI?: {
      DocEditor: new (elementId: string, config: Record<string, unknown>) => { destroyEditor?: () => void }
    }
  }
}

const loadedScripts = new Map<string, Promise<void>>()

/** Loads the editor's api.js from the document server once per page. */
function loadScript(src: string): Promise<void> {
  let pending = loadedScripts.get(src)
  if (!pending) {
    pending = new Promise((resolve, reject) => {
      const script = document.createElement('script')
      script.src = src
      script.onload = () => resolve()
      script.onerror = () => {
        loadedScripts.delete(src)
        reject(new Error(`Couldn't reach the editor at ${new URL(src).origin}`))
      }
      document.head.appendChild(script)
    })
    loadedScripts.set(src, pending)
  }
  return pending
}

export function EditorPage({ id }: { id: string }) {
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let editor: { destroyEditor?: () => void } | undefined
    let cancelled = false

    api
      .editor(id)
      .then(async ({ scriptUrl, config }) => {
        await loadScript(scriptUrl)
        if (cancelled || !window.DocsAPI) return
        editor = new window.DocsAPI.DocEditor('editor', {
          ...config,
          width: '100%',
          height: '100%',
          type: window.matchMedia('(max-width: 700px)').matches ? 'mobile' : 'desktop',
        })
      })
      .catch((e: Error) => setError(e.message))

    return () => {
      cancelled = true
      editor?.destroyEditor?.()
    }
  }, [id])

  return (
    <main className="editor">
      {error ? <p className="error">{error}</p> : <div id="editor" />}
    </main>
  )
}
