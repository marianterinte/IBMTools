# DEV PRISM AI — Documentation V2.0

Documentație a comportamentului din `IBMTools` pe `DEV`, actualizată după review-ul refactorului `c8ad3f7` (18 decembrie 2026). [Auditul inițial și jurnalul implementării wizardului](../Documentation%20V1.0/prism-mvp-audit/06-implementare.md) sunt în arhiva V1.0. `V2.0` este versiunea documentației, nu o versiune lansată a aplicației.

Prism este un workspace web local, deschis la `https://localhost:5081`. În jurul unui feature adună înregistrarea din Prism, deciziile aprobate și, unde există, legături către carduri, design și rezultate de livrare. În incrementul de demo de echipă, conturile Manager și Developer au acces la proiectul atribuit. PostgreSQL păstrează datele workspace-ului; autentificările la furnizori sunt separate. **DishRating** este aplicația demo țintă a runnerului și a funcției **App preview**.

## De unde începi

| Dacă vrei să… | Citește |
|---|---|
| Prezinți avantajele, diferențiatorii și direcția de produs | [Rezumat de produs (RO)](07-rezumat-produs-ro.md) · [Product Summary (EN)](07-product-summary-en.md) |
| Pornești aplicația sau remediezi probleme de configurare | [Pornire și operare pe Windows](05-pornire-si-operare.md) |
| Pornești demo-ul complet: Prism BE + FE, Penpot, Grafana, DishRating și, la cerere, Figma Desktop | [Runbook demo local](08-demo-local.md) |
| Configurezi conturile Manager/Developer sau repeți proba de conflict | [Demo de echipă și review integrări](09-demo-echipa.md) |
| Creezi un proiect, folosești registrul sau asociezi un card | [Workspace, Features și decizii](01-workspace.md) |
| Folosești Ask Prism sau verifici ce date ajung la IBM | [Ask Prism și AI settings](02-ask-prism.md) |
| Configurezi un board ori verifici accesul la un work item sau design | [Conectivitate și surse](03-conectivitate.md) |
| Pornești Grafana local și verifici un token prin MCP | [Grafana local și MCP](11-grafana-local.md) |
| Salvezi un brief, implementezi, publici sau verifici demo-ul | [Design feature, Delivery și App preview](04-design-si-livrare.md) |
| Generezi o specificație sau creezi o nouă iterație vizuală | [Design feature și iterații Penpot/Figma](10-design-feature-mcp-propunere.md) |
| Cureți demo-ul și, opțional, readuci homepage-ul la starter | [Demo reset](05-pornire-si-operare.md#demo-reset) |
| Urmărești implementarea din UI până în PostgreSQL | [Arhitectură, date și API](06-arhitectura-si-api.md) |

## Ce poți face în buildul analizat

- **Fără AI:** creezi proiecte și înregistrări locale de tip Feature/User Story, cauți în registru, aprobi decizii versionate, salvezi briefuri cu referințe de design și citești un board GitHub Projects configurat, dacă ai acces.
- **Code:** navighezi în repo la un SHA verificat, pe branch și foldere, fără a trimite cod la AI. Managerul poate salva reguli versionate și, în repo-ul demo configurat, confirma un commit care creează un folder cu `.gitkeep`.
- **Ask Prism:** răspunde despre proiectul activ și direcționează cererile de creare către wizard. La cerere, verifică un eșantion din repo și board, inclusiv fără a trimite date la IBM.
- **New feature / Design feature:** poți salva local fără AI, porni direct spre plan și cod sau redacta întâi un brief cu design opțional. Cu Penpot MCP, Managerul poate aproba crearea unui frame editabil și atașarea lui automată la feature. Implementarea rulează pe profilul .NET + React DishRating; publicarea diff-ului, actualizarea boardului și merge-ul au aprobări separate.
- **Repetarea demo-ului:** după confirmare, resetul complet poate închide lucrul activ din GitHub, arhiva cardurile și curăța datele de lucru Prism păstrând conectivitatea. Cu un starter configurat, poate readuce `main` la un homepage cu titlul „DishRating”, printr-un commit nou.
- **Limite:** scrierea pe canvas este limitată la crearea de frame-uri revizuite în Penpot sau într-o sesiune Figma Remote MCP care oferă scriere. Nu există editare generală de canvas, sincronizare bidirecțională a registrului, Watchtower, graf de dependențe sau orchestrare multi-agent. Azure DevOps nu are listare de board în Prism. G0–G3 din specificația inițială nu sunt declarate închise de funcțiile demo GitHub.

## Schimbări din 16 decembrie 2026

| Commit | Schimbare |
|---|---|
| `1fa22ff` | [Grafana MCP și Monitoring cu Loki](11-grafana-local.md), [preview separat pentru branch-ul PR-ului](04-design-si-livrare.md#app-preview-rulezi-aplicația-demo) și ajustări în fluxul Penpot. |
| `b45afe2` | [Pornirea standard a demo-ului](08-demo-local.md) include Grafana, MCP și Loki pentru proiectul configurat. |
| `73dd427` | [Reguli Code versionate și retestarea candidatului local](04-design-si-livrare.md), cu [migrare PostgreSQL aditivă](05-pornire-si-operare.md#2-configurează-baza-și-schema). |
| `b3502ad` | [Navigare Code pe branch și foldere](04-design-si-livrare.md#code-repo-și-reguli-de-proiect), preview de fișier și creare de folder prin commit confirmat. |

## Ce fel de dovezi avem

Tabelul păstrează și probe istorice, care nu au fost reluate integral. Verificarea de pornire din 16 decembrie este consemnată separat. Prezența unui adaptor, a unui link sau a unei conexiuni verzi nu dovedește că o citire anume a fost efectuată.

| Capabilitate | Dovadă consemnată |
|---|---|
| Pornire locală BE + FE și servicii auxiliare | [Verificarea din 16 decembrie](08-demo-local.md#verificare-locală--16-decembrie-2026): build, upgrade PostgreSQL, formular React în Chrome și readiness separat pentru servicii. |
| Persistarea deciziilor | Verificări locale în [README-ul arhivat](../Documentation%20V1.0/README.md). |
| GitHub Projects, citire repo și implementare/publicare pentru DishRating | Exemple live în [istoricul pilotului](../Documentation%20V1.0/feature-delivery-poc/04-roadmap-si-acceptanta.md#stadiu-și-dovezi); observarea unui PR deja integrat nu demonstrează că Prism a efectuat merge-ul |
| New feature și Delivery | [Probe în Chrome și pe date sintetice](04-design-si-livrare.md#new-feature-implementezi-pe-profilul-dishrating): salvare fără AI/board, recuperarea draftului și planificare fără tracker. |
| Regresii după refactorul Features | [Compatibilitate API și model EF](06-arhitectura-si-api.md#rute-http-principale) și [probe Chrome pe API local și cu răspunsuri simulate](04-design-si-livrare.md#new-feature-implementezi-pe-profilul-dishrating). |
| Design feature și Penpot MCP | [Probă live pe Penpot local](10-design-feature-mcp-propunere.md#pornire-și-probă-mcp): frame creat, recitit și atașat la feature în Chrome, cu răspuns IBM sintetic. Proba nu a publicat un issue sau implementat cod. |
| Reset DishRating | [Reset GitHub + Prism verificat live](05-pornire-si-operare.md#demo-reset). Pentru restaurarea codului: review pe repo-ul real și scriere verificată pe un repo Git izolat. |
| Ask Prism cu verificare de surse | Citiri GitHub consemnate pentru verificarea fără IBM; răspunsul IBM cu acest set de surse reale nu a fost verificat în acel test ([istoric](../Documentation%20V1.0/local-ai-settings.md)) |
| Azure DevOps și Figma prin Remote MCP | Citirile autentificate cerute de G0 rămân neverificate în dovezile repo-ului. [Raportul G0](../Documentation%20V1.0/local-mvp-g0-evidence.md) este separat de proba live Figma REST și de proba locală Penpot. |

Specificațiile inițiale, capturile, propunerile și runbook-urile anterioare sunt în [Documentation V1.0](../Documentation%20V1.0/README.md). Referințele `Documentation/...` din comentariile vechi ale codului indică aceleași documente în arhiva V1.0.
