import { useEffect, useRef, useState } from 'react'
import type { DocumentInfo, FolderInfo } from './api'
import { dragProps, useDropTarget } from './dnd'
import { FileIcon, FolderIcon } from './Icons'
import { byName, TOP, type Library } from './library'
import { editHref, folderHref } from './route'

const STORED = 'familydocs.openFolders'

function stored(): Set<string> {
  try {
    return new Set(JSON.parse(localStorage.getItem(STORED) ?? '[]') as string[])
  } catch {
    return new Set()
  }
}

/** A folder's path and every folder above it. */
const andAbove = (path: string) => (path ? path.split('/').map((_, i, all) => all.slice(0, i + 1).join('/')) : [])

interface Tree {
  library: Library
  current: string
  open: Set<string>
  setOpen: (path: string, open: boolean) => void
  onNavigate: () => void
  /** A folder clicked in the tree, which has already been opened or closed by that click. */
  clicked: { current: string | null }
}

export function Sidebar({ library, current, shown, onNavigate }: {
  library: Library
  current: string
  /** Whether it's showing on a narrow screen. */
  shown: boolean
  onNavigate: () => void
}) {
  const [open, setOpenSet] = useState(stored)

  const clicked = useRef<string | null>(null)

  // The folder on the page is always visible in the tree.
  useEffect(() => {
    // Reached by clicking it here: leave it open or closed as the click did.
    const shownNow = andAbove(current)
    if (clicked.current === current) shownNow.pop()
    clicked.current = null
    setOpenSet((was) => new Set([...was, ...shownNow]))
  }, [current])

  useEffect(() => {
    try {
      localStorage.setItem(STORED, JSON.stringify([...open]))
    } catch {
      // Private browsing: the tree just starts closed next time.
    }
  }, [open])

  const setOpen = (path: string, isOpen: boolean) =>
    setOpenSet((was) => {
      const next = new Set(was)
      if (isOpen) next.add(path)
      else next.delete(path)
      return next
    })

  const top = useDropTarget('', library)
  const tree: Tree = { library, current, open, setOpen, onNavigate, clicked }

  return (
    <nav id="sidebar" className={`sidebar${shown ? ' shown' : ''}`} aria-label="Library">
      <div className={`tree-row${current === '' ? ' current' : ''}${top.over ? ' over' : ''}`} {...top.drop}>
        <a className="top" href={folderHref('')} aria-current={current === '' ? 'page' : undefined} onClick={onNavigate}>
          {TOP}
        </a>
      </div>
      <Contents folder="" tree={tree} />
    </nav>
  )
}

function Contents({ folder, tree }: { folder: string; tree: Tree }) {
  const folders = tree.library.folders.filter((f) => f.parent === folder).sort(byName)
  const docs = (tree.library.docs ?? []).filter((d) => d.folder === folder).sort(byName)
  if (folders.length === 0 && docs.length === 0) return folder ? <p className="tree-empty">Empty</p> : null
  return (
    <ul>
      {folders.map((f) => <FolderNode key={f.path} folder={f} tree={tree} />)}
      {docs.map((d) => <DocNode key={d.id} doc={d} />)}
    </ul>
  )
}

function FolderNode({ folder, tree }: { folder: FolderInfo; tree: Tree }) {
  const isOpen = tree.open.has(folder.path)
  const target = useDropTarget(folder.path, tree.library, () => tree.setOpen(folder.path, true))
  const current = tree.current === folder.path

  return (
    <li>
      <div className={`tree-row${current ? ' current' : ''}${target.over ? ' over' : ''}`} {...target.drop}>
        <button
          type="button"
          className="chevron"
          aria-expanded={isOpen}
          aria-label={`${isOpen ? 'Close' : 'Open'} ${folder.name}`}
          onClick={() => tree.setOpen(folder.path, !isOpen)}
        >
          ▸
        </button>
        <a
          href={folderHref(folder.path)}
          aria-current={current ? 'page' : undefined}
          onClick={(e) => {
            // Opening it in a new tab leaves this tree alone.
            if (e.ctrlKey || e.metaKey || e.shiftKey) return
            if (!current) tree.clicked.current = folder.path
            tree.setOpen(folder.path, !isOpen)
            tree.onNavigate()
          }}
          {...dragProps({ kind: 'folder', path: folder.path, parent: folder.parent })}
        >
          <FolderIcon open={isOpen} />
          {folder.name}
        </a>
      </div>
      {isOpen && <Contents folder={folder.path} tree={tree} />}
    </li>
  )
}

function DocNode({ doc }: { doc: DocumentInfo }) {
  return (
    <li>
      <div className="tree-row">
        <span className="chevron-space" />
        <a href={editHref(doc.id)} title={doc.fileName} {...dragProps({ kind: 'doc', id: doc.id, folder: doc.folder })}>
          <FileIcon extension={doc.extension} />
          {doc.name}
        </a>
      </div>
    </li>
  )
}
