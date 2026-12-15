import { useEffect, useState } from 'react'

/** A folder is a path like "Finances/Taxes", or "" for the top of the library. */
export type Route = { page: 'list'; folder: string } | { page: 'edit'; id: string }

function parse(hash: string): Route {
  const edit = hash.match(/^#\/edit\/(.+)$/)
  if (edit) return { page: 'edit', id: decodeURIComponent(edit[1]) }
  const folder = hash.match(/^#\/folder\/(.+)$/)
  return { page: 'list', folder: folder ? decodeURIComponent(folder[1]) : '' }
}

export function useRoute(): Route {
  const [route, setRoute] = useState(() => parse(window.location.hash))
  useEffect(() => {
    const onChange = () => setRoute(parse(window.location.hash))
    window.addEventListener('hashchange', onChange)
    return () => window.removeEventListener('hashchange', onChange)
  }, [])
  return route
}

export const editHref = (id: string) => `#/edit/${encodeURIComponent(id)}`

export const folderHref = (folder: string) => (folder ? `#/folder/${encodeURIComponent(folder)}` : '#/')
