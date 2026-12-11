# 03 — Arhitectură și decizii

## Decizii de produs și implementare

| Decizie | Alegere și consecință |
|---|---|
| **FD-01 – identitate** | `FeatureId` este adresa rezultatului; o revizie de plan nu este o conversație și o rulare nu este un feature nou. `Ask Prism` trimite cel mult cerința selectată către wizard, nu istoricul complet. |
| **FD-02 – scope** | Un profil DishRating, GitHub repo + Projects existente, IBM OpenCode, runner și allowlist de fișiere fixe. Serverul rezolvă țintele; clientul și modelul nu pot alege repo, comenzi, căi sau branch-uri arbitrare. |
| **FD-03 – publicare și merge** | `Execute` aprobă conținutul taskului, tranzițiile afișate pe board, editarea izolată și verificările. `Review plan` nu creează un issue. Contractul canonic cere aprobare a **diff-ului rezultat** înainte de push/PR ([INV-04](../dev-prism-ai-specs/00_START_HERE.md#mandatory-invariants), [09](../dev-prism-ai-specs/09_CHAT_AND_ACTIONS.md#approval-model)). `Review changes and publish` aprobă commitul exact și trecerea în **Done** după confirmarea PR-ului. Merge-ul rămâne aprobat separat, după dovada pentru head/base curente. |
| **FD-04 – stare durabilă** | PostgreSQL păstrează baza, planul aprobat, ultimul checkpoint și rezultatele disponibile. Git păstrează obiectele verificate. Nu folosim `localStorage`, transcriptul sau `.git/*.json` ca registru principal pentru wizard. Livrările vechi accesibile se proiectează read-only din receipt-ul chat și fișierul de rezultat existent; nu se migrează printr-o scriere în GitHub. |
| **FD-05 – ownership** | Prism este autoritatea pentru cerință, decizie, aprobări, rulări și dovezi. GitHub este autoritatea pentru issue, card și PR; Git pentru obiecte și refs; Figma pentru design. Cache-ul ține observații etichetate, nu stabilește starea furnizorului. |
| **FD-06 – review și verificări** | Rezultatele reale se leagă de SHA și profil. Review-ul AI este consultativ. Dacă un criteriu nu are dovadă sau nu există o verificare dedicată, UI afișează `Needs manual check`. Nu executăm scripturi sau teste generate arbitrar. |
| **FD-07 – preview** | Numai commit atestat, imagine/setup aprobate, date sintetice, origin local separat de Prism, fără credențiale, host mounts sau acces la DB Prism. Inline numai după verificarea izolării și a embedului; altfel link loopback și stare explicită. Start, health, stop și curățare pentru runtime-ul deținut de Prism. |

## Persistență și contracte

Propunere minimală, fără coadă externă. Un `FeaturePlan`/record de lucru cu proiect, cerere, revizie, base SHA, repo, tracker și model. În prima felie planul cerut individual poate fi identificat de un UUID; corecțiile de la review sunt validate și salvate odată cu aprobarea, fără a muta baza inițială. Feature-ul nu există până când `Execute` reușește. În aceeași tranzacție se salvează `FeatureId` și `Queued` (idempotent pentru acel plan); workerul revendică o singură execuție din DB. Stări rezultate: `Queued → Implementing → ReadyToPublish | Blocked | Interrupted`; publicarea are stări proprii. Pentru extinderea cu feedback: planuri/rulări multiple, jurnal append-only și artefact identificat prin SHA; nu suprascriem dovada unei rulări anterioare.

| Endpoint (sub `/api/v1/projects/{projectId}`) | Contract |
|---|---|
| `POST /feature-plans` | Cerere validată, consimțământ IBM și context limitat. Returnează propunere și ținte verificate sau motiv punctual; niciun write extern. |
| `POST /feature-plans/{planId}/execute` | Primește conținutul editat al aceluiași plan și afirmarea explicită. Validează bounds, scope, model, `main`, tracker, versiunea proiectului. `202` cu `featureId`; replay identic reutilizează feature-ul și jobul; un payload aprobat diferit răspunde `409`. |
| `GET /features/{featureId}/delivery` | Planul, starea, artefactele și dovezile disponibile. Citire locală, fără apel de provider. `404` pentru feature/rulare inaccesibilă. |
| `POST /features/{featureId}/delivery/publish` | Aprobă țintele și diff-ul discutat prin `head` și `base`. Așteaptă un interval limitat dacă runnerul e ocupat și recitește apoi artefactul. Returnează rezultatul complet sau parțial, cu refs verificate. Cu `syncBoard` actualizează numai cardul unei livrări cu PR verificat. |
| `GET /tracker/{version}/board/revision` | Returnează un identificator de revizie al taskurilor și statusurilor înregistrate de Prism pentru boardul activ. Boardul deschis recitește GitHub când se schimbă revizia; sectoarele continuă să reflecte datele providerului. |
| `POST /features/{featureId}/delivery/{issue,pull,board,design}/read` | Citiri după identitățile salvate; răspunsuri limitate, tranzitorii, fără trimitere la model. În Delivery, Prism actualizează PR-ul, issue-ul și statusul boardului cât timp pagina e vizibilă. Merge-ul verifică din nou commitul testat și `main`; citirea designului rămâne explicită. |
| `POST /features/{featureId}/delivery/resume` | Reia un job local întrerupt pentru același feature și aceeași bază. Nu pornește publicarea. |
| `POST /features/{featureId}/delivery/{review,merge}` | După review-ul consultativ al unui PR deschis (sau după deschiderea PR-ului pentru un head deja revizuit), Prism propune integrarea în `main`. **Yes, integrate** inițiază merge-ul din Prism, cu aprobarea explicită a numărului PR și a SHA-urilor afișate; GitHub confirmă rezultatul. Review-ul manual poate folosi aceeași confirmare din Delivery. |
| Extensii | Preview start/stop, jurnal de revizii și Request changes pe același PR. |

DTO-uri și rute documentate în OpenAPI; validare pe server. Proiect și feature verificate la orice citire/acțiune, inclusiv pentru legătura issue/frame. Cerere invalidă → `400`; țintă schimbată sau stare incompatibilă → `409`; acces neconfirmat → stare distinctă; mesaj de eroare fără răspuns raw de provider sau credentiale. `Execute` nu ține tranzacția deschisă în timp ce citește GitHub sau rulează modelul. La restart o rulare veche aflată în execuție este marcată `Interrupted`; nu se republică. Înainte de retry, citește branch-ul, caută issue după identitate/marker și PR după repo/head/base, păstrând rezultatele parțiale. Nu reseta `main` și nu forța push.

## Runda de feedback și surse

- Wizardul afișează și salvează pentru planurile noi un branch ca `feature/add-new-dish-<id>`, derivat din titlul propus. Retry și publish folosesc numele salvat; planurile anterioare păstrează branchul original.
- Pentru același PR deschis, următoarea revizie folosește head-ul confirmat ca părinte și păstrează SHA-ul aprobat din `main` pentru verificarea integrării. Push doar fast-forward pe branch-ul deținut de feature, după recitirea head-ului, fără overwrite dacă utilizatorul a împins altceva. Head nou invalidează review-ul și preview-ul vechi ca dovezi curente. Dacă `main` avansează sau apare conflict, plan nou și teste noi; nu facem rebase automat în pilot.
- Issue-ul salvat și cardul boardului au referințe distincte. Un issue existent, atașat explicit și validat în repo, se reutilizează fără modificarea descrierii neaprobată. Cartea boardului se confirmă separat; dreptul de scriere în Issues nu implică drept de mutare pe board.
- Pentru Figma se folosește numai frame-ul salvat. Prism cere metadate prin Remote MCP și, când toolul acceptă, un PNG inline cu dimensiune limitată; nu urmează URL-uri semnate. Imaginea ajunge din răspunsul local în memorie, nu în DB sau în prompt. Dacă sesiunea nu permite citirea, interfața afișează starea și linkul configurat, fără conținut vechi.
