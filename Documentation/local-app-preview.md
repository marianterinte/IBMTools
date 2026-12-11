# DishRating app preview

Open **App preview** in the DishRating project. **Start from checkout** builds the configured local checkout. A merge confirmed from Prism's feature **Delivery** automatically queues a rebuild of React and the .NET API from GitHub `main`. **Restart from main** does the same on demand, including for earlier merges. Both views offer **View live** when the frontend and its proxied `/api/health` respond, and show the source revision when built from `main`. The link opens `http://127.0.0.1:5181/` in a new browser tab. **Stop preview** stops and removes only this project's preview pod. Preview container data is temporary; this is a demo environment, without hot reload.

## Workstation setup

Start the rootless `podman-machine-default` connection. The preview uses the installed .NET 10 SDK image and the existing DishRating Node image with the starter's locked dependencies preinstalled in `/starter/node_modules`. Obtain full image IDs using `podman --connection podman-machine-default image inspect IMAGE --format '{{.Id}}'`. Supply these settings before launching the packaged Prism app (or in its workstation configuration):

```powershell
$env:AppPreview__ProjectId = '<DishRating project GUID>'
$env:AppPreview__PodmanPath = (Get-Command podman.exe).Source
$env:AppPreview__Checkout = (Resolve-Path '../DishRatingCODE').Path
$env:AppPreview__DotNetImage = '<64-character local .NET SDK image ID>'
$env:AppPreview__NodeImage = '<64-character local DishRating Node image ID>'
```

Only this configured project has controls. Builds from `main` require the project and repository to match the configured `Bootstrap` delivery runner. Prism stages a fixed set of files from a verified GitHub revision without switching the local checkout. Both images are built offline before the running preview is stopped; if that build fails, the previous preview can remain online and is labeled accordingly. Runtime uses an internal network with no host source or credential mounts and publishes only port 5181 on loopback. If Podman is down, start the rootless machine and retry. A running pod remains observable if Prism restarts; opening the view never starts it. No database migration is required.

## Local API

`GET /api/v1/projects/{projectId}/app-preview` returns the observed state, available actions, source revision (if built from `main`), and the fixed app URL when ready. `POST` to `/start`, `/stop`, or `/restart` on that route accepts the corresponding operation (`202`). These requests inherit Prism's same-origin mutation and local project ownership checks. An unknown project returns `404`; unavailable database returns `503`; an unconfigured target or concurrent operation returns `409`. There are no caller-supplied URLs, commands or container arguments.

**Verified locally (2026-12-11):** the packaged Windows app started DishRating in rootless Podman, opened the live React page in a new tab and loaded the dish list through the .NET API. Stop removed the preview listener, and a second Start restored it. A different project had no controls, and a start request without the required Origin returned `403`. Release build and frontend lint/type/build passed.

**Verified locally — rebuild after PR #26:** **Restart from main** rebuilt both services from `631131b5043c`, the merge commit. **View live** in Delivery opened DishRating in a new tab, where the star-rating controls were visible. The restart endpoint rejected a request without Origin (`403`). The already-merged PR was used to verify the rebuild without creating another merge.
