# Core feature E2E tests

## Conflicte semantice și impact

Din rădăcina repo-ului, rulează `pwsh -NoProfile -File tools/e2e/run-business-rules.ps1`. Sunt necesare dependențele npm din `web` și `tools/e2e`, SDK-urile fixate, `dotnet tool restore`, Chrome, certificatul HTTPS local de încredere, Podman rootless pornit și imaginea locală `docker.io/library/postgres:17.9`. Porturile `5082` și `55440` trebuie să fie libere. Scriptul pornește o copie izolată a aplicației și un PostgreSQL temporar; nu modifică instanța demo și nu citește configurația ei locală.

Testul [business-rules](business-rules.test.mjs) parcurge în Chrome previzualizarea înaintea trimiterii, verifică respingerea citatelor inventate și a surselor depășite, apoi confirmă impactul unei decizii noi doar pe criteriul legat. Verifică aceeași stare în Team review și Ask Prism, păstrarea istoricului și o nouă aprobare după reverificare. Rularea include și regresia [team-v3](team-v3.test.mjs). Modelul este simulat: suita verifică integrarea și contractul, nu calitatea semantică live sau disponibilitatea MCP.

`npm ci` and `npm run test:core-features` in this directory run the Chrome suite for **Design feature** and **New feature**.

For desktop interaction regressions, build `web/dist` (`npm run build` in `web`), then run `npm run test:desktop` in this directory. This suite serves the compiled frontend and simulated API responses inside Chrome through Playwright. It needs Chrome and installed npm dependencies; it does not need a running Prism server, accounts, PostgreSQL or remote providers.

`npm run test:team-v3` uses the same disposable instance and `PRISM_CORE_*` variables. It covers Project Brain, a proposal saved as Developer, independent review and the two reporting roles. It creates fixture records and a reviewer account, and makes no provider writes. The authentication suite (`npm test`) also accepts `PRISM_E2E_DISPOSABLE=1` to target port `5082` instead of `5081`; provide that instance's `PRISM_E2E_*` values.

Run against a disposable Prism instance at `https://localhost:5082` with a dedicated PostgreSQL database and a fresh demo project. The host and packaged workspace origin must both use port `5082`. Provide `PRISM_CORE_PROJECT`, `PRISM_CORE_MANAGER` and `PRISM_CORE_DEVELOPER` for that project and its fixture accounts, and explicitly set `PRISM_CORE_DISPOSABLE=1`. Otherwise the suite skips.

Set `PRISM_CORE_LIVE=1` to also verify IBM specification, visual draft and code generation, the configured DishRating runner, and real Podman branch previews. Point `Bootstrap:FeatureRepositoryPath` and `AppPreview:Checkout` at a disposable DishRating checkout; the tested commits are written only there. Use an idle port `5182` for branch previews. These scenarios read the configured GitHub repo and send synthetic requests to the saved IBM model. The Figma and Penpot canvas create/recheck scenarios use browser fixtures. The tests never confirm publication or merge. After the run, stop the fixture instance, discard its database and checkout, and remove its preview pod, network, and built images if any remain.

For a fresh four-feature demo rehearsal, set `PRISM_CORE_DEMO_ONLY=1` and `PRISM_CORE_SMOKE_DEMO=1`. The rehearsal uses the existing Add Dish form as a control: the renamed button must still create a dish. `PRISM_CORE_DEMO_FEATURE` limits the rehearsal to a single named case. Set `PRISM_CORE_ARCHIVE_FIXTURES=1` only in the disposable workspace to start the sequence with an empty active register even after earlier tests. It archives every visible fixture record before running the sequence; the database is discarded afterward.

The live smoke cases each start from the reviewed GitHub `main`. For the cumulative regression, run from the root:

```powershell
pwsh -NoProfile -File tools/e2e/run-cumulative.ps1
```

This requires the workstation's pinned SDKs and offline Podman images (`.local/starter.settings.json`), installed npm dependencies in `web` and `tools/e2e`, a trusted local HTTPS certificate, PostgreSQL 17 binaries, and free ports 5082, 5182 and 55439. Chrome creates a new project, saves four separate briefs, links each to the preceding feature, queues real isolated Podman builds and checks the cumulative behavior on each tested SHA. The model replies and GitHub source transport are local fixtures; the test runner advances only a disposable local `main` via compare-and-swap, with no remote issue, PR, merge or Penpot canvas writes. The launcher also runs the existing non-live core, authentication and V3 team suites. It shuts down the temporary Prism and PostgreSQL after the run.

Use `-RegressionOnly` to run the core, authentication and team suites without the four cumulative builds. The brief publication regression simulates the GitHub OAuth return and checks that Prism reopens the same review without submitting it. It does not verify a real GitHub grant.

The combined local run passed 13 checks with no failures; 2 live IBM scenarios were skipped. The cumulative catalog exercised heading → search → empty state → result count and verified each preview against the corresponding tested commit. It also checked that a project without a runner can verify its default `trunk` through the GitHub metadata fixture. In the same Ask Prism session, a manual criterion is first missing, then passed on SHA A, then missing again after Team review refreshes the PR to SHA B. The final question follows a browser reload and retains the feature and the historical evidence on SHA A. The chat uses factual mode without IBM; GitHub PR and CI responses are fixtures.
