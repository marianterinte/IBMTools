# DEV PRISM AI — Documentation V2.0

Documentație a comportamentului din `IBMTools`, bazată pe codul React și .NET. Auditul inițial pornește de la `14b8650`; [demo-ul de echipă](09-demo-echipa.md) descrie incrementul ulterior. `V2.0` este versiunea documentației, nu o versiune lansată a aplicației.

Prism este un workspace web local, deschis la `https://localhost:5081`. În jurul unui feature adună înregistrarea din Prism, deciziile aprobate și, unde există, legături către carduri, design și rezultate de livrare. În incrementul de demo de echipă, conturile Manager și Developer au acces la proiectul atribuit. PostgreSQL păstrează datele workspace-ului; autentificările la furnizori sunt separate. **DishRating** este aplicația demo țintă a runnerului și a funcției **App preview**.

## De unde începi

| Dacă vrei să… | Citește |
|---|---|
| Prezinți avantajele, diferențiatorii și direcția de produs | [Rezumat de produs (RO)](07-rezumat-produs-ro.md) · [Product Summary (EN)](07-product-summary-en.md) |
| Pornești aplicația sau remediezi probleme de configurare | [Pornire și operare pe Windows](05-pornire-si-operare.md) |
| Pornești demo-ul complet, inclusiv Penpot și DishRating | [Runbook demo local](08-demo-local.md) |
| Configurezi conturile Manager/Developer sau repeți proba de conflict | [Demo de echipă și review integrări](09-demo-echipa.md) |
| Creezi un proiect, folosești registrul sau asociezi un card | [Workspace, Features și decizii](01-workspace.md) |
| Folosești Ask Prism sau verifici ce date ajung la IBM | [Ask Prism și AI settings](02-ask-prism.md) |
| Configurezi un board ori verifici accesul la un work item sau design | [Conectivitate și surse](03-conectivitate.md) |
| Salvezi un brief, implementezi, publici sau verifici demo-ul | [Design feature, Delivery și App preview](04-design-si-livrare.md) |
| Generezi o specificație și creezi un frame editabil | [Design feature și Penpot MCP](10-design-feature-mcp-propunere.md) |
| Urmărești implementarea din UI până în PostgreSQL | [Arhitectură, date și API](06-arhitectura-si-api.md) |

## Ce poți face în buildul analizat

- **Fără AI:** creezi proiecte și înregistrări locale de tip Feature/User Story, cauți în registru, aprobi decizii versionate, salvezi briefuri cu referințe de design și citești un board GitHub Projects configurat, dacă ai acces.
- **Cu AI:** Ask Prism răspunde informativ pentru proiectul activ. Un mod separat poate verifica un eșantion din repo și board. Pentru implementare există **New feature**, cu model OpenCode și un runner .NET + React dedicat DishRating; publicarea și merge-ul cer aprobări separate.
- **Limite:** crearea pe canvas este un pilot Penpot delimitat; nu există scriere în Figma, editare generală de canvas, sincronizare bidirecțională a registrului, Watchtower, graf de dependențe sau orchestrare multi-agent. Azure DevOps nu are listare de board în Prism. G0–G3 din specificația inițială nu sunt declarate închise de funcțiile demo GitHub.

## Ce fel de dovezi avem

V2.0 descrie comportamentul urmărit în cod. Verificările live, locale și cu fixture de mai jos sunt **istorice**; nu au fost reluate în auditul documentației. Prezența unui adaptor, a unui link sau a unei conexiuni verzi nu înseamnă că o citire anume a fost verificată.

| Capabilitate | Dovadă consemnată |
|---|---|
| Workspace împachetat, build, PostgreSQL, persistarea deciziilor | Verificări locale în [README-ul arhivat](../Documentation%20V1.0/README.md) |
| GitHub Projects, citire repo și implementare/publicare pentru DishRating | Exemple live în [istoricul pilotului](../Documentation%20V1.0/feature-delivery-poc/04-roadmap-si-acceptanta.md#stadiu-și-dovezi); observarea unui PR deja integrat nu demonstrează că Prism a efectuat merge-ul |
| Design feature și salvare de brief | Verificare locală și cu fixture; publicarea brief-ului nu are dovadă live în [runbook-ul acelui increment](../Documentation%20V1.0/feature-design-brief.md#verification-2026-12-14) |
| Ask Prism cu verificare de surse | Citiri GitHub consemnate pentru verificarea fără IBM; răspunsul IBM cu acest set de surse reale nu a fost verificat în acel test ([istoric](../Documentation%20V1.0/local-ai-settings.md)) |
| Azure DevOps și Figma prin Remote MCP | Citirile autentificate cerute de G0 rămân neverificate în dovezile repo-ului. [Raportul G0](../Documentation%20V1.0/local-mvp-g0-evidence.md) este separat de proba live Figma REST și de proba locală Penpot. |

Specificațiile inițiale, capturile, propunerile și runbook-urile anterioare sunt în [Documentation V1.0](../Documentation%20V1.0/README.md). Referințele `Documentation/...` din comentariile vechi ale codului indică aceleași documente în arhiva V1.0.
