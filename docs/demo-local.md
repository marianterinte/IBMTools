# Pornire manuală — demo local Prism, Penpot, Figma, Grafana și DishRating

## Pornire cu o singură comandă

**Fără cale sau argumente la pornire:** deschide [starter.bat](../starter.bat) din Explorer sau, dacă ai deschis folderul `IBMTools` în VS Code, alege **Tasks: Run Task → Prism: Start local demo**. Pentru comanda scurtă **`starter`** din orice terminal, inclusiv din folderul părinte, execută o singură dată [infra/install-starter.ps1](../infra/install-starter.ps1) (în VS Code, poți folosi taskul **Prism: Register starter command**). Instalatorul detectează checkout-ul din locația sa și înregistrează comanda în PATH-ul utilizatorului. Repornește editorul dacă era deja deschis și a păstrat PATH-ul vechi. Dacă muți clona sau alegi alta, rulează din nou instalatorul din clona respectivă.

Pe stațiile unde este activată opțiunea `-PowerShellStart` a instalatorului, tastează **`start`** fără argumente din checkout sau din folderul părinte. [Scurtătura](../infra/starter-shell.ps1) se încarcă în terminalele PowerShell noi. În alte foldere sau când dai argumente, `start` continuă să lanseze `Start-Process`.

Lansatorul pornește din folderul unde se află el, nu din folderul terminalului. Verifică PostgreSQL, pornește Podman rootless, Penpot și Penpot MCP, Grafana, Grafana MCP și Loki, apoi Prism (API + frontend React în același pachet HTTPS) și preview-ul DishRating. Nu este necesar Vite. Browserul se deschide la [Prism](https://localhost:5081/projects) după ce API-ul și frontendul răspund.

Starterul construiește din checkout-ul detectat. Refolosește instanța sănătoasă pe care a pornit-o dacă revizia Git este aceeași, sursele de build nu au modificări locale și modul pornit este suficient. O instanță sănătoasă pornită din altă parte nu este înlocuită automat, iar revizia ei nu este verificată. `-NoBrowser`, `-PrismOnly` și `-Restart` sunt opționale; `-Restart` forțează reconstruirea chiar pe aceeași revizie, dar nu oprește un proces lansat din altă parte.

**Configurare o singură dată pe stație:**

- Folosește PowerShell 7.4+, SDK-urile din [runbook-ul Windows](operare-windows.md), PostgreSQL dedicat și un certificat HTTPS local de încredere. SDK-urile portabile pot fi în `.tools` sau `.local/toolchains`.
- Furnizează `ConnectionStrings__DevPrism` privat în mediul procesului sau prin `.local/starter.credentials.ps1`. Scriptul local citește stocul de credențiale al stației și returnează un hashtable cu variabilele pentru procesul Prism, fără să le scrie în consolă ori în fișiere versionate. Dacă stația folosește deja `.local/start-bootstrap-preview.ps1`, starterul îl poate folosi în continuare și îi alege automat pachetul.
- Păstrează setările `AppPreview`, `Monitoring`, `Bootstrap` și `DemoReset` în `.local/starter.settings.json` (poți prelua setările din `appsettings.Production.json` al pachetului demo existent). Căile relative pentru preview, clonele runnerului și executabile se rezolvă față de rădăcina `IBMTools`. Git și Podman pot fi detectate din PATH. Dacă niciun checkout de preview nu este configurat, Starter caută doar `.local/DishRatingStarterDemo` și `../DishRatingCODE` și îl alege dacă există o singură variantă validă. Pentru o cale absolută veche, încearcă doar locația cunoscută cu același nume. Nu clonează repo-uri și nu alege automat o clonă de scriere pentru runner.
- Pentru PostgreSQL ca serviciu Windows, `Starter:PostgresService` poate indica numele serviciului; contul trebuie să aibă permisiunea de a-l porni dacă serverul nu rulează. Configurează `Starter:PostgresHost` (loopback) și `Starter:PostgresPort` pentru ca `starter` să refolosească serverul dacă `pg_isready.exe` îl confirmă, chiar când serviciul Windows apare oprit. Dacă utilitarul nu e în PATH, indică ruta lui absolută în `Starter:PostgresReadyPath`. `-UseRunningPostgres` permite și ocolirea explicită a pornirii serviciului. În ambele cazuri, Prism verifică accesul la baza configurată.
- Aplică migrările conform [runbook-ului Windows](operare-windows.md). Upgrade-ul aditiv la pornire este opțional și cere configurarea țintei exacte în secțiunea `Database`, după backup. Figma Desktop rămâne opțional. Pentru salvarea directă în fișierul implicit Penpot este suficient contul cu drept de editare; pluginul se conectează când folosești fluxul MCP din editor.

`starter` și `stopper` afișează stări numerotate: verde pentru pornire sau oprire confirmată, cyan pentru servicii deja active ori lăsate în starea existentă, galben pentru probleme parțiale și roșu pentru erori care opresc comanda. Detaliile tehnice ale ultimei rulări rămân în `.local/starter.log` sau `.local/stopper.log`, alături de logurile separate ale serviciilor.

La pornire, codul de ieșire este `0` când verificările au trecut, `1` dacă Prism nu a pornit și `2` dacă Prism a pornit, dar o componentă demo nu a fost disponibilă.

**Verificare pe Windows — 22 decembrie 2026:** `starter` a pornit din folderul părinte, fără argumente. Au răspuns API-ul Prism cu `database: ready`, frontendul publicat, Penpot, manifestul Penpot MCP, Grafana, Grafana MCP, Loki și DishRating. [Testul izolat de portabilitate](../tools/e2e/test-starter-paths.ps1) verifică și un checkout mutat, o cale cu spații și lansarea din afara checkout-ului, fără să pornească servicii.

## Pornire manuală

Rulează comenzile din rădăcina `IBMTools`, în PowerShell 7 (`pwsh`). Pe stația unde PowerShell 7 este portabil, îl poți lansa din Windows PowerShell cu `& .\.tools\powershell-7.7.1\pwsh.exe`. Podman trebuie instalat, iar mașina `podman-machine-default` trebuie să existe deja.

| Serviciu | Cum confirmi că este gata |
|---|---|
| PostgreSQL dedicat Prism | Conexiunea configurată este disponibilă, iar Prism raportează `database: ready`. Refolosește baza și credentialul deja configurate pe stație. |
| Prism (BE + FE) | [Workspace HTTPS](https://localhost:5081) servește frontendul React compilat și API-ul .NET; [health](https://localhost:5081/api/v1/health) trebuie să raporteze `database: ready`. Nu este necesar Vite. |
| Penpot 2.20.0 | [Editor local](http://127.0.0.1:9001/) și răspuns `200` de la API-ul Penpot, fără token (comanda de mai jos). Primele migrări pot întârzia răspunsul API-ului față de încărcarea paginii. |
| Penpot MCP | [Manifestul pluginului](http://localhost:4400/manifest.json) răspunde `200`; separat, **Design feature → Check Penpot destination** confirmă fișierul și pagina doar după conectarea pluginului în editor. |
| Figma Desktop MCP (când este cerut) | **Connectivity → Global → Figma → Check Desktop connection** confirmă că endpointul local de pe portul `3845` anunță tool-ul `get_design_context`. Nu confirmă accesul la un frame. |
| Grafana | [Interfață locală](http://127.0.0.1:3000/) · [health](http://127.0.0.1:3000/api/health), cu `database: ok`. |
| Grafana MCP și Loki | [MCP health](http://127.0.0.1:8000/healthz) și [Loki readiness](http://127.0.0.1:3100/ready) răspund `200`. În **Monitoring → Check recent errors**, o citire reușită poate returna și zero erori. |
| DishRating | [Preview](http://127.0.0.1:5181/) · [health](http://127.0.0.1:5181/api/health), dacă profilul **App preview** este configurat. |

## 1. Pornește Podman, Penpot și Grafana

```powershell
podman.exe machine inspect --format '{{.State}}' podman-machine-default
# Doar dacă starea este stopped:
# podman.exe machine start podman-machine-default
podman.exe --connection podman-machine-default info --format '{{.Host.Security.Rootless}}'

.\infra\penpot-local.ps1 -Action Start
.\infra\penpot-local.ps1 -Action Status
Invoke-WebRequest 'http://127.0.0.1:9001/api/rpc/command/get-profile' `
    -Method Post -ContentType 'application/json' -Body '{}' -TimeoutSec 5 |
    Select-Object StatusCode
```

`info` trebuie să întoarcă `true`. La prima pornire, scriptul descarcă imaginile Penpot (frontend, backend, exporter), PostgreSQL 15 și Valkey. La următoarele porniri reutilizează imaginile, containerele și volumele. Numai interfața Penpot se publică pe `127.0.0.1:9001`; baza Penpot este separată de baza Prism. Păstrează fișierul privat `.local/penpot/.env` împreună cu volumele din Podman. Dacă portul e ocupat de altă aplicație, identifică întâi procesul; nu schimba portul Penpot fără să actualizezi integrarea Prism.

**Grafana, Grafana MCP și Loki fac parte din pornirea standard.** Dacă toate cele trei servicii sunt sănătoase, lasă-le pornite. Altfel, folosește ID-ul proiectului demo din configurația locală (`Monitoring:ProjectId`, același ca `AppPreview:ProjectId`), nu un GUID copiat de pe altă stație:

```powershell
$monitoringProjectId = [guid](Read-Host 'ID-ul proiectului demo din configuratia locala')
.\infra\grafana-local.ps1 -Action Start -MonitoringProjectId $monitoringProjectId
```

Pe o stație fără profil Monitoring, pornește Grafana și MCP cu `-Action Start` și verifică-le separat. Consultă [Grafana local și MCP](monitoring.md) pentru configurarea inițială a contului și tokenului. La repornire, Prism refolosește tokenul deja salvat.

## 2. Pornește Prism

1. Dacă `/api/v1/health` răspunde `ready` și pachetul este cel dorit, refolosește procesul. Pentru o revizie nouă, construiește frontendul și publică backendul în același pachet; `Ctrl+F5` nu înlocuiește un build deja servit. Vezi [build, publicare și migrări](operare-windows.md).
2. Verifică baza dedicată definită de profilul stației. Refolosește lansatorul privat, dacă este provisionat; altfel urmează [pornirea pachetului și verificarea readiness](operare-windows.md#3-pornește-și-verifică) pentru PostgreSQL nativ sau Neon. La actualizarea pachetului păstrează o copie a celui anterior și setările private de stație (`Bootstrap`, `AppPreview`, `Monitoring`, `DemoReset`). Aplică migrările necesare pe baza dedicată înainte de a folosi buildul nou.
3. Confirmă `Invoke-RestMethod 'https://localhost:5081/api/v1/health'` și deschide workspace-ul HTTPS. La prima instalare, [provisionează conturile](demo-echipa.md#1-provisionarea-conturilor) după ce schema este la zi. Apoi intră ca Manager și deschide proiectul DishRating.

## 3. Pornește preview-ul DishRating

În proiectul DishRating, alege **App preview → Start from checkout** pentru a rula codul din clona acestei stații. Dacă starea arată un preview vechi oprit sau indisponibil și UI oferă **Stop preview**, oprește preview-ul dedicat din Prism, apoi pornește-l din checkout. Confirmă **Ready** și verifică `Invoke-RestMethod 'http://127.0.0.1:5181/api/health'`. **Ready** confirmă că aplicația răspunde, nu că este la zi cu GitHub. Pentru schimbări integrate deja în `main`, alege explicit **Restart from main** și verifică SHA-ul afișat. Rebuild-ul folosește GitHub și Podman, fără IBM. Dacă nu sunt disponibile controalele, verifică [profilul App preview](operare-windows.md#runnerul-și-preview-ul-dishrating).

## 4. Conectează Penpot din Prism — o singură dată, ca operator

1. Deschide [Penpot](http://127.0.0.1:9001/) și creează-ți contul local sau autentifică-te.
2. În Penpot, mergi la **Your account → Integrations → Personal access tokens** și generează un token pentru Prism.
3. În Prism deschide [Connectivity → Global → Penpot](https://localhost:5081/settings/mcp?provider=penpot), alege **Conectează Penpot** și folosește **Salvează și conectează**. Introdu tokenul direct în formular.
4. Pentru a verifica metadatele unui fișier prin API, salvează adresa completă din editor, inclusiv ID-ul echipei, în **Connectivity → This project → Penpot** și apasă **Verifică fișierul**. Acest link salvat nu este necesar pentru alegerea destinației din plugin.

După un restart obișnuit, verifică starea înainte să generezi alt token. Integrarea folosește API-ul Penpot pentru citire.

Pentru citirea și scrierea pe canvas, pornește separat `./infra/penpot-mcp-local.ps1` și lasă-l în execuție. În fișierul de demo, deschide **Plugins (Ctrl+Alt+P)** și instalează `http://localhost:4400/manifest.json`. La **Penpot MCP Plugin**, alege **Open → Connect MCP Server**. Lasă conectat doar tabul țintă și revino în **Design feature** ca să vezi destinația detectată. Un PAT salvat nu conectează editorul la MCP. [Fluxul Penpot MCP](design.md) descrie aprobarea scrierii și folosirea frame-ului la implementare.

## 5. Pornește și verifică Figma Desktop — când este cerut

1. Deschide aplicația **Figma Desktop** și un fișier Figma Design la care ai acces. În **Dev Mode**, verifică dacă serverul Desktop MCP este deja activ; dacă nu, activează-l din secțiunea MCP din panoul de inspecție. Lasă editorul deschis.
2. În Prism, deschide **Connectivity → Global → Figma** și apasă **Check Desktop connection**. `Connected` confirmă descoperirea tool-ului local, fără a-l invoca. O cerere HTTP GET simplă către portul `3845` nu este o probă MCP; verificarea folosește inițializarea și listarea tool-urilor.
3. Pentru citirea unui frame, verifică separat un link cu `node-id` prin [Figma Remote MCP sau Figma REST](conectivitate.md#configurează-și-verifică). Figma Remote MCP este un serviciu găzduit de Figma, nu un proces pornit împreună cu Prism. Nu reconecta conturi, nu genera tokenuri și nu efectua citiri de frame doar pentru a confirma pornirea.

## Verificare locală — 16 decembrie 2026

- **Prism, build `b3502ad`:** build .NET Release, lint și build React cu versiunile fixate. După backup-ul bazei Neon, upgrade-ul la pornire a aplicat două migrări, ultima fiind `20261216081310_ProjectCodeAndCandidates`. `/api/v1/health` a răspuns `200` cu `database: ready`, iar Chrome a afișat formularul de autentificare din frontendul publicat.
- **Penpot și Figma:** API-ul Penpot și manifestul pluginului MCP au răspuns `200`. Figma Desktop MCP a răspuns la inițializare și la listarea tool-urilor, inclusiv `get_design_context`. Nu au fost testate destinația canvas Penpot, accesul la un frame Figma, Figma Remote MCP sau Figma REST.
- **Grafana și DishRating:** health pentru Grafana, Grafana MCP și Loki a răspuns `200`. Preview-ul DishRating existent a fost repornit fără rebuild; pagina și `/api/health` au răspuns `200`. Proba nu a declanșat o eroare demo, nu a verificat citirea autentificată a logurilor și nu a modificat designuri sau repo-ul GitHub.

## Reset între demonstrații

Resetul se face separat de pornire: **Delivery settings → Demo reset**. Consultă [resetul DishRating](operare-windows.md#demo-reset) pentru alegerea între curățarea locală și curățarea GitHub + Prism, configurarea revenirii la homepage-ul starterului și testul E2E. Dacă resetul programează rebuild-ul, verifică în **App preview** commitul rulat și apoi deschide homepage-ul.

## Oprire

Rulează **`stopper`** din orice folder după înregistrarea comenzilor prin `infra/install-starter.ps1`, sau **`stopper.bat`** din checkout. `Ctrl+C` întrerupe lansatorul, dar serviciile continuă să ruleze până la oprirea lor separată.

`stopper` oprește Prism și Penpot MCP pornite de lansator, containerele dedicate Penpot, Grafana, Grafana MCP și Loki, plus preview-ul DishRating configurat. Volumele și fișierele rămân pe disc, iar mașina Podman rămâne disponibilă altor aplicații. PostgreSQL preexistent rămâne pornit; dacă `starter` a pornit serviciul Windows, `stopper` îl oprește cu permisiunile contului curent. `stopper -PrismOnly` omite componentele opționale.
