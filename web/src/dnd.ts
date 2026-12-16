import { useRef, useState, type DragEvent } from 'react'
import { canMove, type Library } from './library'

/** A document or folder being dragged from one place in the app to another. */
export type Dragged =
  | { kind: 'doc'; id: string; folder: string }
  | { kind: 'folder'; path: string; parent: string }

/** Files and folders dragged in from the computer. Folder paths are relative, parents first. */
export interface DroppedTree {
  folders: string[]
  files: { file: File; folder: string }[]
}

const TYPE = 'application/x-familydocs'

// A page can't read what's being dragged until it's dropped, so keep it here too.
let dragged: Dragged | null = null

export function dragProps(item: Dragged) {
  return {
    draggable: true,
    onDragStart: (e: DragEvent) => {
      dragged = item
      e.dataTransfer.effectAllowed = 'move'
      e.dataTransfer.setData(TYPE, item.kind)
    },
    onDragEnd: () => {
      dragged = null
    },
  }
}

export const hasFiles = (e: { dataTransfer: DataTransfer | null }) => e.dataTransfer?.types.includes('Files') ?? false

/**
 * Makes an element take drops for a folder ("" for the top). `onHover` runs after
 * the drag has rested on it for a moment.
 */
export function useDropTarget(folder: string, library: Library, onHover?: () => void) {
  const [over, setOver] = useState(false)
  // Entering a child leaves the parent, so count instead of switching on each event.
  const depth = useRef(0)
  const timer = useRef<number | undefined>(undefined)

  const accepts = (e: DragEvent) =>
    e.dataTransfer.types.includes(TYPE) ? dragged !== null && canMove(dragged, folder) : hasFiles(e)

  function reset() {
    depth.current = 0
    window.clearTimeout(timer.current)
    setOver(false)
  }

  return {
    over,
    drop: {
      onDragEnter: (e: DragEvent) => {
        if (!accepts(e)) return
        e.preventDefault()
        e.stopPropagation()
        if (depth.current++ === 0) {
          setOver(true)
          if (onHover) timer.current = window.setTimeout(onHover, 700)
        }
      },
      onDragOver: (e: DragEvent) => {
        // Stop here either way, so a folder that refuses doesn't pass the drop to the page behind it.
        e.stopPropagation()
        if (!accepts(e)) return
        e.preventDefault()
        e.dataTransfer.dropEffect = e.dataTransfer.types.includes(TYPE) ? 'move' : 'copy'
      },
      onDragLeave: () => {
        if (depth.current > 0 && --depth.current === 0) reset()
      },
      onDrop: (e: DragEvent) => {
        e.stopPropagation()
        e.preventDefault()
        reset()
        if (e.dataTransfer.types.includes(TYPE)) {
          if (dragged) void library.move(dragged, folder)
          dragged = null
        } else if (hasFiles(e)) {
          readDrop(e.dataTransfer)
            .then((tree) => library.upload(folder, tree))
            .catch(() => library.setError("Couldn't read what was dropped. Try the Upload button."))
        }
      },
    },
  }
}

/** Reads dropped files and folders. Hidden ones (names starting with a dot) are left behind. */
export async function readDrop(data: DataTransfer): Promise<DroppedTree> {
  // The browser empties the list after the drop event, so take everything before any waiting.
  const items = Array.from(data.items)
    .filter((i) => i.kind === 'file')
    .map((i) => ({ entry: i.webkitGetAsEntry?.() ?? null, file: i.getAsFile() }))

  const tree: DroppedTree = { folders: [], files: [] }

  async function walk(entry: FileSystemEntry, folder: string) {
    if (entry.name.startsWith('.')) return
    if (entry.isFile) {
      const file = await new Promise<File>((ok, fail) => (entry as FileSystemFileEntry).file(ok, fail))
      tree.files.push({ file, folder })
      return
    }
    const path = folder ? `${folder}/${entry.name}` : entry.name
    tree.folders.push(path)
    const reader = (entry as FileSystemDirectoryEntry).createReader()
    // A big folder comes in batches, ending with an empty one.
    for (;;) {
      const batch = await new Promise<FileSystemEntry[]>((ok, fail) => reader.readEntries(ok, fail))
      if (batch.length === 0) break
      for (const child of batch) await walk(child, path)
    }
  }

  for (const { entry, file } of items) {
    if (entry) await walk(entry, '')
    else if (file) tree.files.push({ file, folder: '' })
  }
  return tree
}
