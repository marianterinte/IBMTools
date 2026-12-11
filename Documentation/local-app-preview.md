# DishRating app preview

Open **App preview** in the DishRating project. **Start preview** builds the configured local checkout and starts React and the .NET API. **Open DishRating** appears after the frontend and its proxied `/api/health` respond. It opens `http://127.0.0.1:5181/` in a new browser tab. **Stop preview** stops and removes only this project's preview pod. Repeat Stop → Start to pick up checkout changes. Preview container data is temporary; this is a demo environment, without hot reload.

## Workstation setup

Start the rootless `podman-machine-default` connection. The preview uses the installed .NET 10 SDK image and the existing DishRating Node image with the starter's locked dependencies preinstalled in `/starter/node_modules`. Obtain full image IDs using `podman --connection podman-machine-default image inspect IMAGE --format '{{.Id}}'`. Supply these settings before launching the packaged Prism app (or in its workstation configuration):

```powershell
$env:AppPreview__ProjectId = '<DishRating project GUID>'
$env:AppPreview__PodmanPath = (Get-Command podman.exe).Source
$env:AppPreview__Checkout = (Resolve-Path '../DishRatingCODE').Path
$env:AppPreview__DotNetImage = '<64-character local .NET SDK image ID>'
$env:AppPreview__NodeImage = '<64-character local DishRating Node image ID>'
```

Only this configured project has controls. The profile stages a fixed set of DishRating files from the checkout, so the .NET/React source must match the supported layout and pre-provisioned dependencies. Builds are offline and run from copied files. Runtime uses an internal network with no host source or credential mounts and publishes only port 5181 on loopback. If Podman is down, start the rootless machine and select **Check status**. If startup fails, fix the local checkout, image or port issue and retry. A running pod remains observable if Prism restarts; opening the view never starts it. No database migration is required.

## Local API

`GET /api/v1/projects/{projectId}/app-preview` returns the observed state, available actions and the fixed app URL when ready. `POST` to `/start` or `/stop` on that route accepts the corresponding operation (`202`). These requests inherit Prism's same-origin mutation and local project ownership checks. An unknown project returns `404`; unavailable database returns `503`; an unconfigured project or concurrent operation returns `409`. There are no caller-supplied URLs, commands or container arguments.

**Verified locally (2026-12-11):** the packaged Windows app started DishRating in rootless Podman, opened the live React page in a new tab and loaded the dish list through the .NET API. Stop removed the preview listener, and a second Start restored it. A different project had no controls, and a start request without the required Origin returned `403`. Release build and frontend lint/type/build passed.
