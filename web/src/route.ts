import { useEffect, useState } from 'react'

export type Route = { page: 'list' } | { page: 'edit'; id: string }

function parse(hash: string): Route {
  const match = hash.match(/^#\/edit\/(.+)$/)
  return match ? { page: 'edit', id: decodeURIComponent(match[1]) } : { page: 'list' }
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
