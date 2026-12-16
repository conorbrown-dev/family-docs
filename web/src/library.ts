import { useCallback, useEffect, useState } from 'react'
import { api, type DocumentInfo, type FolderInfo } from './api'
import type { Dragged, DroppedTree } from './dnd'
import { folderHref, useRoute } from './route'

export const ACCEPT = '.docx,.xlsx,.pptx,.odt,.ods,.odp,.doc,.xls,.ppt,.rtf,.txt,.csv,.pdf'
const allowed = new Set(ACCEPT.split(','))

export const TOP = 'All documents'

/** "Finances/Taxes" reads as "Finances › Taxes"; the top of the library has its own name. */
export const folderLabel = (path: string) => (path ? path.split('/').join(' › ') : TOP)

export const isInside = (path: string, folder: string) =>
  path.toLowerCase() === folder.toLowerCase() || path.toLowerCase().startsWith(folder.toLowerCase() + '/')

export const byName = (a: { name: string }, b: { name: string }) =>
  a.name.localeCompare(b.name, undefined, { sensitivity: 'base', numeric: true })

/** Whether dropping this on that folder would move anything. */
export function canMove(item: Dragged, target: string) {
  if (item.kind === 'doc') return item.folder.toLowerCase() !== target.toLowerCase()
  return !isInside(target, item.path) && item.parent.toLowerCase() !== target.toLowerCase()
}

/** The documents and folders, and the changes that dragging makes to them. */
export function useLibrary() {
  const route = useRoute()
  const [docs, setDocs] = useState<DocumentInfo[] | null>(null)
  const [folders, setFolders] = useState<FolderInfo[]>([])
  const [error, setError] = useState<string | null>(null)
  const [progress, setProgress] = useState<string | null>(null)
  const [problems, setProblems] = useState<string[]>([])

  const load = useCallback(async () => {
    try {
      const [d, f] = await Promise.all([api.list(), api.folders()])
      setDocs(d)
      setFolders(f)
    } catch (e) {
      setError((e as Error).message)
    }
  }, [])

  // Each move to another page shows the library as it is now.
  const where = route.page === 'list' ? route.folder : null
  useEffect(() => {
    setError(null)
    if (where !== null) void load()
  }, [where, load])

  async function move(item: Dragged, target: string) {
    if (!canMove(item, target)) return
    setError(null)
    try {
      if (item.kind === 'doc') await api.move(item.id, target)
      else {
        const moved = await api.moveFolder(item.path, target)
        // If the page is showing that folder or one inside it, follow it to its new place.
        if (where !== null && where !== '' && isInside(where, item.path))
          window.location.hash = folderHref(moved.path + where.slice(item.path.length))
      }
    } catch (e) {
      setError((e as Error).message)
    }
    await load()
  }

  /** Uploads files and whole folders into a folder. Nothing already there is replaced. */
  async function upload(target: string, tree: DroppedTree) {
    if (progress !== null) return
    setError(null)
    setProblems([])
    setProgress('Getting ready…')
    const failed: string[] = []

    try {
      // Folders that are already there are filled, not made again.
      const known = new Map((await api.folders()).map((f) => [f.path.toLowerCase(), f.path]))
      // Where each dropped folder ended up, or null if it couldn't be made.
      const placed = new Map<string, string | null>([['', target]])

      // Parents come before what's in them.
      for (const path of tree.folders) {
        const cut = path.lastIndexOf('/')
        const parent = placed.get(cut < 0 ? '' : path.slice(0, cut))
        const name = path.slice(cut + 1)
        if (parent === null || parent === undefined) {
          placed.set(path, null)
          continue
        }
        const full = parent ? `${parent}/${name}` : name
        const existing = known.get(full.toLowerCase())
        try {
          placed.set(path, existing ?? (await api.createFolder(parent, name)).path)
        } catch (e) {
          placed.set(path, null)
          failed.push(`${path}: ${(e as Error).message}`)
        }
      }

      for (const [i, { file, folder }] of tree.files.entries()) {
        setProgress(`Uploading ${i + 1} of ${tree.files.length}…`)
        const label = folder ? `${folder}/${file.name}` : file.name
        const into = placed.get(folder)
        if (into === null || into === undefined) failed.push(`${label}: its folder couldn't be made.`)
        else if (!allowed.has(file.name.slice(file.name.lastIndexOf('.')).toLowerCase()))
          failed.push(`${label}: that file type can't be added.`)
        else {
          try {
            await api.upload(file, into)
          } catch (e) {
            failed.push(`${label}: ${(e as Error).message}`)
          }
        }
      }
    } catch (e) {
      setError((e as Error).message)
    }

    await load()
    setProblems(failed)
    setProgress(null)
  }

  return {
    docs, folders, error, setError, load, move, upload, progress, problems,
    dismissProblems: () => setProblems([]),
  }
}

export type Library = ReturnType<typeof useLibrary>
