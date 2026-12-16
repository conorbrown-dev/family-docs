// File-type icons in the style of an editor's file tree: a shape and a color for each kind.
// The colors are in index.css.

const family: Record<string, keyof typeof marks> = {
  docx: 'doc', doc: 'doc', odt: 'doc', rtf: 'doc',
  xlsx: 'sheet', xls: 'sheet', ods: 'sheet', csv: 'sheet',
  pptx: 'slides', ppt: 'slides', odp: 'slides',
  pdf: 'pdf', txt: 'text',
}

// What's drawn on the page, in a 24×24 box.
const marks = {
  doc: <path d="M8 12h8M8 15h8M8 18h5" />,
  sheet: <path d="M7.5 11.5h9v7h-9zM7.5 15h9M11 11.5v7" />,
  slides: <path d="M7.5 11.5h9V17h-9zM12 17v2.5M10 19.5h4" />,
  pdf: <path d="M7.5 18.5c2.5-1 4-4.500 4-7 0-1.500 1.500-1.500 1.500 0 0 2.500 1.500 4.500 3.500 5-2.500-.5-6 .5-9 2z" />,
  text: <path d="M8 12h8M8 15h5M8 18h7" />,
  other: null,
}

export function FileIcon({ extension }: { extension: string }) {
  return (
    <svg className={`icon ${extension}`} viewBox="0 0 24 24" aria-hidden="true">
      <path className="page-shape" d="M6 2.5h8.5L20 8v12a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 20V4.5a2 2 0 0 1 2-2z" />
      <path d="M14 3v5.5h5.5" />
      {marks[family[extension] ?? 'other']}
    </svg>
  )
}

export function FolderIcon({ open = false }: { open?: boolean }) {
  return (
    <svg className="icon folder" viewBox="0 0 24 24" aria-hidden="true">
      {open ? (
        <>
          <path d="M3 18V6a1.5 1.5 0 0 1 1.5-1.5H9l2 2.5h7.5A1.5 1.5 0 0 1 20 8.5V10" />
          <path className="page-shape" d="M3 19.5 6 10h16l-3 9.5z" />
        </>
      ) : (
        <path className="page-shape" d="M3 6a1.5 1.5 0 0 1 1.5-1.5H9l2 2.5h8.5A1.5 1.5 0 0 1 21 8.5V18a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 18z" />
      )}
    </svg>
  )
}
