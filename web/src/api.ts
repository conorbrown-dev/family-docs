export interface DocumentInfo {
  id: string
  name: string
  extension: string
  sizeBytes: number
  modifiedUtc: string
  versionCount: number
  /** Its folder, like "Finances/Taxes", or "" for the top of the library. */
  folder: string
  fileName: string
}

export interface FolderInfo {
  /** Like "Finances/Taxes". */
  path: string
  name: string
  /** The folder it's in, or "" for the top of the library. */
  parent: string
}

export interface DocumentVersion {
  versionId: string
  savedUtc: string
  sizeBytes: number
}

export interface EditorSetup {
  scriptUrl: string
  config: Record<string, unknown>
}

export interface Me {
  id: string
  name: string
}

export interface ImportResult {
  folder: string
  imported: number
  alreadyThere: number
  foldersMade: number
  skippedCount: number
  skipped: { path: string; reason: string }[]
}

export interface ImportJob {
  id: string
  status: 'running' | 'done' | 'failed'
  filesDone: number
  filesTotal: number
  result: ImportResult | null
  error: string | null
}

export type NewType = 'docx' | 'xlsx' | 'pptx'

async function check(response: Response): Promise<Response> {
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    try {
      const body = await response.json()
      if (body?.error) message = body.error
    } catch {
      // keep the status text
    }
    throw new Error(message)
  }
  return response
}

async function json<T>(response: Response): Promise<T> {
  return (await check(response)).json() as Promise<T>
}

const post = (url: string, body: unknown) =>
  fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })

const enc = encodeURIComponent

export const api = {
  me: () => fetch('/api/me').then(json<Me>),
  list: () => fetch('/api/documents').then(json<DocumentInfo[]>),
  get: (id: string) => fetch(`/api/documents/${enc(id)}`).then(json<DocumentInfo>),
  folders: () => fetch('/api/folders').then(json<FolderInfo[]>),
  createFolder: (parent: string, name: string) => post('/api/folders', { parent, name }).then(json<FolderInfo>),
  renameFolder: (path: string, name: string) => post('/api/folders/rename', { path, name }).then(json<FolderInfo>),
  moveFolder: (path: string, parent: string) => post('/api/folders/move', { path, parent }).then(json<FolderInfo>),
  deleteFolder: (path: string) => fetch(`/api/folders?path=${enc(path)}`, { method: 'DELETE' }).then(check),
  move: (id: string, folder: string) => post(`/api/documents/${enc(id)}/move`, { folder }).then(json<DocumentInfo>),
  versions: (id: string) => fetch(`/api/documents/${enc(id)}/versions`).then(json<DocumentVersion[]>),
  editor: (id: string) => fetch(`/api/documents/${enc(id)}/editor`).then(json<EditorSetup>),
  create: (name: string, type: NewType, folder: string) =>
    post('/api/documents/new', { name, type, folder }).then(json<DocumentInfo>),
  rename: (id: string, name: string) => post(`/api/documents/${enc(id)}/rename`, { name }).then(json<DocumentInfo>),
  archive: (id: string) => fetch(`/api/documents/${enc(id)}`, { method: 'DELETE' }).then(check),
  importGoogle: (zip: File, parent: string, name: string) =>
    fetch(`/api/import/google?parent=${enc(parent)}&name=${enc(name)}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/zip' },
      body: zip,
    }).then(json<ImportResult>),
  startUpload: () => fetch('/api/import/uploads', { method: 'POST' }).then(json<{ id: string }>),
  sendPiece: (id: string, offset: number, piece: Blob) =>
    fetch(`/api/import/uploads/${enc(id)}?offset=${offset}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/octet-stream' },
      body: piece,
    }).then(json<{ received: number }>),
  finishUpload: (id: string, parent: string, name: string) =>
    fetch(`/api/import/uploads/${enc(id)}/finish?parent=${enc(parent)}&name=${enc(name)}`, { method: 'POST' })
      .then(json<ImportJob>),
  importJob: (id: string) => fetch(`/api/import/jobs/${enc(id)}`).then(json<ImportJob>),
  downloadUrl: (id: string) => `/api/documents/${enc(id)}/download`,
  upload: (file: File, folder: string) => {
    const form = new FormData()
    form.append('folder', folder)
    form.append('file', file)
    return fetch('/api/documents', { method: 'POST', body: form }).then(json<DocumentInfo>)
  },
}
