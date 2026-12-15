# Pornire manuală — demo local Prism, Penpot și DishRating

Rulează comenzile din rădăcina `IBMTools`, în PowerShell 7 (`pwsh`). Pe stația unde PowerShell 7 este portabil, îl poți lansa din Windows PowerShell cu `& .\.tools\powershell-7.7.1\pwsh.exe`. Podman trebuie instalat, iar mașina `podman-machine-default` trebuie să existe deja.

| Serviciu | Cum confirmi că este gata |
|---|---|
| PostgreSQL dedicat Prism | Conexiunea configurată este disponibilă, iar Prism raportează `database: ready`. Refolosește baza și credentialul deja configurate pe stație. |
| Prism | [Workspace HTTPS](https://localhost:5081) · [health](https://localhost:5081/api/v1/health). |
| Penpot 2.20.0 | [Editor local](http://127.0.0.1:9001/) și răspuns `200` de la API-ul Penpot, fără token (comanda de mai jos). Primele migrări pot întârzia răspunsul API-ului față de încărcarea paginii. |
| Penpot MCP | [Manifestul pluginului](http://localhost:4400/manifest.json) răspunde `200`; în **Design feature → Check Penpot destination** apare fișierul și pagina după conectarea pluginului. |
| DishRating | [Preview](http://127.0.0.1:5181/) · [health](http://127.0.0.1:5181/api/health), dacă profilul **App preview** este configurat. |

## 1. Pornește Podman și Penpot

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

## 2. Pornește Prism

1. Dacă `/api/v1/health` răspunde `ready` și pachetul este cel dorit, refolosește procesul.
2. Altfel, verifică PostgreSQL și pornește pachetul cu lansatorul privat al stației. Cu PostgreSQL nativ, setează `$env:DOTNET_ENVIRONMENT = 'Production'` și rulează `& .\.local\start-bootstrap-preview.ps1 -Publish '<numele-directorului-din-.local>'`, dacă lansatorul există. Pe această stație, pachetul verificat la instalarea Penpot este `publish-dev-14b8650`. La un rebuild, folosește pachetul nou și păstrează profilul privat `AppPreview` din `appsettings.Production.json`. Pentru Neon, folosește lansatorul dedicat al stației, dacă este provisionat. Pentru build și configurare de la zero, vezi [Pornire și operare](05-pornire-si-operare.md#1-construiește-pachetul).
3. Confirmă `Invoke-RestMethod 'https://localhost:5081/api/v1/health'`. Pe buildul cu autentificare, [provisionează conturile](09-demo-echipa.md#1-provisionarea-conturilor) la prima instalare, apoi intră ca manager și deschide proiectul DishRating.

## 3. Pornește preview-ul DishRating

În proiectul DishRating, alege **App preview → Start from checkout**. Dacă starea arată un preview vechi oprit sau indisponibil și UI oferă **Stop preview**, oprește preview-ul dedicat din Prism, apoi pornește-l din checkout. Confirmă **Ready** și verifică `Invoke-RestMethod 'http://127.0.0.1:5181/api/health'`. Dacă nu sunt disponibile controalele, verifică [profilul App preview](05-pornire-si-operare.md#runnerul-și-preview-ul-dishrating) pentru stația curentă. Pornirea unui demo nu implică **Restart from main**, merge sau rebuild dintr-un repo online.

## 4. Conectează Penpot din Prism — o singură dată, ca operator

1. Deschide [Penpot](http://127.0.0.1:9001/) și creează-ți contul local sau autentifică-te.
2. În Penpot, mergi la **Your account → Integrations → Personal access tokens** și generează un token pentru Prism.
3. În Prism deschide [Connectivity → Global → Penpot](https://localhost:5081/settings/mcp?provider=penpot), alege **Conectează Penpot** și folosește **Salvează și conectează**. Introdu tokenul direct în formular.
4. În proiectul demo, salvează adresa completă a unui fișier din editorul Penpot, inclusiv ID-ul echipei, în **Connectivity → This project → Penpot** și apasă **Verifică fișierul**. Starea contului și accesul la fișier sunt verificate separat.

După un restart obișnuit, verifică starea înainte să generezi alt token. Integrarea folosește API-ul Penpot pentru citire.

Pentru citirea și scrierea pe canvas, pornește separat `./infra/penpot-mcp-local.ps1` și lasă-l în execuție. În editorul Penpot, în fișierul de demo, încarcă `http://localhost:4400/manifest.json` din **Plugins**, deschide pluginul și apasă **Connect MCP Server**. Lasă conectat doar tabul țintă, apoi verifică **Design feature → Check Penpot destination**. [Fluxul Penpot MCP](10-design-feature-mcp-propunere.md) descrie aprobarea scrierii și folosirea frame-ului la implementare.

## Oprire

- Penpot: `.\infra\penpot-local.ps1 -Action Stop` păstrează fișierele și conturile în volume. **App preview → Stop preview** oprește DishRating separat.
- Oprește Prism din terminalul său sau oprește doar procesul Prism pe care l-ai pornit. Nu opri mașina Podman dacă mai găzduiește un serviciu folosit.
