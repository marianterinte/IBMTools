# DishRating app preview

Open **App preview** in the DishRating project. If Prism detects the existing Windows Podman machine is stopped, choose **Start Podman** and wait for the rootless connection to become available. This does not start or rebuild DishRating. Then choose **Start from checkout** to build the configured local checkout.

A merge confirmed from Prism's feature **Delivery** automatically queues a rebuild of React and the .NET API from GitHub `main`. **Restart from main** does the same on demand when Podman is reachable, including for earlier merges. Both views offer **View live** when the frontend and its proxied `/api/health` respond, and show the source revision when built from `main`. The link opens `http://127.0.0.1:5181/` in a new browser tab. **Stop preview** stops and removes only this project's preview pod; it leaves the shared Podman machine running. Preview container data is temporary; this is a demo environment, without hot reload.

## Workstation setup

Start the rootless `podman-machine-default` connection. The preview uses the installed .NET 10 SDK image and the existing DishRating Node image with the starter's locked dependencies preinstalled in `/starter/node_modules`. Obtain full image IDs using `podman --connection podman-machine-default image inspect IMAGE --format '{{.Id}}'`. Supply these settings before launching the packaged Prism app (or in its workstation configuration):

```powershell
$env:AppPreview__ProjectId = '<DishRating project GUID>'
$env:AppPreview__PodmanPath = (Get-Command podman.exe).Source
$env:AppPreview__Checkout = (Resolve-Path '../DishRatingCODE').Path
$env:AppPreview__DotNetImage = '<64-character local .NET SDK image ID>'
$env:AppPreview__NodeImage = '<64-character local DishRating Node image ID>'
```

Only this configured project has controls. Builds from `main` require the project and repository to match the configured `Bootstrap` delivery runner. Prism stages a fixed set of files from a verified GitHub revision without switching the local checkout. Both images are built offline before the running preview is stopped; if that build fails, the previous preview can remain online and is labeled accordingly. Runtime uses an internal network with no host source or credential mounts and publishes only port 5181 on loopback. Opening the page never starts the machine or the pod. A running pod remains observable if Prism restarts. No database migration is required.

If **Start Podman** is unavailable or fails, check the existing machine in Podman Desktop, or run these commands from PowerShell and use **Check status** in Prism. Run the start command only if the machine is stopped. The final command must return `true`; a running VM is not enough if the configured rootless connection is unreachable. Do not switch to the rootful connection or reinitialize the machine to recover this preview.

```powershell
podman machine inspect --format '{{.State}}' podman-machine-default
podman machine start podman-machine-default
podman --connection podman-machine-default info --format '{{.Host.Security.Rootless}}'
```

## Local API

`GET /api/v1/projects/{projectId}/app-preview` returns the observed state, available actions, source revision (if built from `main`), and the fixed app URL when ready. `POST` to `/podman/start`, `/start`, `/stop`, or `/restart` on that route accepts the corresponding operation (`202`). The Windows recovery action targets only the existing `podman-machine-default` and verifies its rootless connection; no machine stop, creation, or reconfiguration is exposed. These requests inherit Prism's same-origin mutation and local project ownership checks. An unknown project returns `404`; unavailable database returns `503`; an unconfigured target or concurrent operation returns `409`. There are no caller-supplied URLs, commands or container arguments.

**Verified locally (2026-12-11):** the packaged Windows app started DishRating in rootless Podman, opened the live React page in a new tab and loaded the dish list through the .NET API. Stop removed the preview listener, and a second Start restored it. A different project had no controls, and a start request without the required Origin returned `403`. Release build and frontend lint/type/build passed.

**Verified locally — rebuild after PR #26:** **Restart from main** rebuilt both services from `631131b5043c`, the merge commit. **View live** in Delivery opened DishRating in a new tab, where the star-rating controls were visible. The restart endpoint rejected a request without Origin (`403`). The already-merged PR was used to verify the rebuild without creating another merge.

**Verified locally (2026-12-14):** the packaged app detected the stopped Windows Podman machine. A machine-start request without Origin returned `403`; a same-origin request started the existing machine and its rootless connection became available. After removing a stale DishRating pod, checkout preview reached `Ready` (React HTTP `200`, proxied API health `ok`). Stopping the running preview closed port 5181 without stopping Podman; starting again restored both services. No GitHub `main` rebuild was run in this check.
