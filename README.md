# Family Docs

Our family's own documents app, running at home on MIRIAM instead of Google Docs.
Files stay as ordinary .docx, .xlsx and .pptx files in one folder, and
[Euro-Office](https://github.com/Euro-Office/DocumentServer) (an open source fork of
ONLYOFFICE Docs) does the editing in the browser, on a computer or a phone.

## What works now

- List the documents in the library folder, newest first, with search.
- Upload documents (Word, Excel, PowerPoint, OpenDocument, PDF, text, CSV).
- Open a document in the Euro-Office editor and edit it.
- Every save keeps the previous copy in `.versions/<document>/`, so nothing is lost.
- Download any document.
- Check Cloudflare Access's signed token on each request, once it is set up
  (see [Sign-in check](#sign-in-check)).

## Not done yet

- Personal spaces, a shared Family folder and per-document sharing.
- Restoring an earlier version from the page, creating blank documents, renaming
  and deleting.
- Nightly backups (a copy at home plus an encrypted copy off-site) and a restore test.
- Importing from Google Takeout.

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

Set them in `appsettings.Local.json`, environment variables (`EuroOffice__PublicUrl`)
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

## License note

Euro-Office is AGPL-3.0. This app talks to it over its web API and doesn't include its
code. If we change Euro-Office itself (our fork), those changes stay under the AGPL.
