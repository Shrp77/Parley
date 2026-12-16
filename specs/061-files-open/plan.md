# Plan: Files' Open shows the file in the browser (061)

Version 0.70.24 (patch: shipped behaviour changes, nothing breaking). Only `Parley.Web` changes.

1. `Pages/Projects/Files.cshtml`: each row's Open is a link. A `.md` or `.txt` file: the Document page, `data-body` its body,
   as a conversation's tile. An image: the image route (large when past the inline limit), `data-full`, `data-name`,
   `data-caption`, as a thumbnail. Both carry `data-open`, Files' Open handler with the page's `conversation` and
   `pageToken`, and `target="_blank"` for a browser with no script. The page includes `_Viewer` outside every form.
   Open the folder is drawn only when `OnThisMachine`.
2. `Pages/Projects/Files.cshtml.cs`: `OnThisMachine` from `FolderLimit.FromThisMachine`; `OnPostOpenAsync` and
   `OnPostFolderAsync` refuse any other browser with `OpensOnlyHere` before asking the broker anything.
3. `Pages/Conversations/_Viewer.cshtml`: the script's selectors are `a[data-full]` and `a[data-body]`. The image viewer gains
   a foot with Download (from `data-full`, named by `data-name`) and, for a browser on this machine, a hidden Open on this
   computer form with the antiforgery token, shown and aimed at `data-open` when the link has one. The file viewer's Open
   form is aimed at `data-open` the same way. A body that cannot be fetched opens a `_blank` link in a new tab.
4. `Pages/Conversations/Document.cshtml.cs`: `OnThisMachine` is `FolderLimit.FromThisMachine` instead of the broker's
   location, which also drops one broker read per viewer.
5. CSS: the image viewer is a column, so a tall image never pushes its buttons out of the box.
6. Docs: SPEC §9.5, docs/operating.md, docs/remote-access.md, docs/security.md, surfaces/web-console.md.
7. Added in review: `Pages/Conversations/_OpenHere.cshtml` draws Open on this computer in every view of the file viewer,
   so a file too large to show or one that could not be read can still be opened; the image route answers with
   `filename*` and the conversation thumbs carry `data-name`, so Download keeps the file's name; both viewer feet hide
   what is marked `hidden`.

Tests: FilesPageTests (each row's Open and its `data-open`; another device offered nothing and opening nothing),
PlacedTextInTheConversationTests (the viewer's Open by the browser's machine). Each guard broken on purpose fails its test.
