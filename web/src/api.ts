export interface DocumentInfo {
  id: string
  name: string
  extension: string
  sizeBytes: number
  modifiedUtc: string
  versionCount: number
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

async function json<T>(response: Response): Promise<T> {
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
  return response.json() as Promise<T>
}

const enc = encodeURIComponent

export const api = {
  me: () => fetch('/api/me').then(json<Me>),
  list: () => fetch('/api/documents').then(json<DocumentInfo[]>),
  versions: (id: string) => fetch(`/api/documents/${enc(id)}/versions`).then(json<DocumentVersion[]>),
  editor: (id: string) => fetch(`/api/documents/${enc(id)}/editor`).then(json<EditorSetup>),
  downloadUrl: (id: string) => `/api/documents/${enc(id)}/download`,
  upload: (file: File) => {
    const form = new FormData()
    form.append('file', file)
    return fetch('/api/documents', { method: 'POST', body: form }).then(json<DocumentInfo>)
  },
}
