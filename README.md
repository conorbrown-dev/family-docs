# Family Docs

Our family's own documents app, running at home on MIRIAM instead of Google Docs.
Files stay as ordinary .docx, .xlsx and .pptx files in one folder, and
[Euro-Office](https://github.com/Euro-Office/DocumentServer) (an open source fork of
ONLYOFFICE Docs) does the editing in the browser, on a computer or a phone.

## What works now

- A sidebar with folders that expand to show what's in them.
- Drag documents and folders onto a folder to move them, or drag files and whole
  folders in from the computer to upload them. Nothing already there is replaced.
  Dragging needs a mouse; on a phone, use *Move to…* and *Upload*.
- Folders: make them, put folders inside folders, rename them, move them, and remove
  empty ones (see [Folders](#folders)).
- Browse the library folder by folder, newest documents first, with a search that
  looks in every folder.
- Upload documents (Word, Excel, PowerPoint, OpenDocument, PDF, text, CSV) into the
  folder you're looking at.
- Move a document to another folder; its earlier versions go with it.
- Open a document in the Euro-Office editor and edit it.
- Make a blank document, spreadsheet or slides.
- Rename a document; its earlier versions go with it.
- Archive a document (see [Archived documents](#archived-documents)).
- Every save keeps the previous copy in `.versions/<folders>/<document>/`, so nothing is lost.
- Download any document.
- Check Cloudflare Access's signed token on each request, once it is set up
  (see [Sign-in check](#sign-in-check)).

## Not done yet

- Importing straight from Google Drive with a Google sign-in (for now, import a Takeout or Drive download zip).
- Personal spaces, a shared Family folder and per-document sharing.
- Restoring an earlier version or an archived document from the page, and deleting
  for good.
- Sending the encrypted off-site copy to Cloudflare R2 automatically, and a notice
  when a backup fails. See [Backups](#backups).

## Folders

Folders are ordinary folders inside the library folder, so `E:\FamilyDocs\Finances\Taxes`
is the Finances › Taxes folder on the page. Folders made in File Explorer show up too.
Anything whose name starts with a dot is hidden, at any depth.

- A document's id is its folders and file name joined by `|`, like
  `Finances|Taxes|Return.xlsx`, since no Windows name can hold `|`. Folder paths in the
  API use `/`, like `Finances/Taxes`.
- Earlier versions follow the same folders under `.versions`, so moving or renaming a
  document or a folder moves its versions too.
- A folder can only be removed when nothing at all is in it, hidden files included, so
  removing a folder never deletes a document.
- A folder name can't end in a document type (like `.docx`), a dot or a space, and the
  names Windows reserves (`CON`, `NUL` and so on) are refused.
- A document can't be moved, and a folder holding one can't be renamed or moved, while
  someone has that document open.

API: `GET /api/folders`; `POST /api/folders` with `{ parent, name }`;
`POST /api/folders/rename` with `{ path, name }`; `POST /api/folders/move` with
`{ path, parent }`; `DELETE /api/folders?path=…`; `POST /api/documents/{id}/move` with
`{ folder }`. New and uploaded documents take an optional `folder`.

## Importing from Google

New → **Import from Google…** brings Google Docs, Sheets and Slides in as Word, Excel and PowerPoint files,
keeping Drive's folders. Nothing in Google changes.

1. Get a zip from Google, either way:
   - **Everything:** at takeout.google.com, choose *Deselect all*, tick only **Drive**, open *Multiple formats*
     and pick DOCX for Documents, XLSX for Spreadsheets and PPTX for Presentations. Pick the 50 GB zip size so
     there are as few zips as possible. Google emails the download links when it's ready.
   - **One folder:** in Drive, right-click a folder and choose *Download*. Drive converts the Google files for you.
2. In Family Docs, open the folder to import into, choose New → Import from Google…, give the import a folder
   name (default *From Google*) and pick the zip. Repeat with the same folder name for each zip of a Takeout.

How it behaves:

- Drive's folders become Family Docs folders inside the import folder. "Takeout/Drive" and "My Drive" are dropped.
- A file that's already there with the same name is left alone, so a zip can be imported twice safely.
- Only Word, Excel, PowerPoint and OpenDocument files come in. Photos, PDFs and other files are skipped and listed.
- Names are made safe for Windows (`What now?` becomes `What now_`).
- The page sends the zip in 50 MB pieces, because Cloudflare takes at most 100 MB in one request, and the import
  then runs on the server while the page shows progress. Leftover pieces in `.import` are removed after a day.
- Limits: 500 MB per file, 50 GB and 100,000 entries per zip.

The API also takes a whole zip in one request (`POST /api/import/google?parent=&name=`), for scripts on the home
computer itself.

## Archived documents

Archiving takes a document off the list without deleting it. It moves to
`.archive/<date-time>/` in the library folder (the time is UTC), inside the same folders it
was in, with its earlier versions in `.versions/<folders>/<document>/` beside it. To bring
it back, move the file to its folder in the library, and its versions folder to the same
place under the library's `.versions`. Backups include the archive.

A document can't be renamed or archived while someone has it open, so that their save
still has somewhere to go. The app learns this from Euro-Office and forgets it on restart,
so don't restart it for this while anyone is editing.

## How it fits together

```
browser ──► Family Docs (ASP.NET Core API + React page)  ── 127.0.0.1:5080
   │                 ▲   │
   │      callback   │   │ signed file link
   ▼                 │   ▼
Euro-Office Document Server (Docker)                     ── 127.0.0.1:8080
```

1. The page asks the API for an editor config. The API signs it with the same
   secret as the euro-office container (`JWT_SECRET`).
2. The browser loads `api.js` from Euro-Office and opens the editor.
3. Euro-Office downloads the file from the API through a signed link that expires.
4. When someone saves or closes, Euro-Office calls the API back with a signed token.
   The API checks it, downloads the new file from Euro-Office only, keeps the old
   copy and saves the new one.

Everything the app knows about the editor is behind `IEditorService`
(`src/FamilyDocs.Api/Editor`). Storage is behind `IDocumentStore`
(`src/FamilyDocs.Api/Storage`). Swapping in Collabora or another store means a new
class, not a rewrite.

## Running it on MIRIAM

Euro-Office should already be running as the `euro-office` container on
`127.0.0.1:8080` with `JWT_ENABLED=true`.

Euro-Office refuses to download files from private network addresses unless told
otherwise, and `host.docker.internal` is one. If the editor says it couldn't download
the document, recreate the container with `-e ALLOW_PRIVATE_IP_ADDRESS=true` added to
its other settings.

### With Docker (simplest)

```powershell
copy .env.example .env
notepad .env        # paste the JWT secret and pick the data folder, e.g. E:\FamilyDocs
                    # save it as plain UTF-8 without a BOM, or Docker misreads the first line
docker compose up -d --build
```

Then open http://127.0.0.1:5080.

### For development

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Node 22.

```powershell
# API on http://127.0.0.1:5080
$env:EuroOffice__JwtSecretFile = "$HOME\.euro-office-test\jwt_secret.txt"
$env:Storage__Root = "E:\FamilyDocs"
dotnet run --project src/FamilyDocs.Api

# Web page with live reload on http://127.0.0.1:5174
cd web
npm install
npm run dev
```

The dev page uses port 5174, not Vite's usual 5173, because 5173 is already in use
on MIRIAM.

### Settings

| Setting | What it is | Default |
| --- | --- | --- |
| `Storage:Root` | Folder holding the documents | `data` |
| `EuroOffice:JwtSecret` / `EuroOffice:JwtSecretFile` | The euro-office `JWT_SECRET`, or a file holding it | none (required) |
| `EuroOffice:PublicUrl` | Where browsers load the editor | `http://127.0.0.1:8080` |
| `EuroOffice:InternalUrl` | Where the app downloads saved files from Euro-Office | `http://127.0.0.1:8080` |
| `EuroOffice:AppUrlForEditor` | Where Euro-Office reaches the app | `http://host.docker.internal:5080` |
| `CloudflareAccess:TeamDomain` | The Access team domain, e.g. `yourteam.cloudflareaccess.com` (`CF_ACCESS_TEAM_DOMAIN` in `.env`) | empty |
| `CloudflareAccess:Audience` | The Access application's Audience (AUD) tag (`CF_ACCESS_AUDIENCE` in `.env`) | empty |

Set them with environment variables (`EuroOffice__PublicUrl`)
or `.env` for Docker. Never commit the secret.

## Sign-in check

Set both `CloudflareAccess` settings **before** putting the app on the tunnel. In the
Cloudflare Zero Trust dashboard, the team domain is under the team's settings and the
Audience (AUD) tag is on the Access application's overview.

With both set, every request except the two below needs a `Cf-Access-Jwt-Assertion`
header that is signed by the team's keys (read from
`https://<team domain>/cdn-cgi/access/certs`), issued by that team, meant for that
application and not expired. Anything else gets `401`. The family member's name comes
from the email in that token. This includes opening http://127.0.0.1:5080 directly on
MIRIAM: go through the Access address instead. The app needs to reach Cloudflare to
fetch the keys, and refuses everyone until it has them.

With both empty, there is no sign-in check, everyone on MIRIAM is "Family", and
requests that arrive through Cloudflare get `403`. Setting only one stops the app at
startup.

`/editor-files` and `/editor-callback` never need an Access token. Euro-Office calls
them directly, and each checks its own signature (the expiring file link and the
`JWT_SECRET` token). Keep `EuroOffice:AppUrlForEditor` pointing at the app directly,
not at the Access address.

## Tests

```powershell
dotnet test
```

## Backups

The library in `E:\FamilyDocs`, including the previous versions in `.versions`, is backed
up by the scripts in `scripts`. They only read the library. They run in Windows
PowerShell 5.1, from the repository folder.

### Home copy

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Backup-FamilyDocs.ps1
```

Each run makes a new folder `M:\Backups\FamilyDocs\snapshots\<date-time>` with the files
under `files\` and a `manifest.csv` listing every file's size and SHA-256. The files are
ordinary copies you can open directly. `backup.log` next to `snapshots` records each run,
and the script exits with code 1 if it fails. A folder ending in `.partial` is from a
failed run.

- M: is a separate disk but in the same PC, so this copy doesn't protect against theft,
  fire or anything that damages the whole machine.
- Every run is a full copy and nothing is removed. Delete old snapshot folders by hand
  if they grow too large.
- The home copy is not encrypted.
- `.env` and the Euro-Office secret are not backed up.

Use `-Source` and `-Destination` for other folders.

### Nightly run

The Windows scheduled task `Family Docs Backup` makes the home copy at 2:00 AM every day.
It runs only while its user is signed in to Windows; a missed run happens later, once it
can. It runs a copy of the scripts in `C:\Users\carll\family-docs-backup`, so that
switching branches here doesn't affect it. After changing `Backup-FamilyDocs.ps1` or
`FamilyDocsBackup.Common.ps1`, copy both there again. Nothing sends a notice when it
fails: check `M:\Backups\FamilyDocs\backup.log` or the task's last result.

### Restore test

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Test-FamilyDocsRestore.ps1
```

This restores the newest snapshot into a new folder under `%TEMP%`, checks every file
against the SHA-256 in the manifest, and says how the live library differs from the
backup. It ends with `RESTORE TEST PASSED` or `FAILED` (exit code 1). `-ScratchPath`
picks another folder, which must be empty. The restored copy is left there; delete it
when you're done.

### Getting files back

Copy what you need out of a snapshot's `files` folder. To recover the whole library,
restore into a new, empty folder, check it, and then point `FAMILY_DOCS_DATA` in `.env`
at that folder. Don't copy over the old library.

### Encrypted off-site copy

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-FamilyDocsOffsiteArchive.ps1
```

This packs the newest snapshot into `M:\Backups\FamilyDocs\offsite\FamilyDocs-<date-time>.7z`,
encrypted with AES-256 (file names too) using 7-Zip. It asks for a password twice, to
encrypt and then to test. Keep the password somewhere safe away from this PC: without it
the archive can't be opened.

The script uploads nothing. The off-site copies go by hand into the `family-docs-backup`
bucket in Cloudflare R2: upload the `.7z` file from the R2 page of the Cloudflare
dashboard. The nightly task doesn't do this, so repeat it after important changes. To
check an upload, download the file again and test it as below.

To test restoring an archive (7-Zip asks for the password):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Test-FamilyDocsRestore.ps1 -Archive M:\Backups\FamilyDocs\offsite\FamilyDocs-<date-time>.7z
```

## License note

Euro-Office is AGPL-3.0. This app talks to it over its web API and doesn't include its
code. If we change Euro-Office itself (our fork), those changes stay under the AGPL.
