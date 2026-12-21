# DEV PRISM AI — Documentation V3

**Stare: implementare inițială, nu o versiune lansată.** Peste fluxul de review și dovezi pe revizie, Prism include acum [comparația semantică la cerere](09-detectare-conflicte-semantice.md) și [analiza impactului unei reguli](10-analiza-impactului.md), disponibilă și în Ask Prism. [Ghidul de repetiție](08-implementare-si-repetitie.md) separă verificările izolate cu model simulat de probele live rămase. Pentru prezentare, începe cu [Ask Prism și scenariile MCP](11-showcase-mcp-ask-prism.md). [Documentation V2.0](../Documentation%20V2.0/README.md) rămâne ghidul fluxurilor anterioare.

## Propunerea de produs

**Prism este workspace-ul unde o echipă vede ce a livrat deja, verifică dacă o cerință nouă dublează sau contrazice ceva și revizuiește dovezile înainte de a livra.** Managerul sau arhitectul configurează proiectul o dată. Developerii pot lucra în editorul lor și se întorc în Prism pentru istoricul feature-ului, colaborare și review.

Demo-ul ar trebui să răspundă la trei întrebări pe același feature:

1. **Înainte să scriem cod:** avem deja acest comportament? Ce decizie sau funcționalitate ar putea fi afectată?
2. **Înainte de livrare:** ce criteriu a fost verificat, pe ce commit, de cine și ce lipsește în ciuda unui build verde?
3. **Mai târziu:** ce s-a integrat, când și cu ce contribuții confirmate? Mai avem dovadă că acel comportament există la ultima revizie observată?

| Document | Întrebarea la care răspunde |
|---|---|
| [01 — Ce poți demonstra în V2](01-ce-poti-demonstra-in-v2.md) | Unde găsești în UI acoperirea criteriilor și cum o văd Managerul și Developerul cu conturile existente? |
| [02 — Project Brain: istoric, duplicate și conflicte](02-project-brain.md) | Cum caută Prism automat la formularea unei cereri și cum justifică ce a găsit? |
| [03 — Review și dovezi pe commit](03-review-si-dovezi.md) | Cum intră un PR extern în Prism și cum verifică echipa criteriile automat și manual? |
| [04 — Lucru în echipă și experiența din UI](04-lucru-in-echipa.md) | Ce configurează Managerul, ce fac doi Developeri și unde își văd fiecare următorul pas? |
| [05 — Proiecte noi, fără dependență de DishRating](05-proiecte-generice.md) | Ce înseamnă suportul P0 pentru proiecte și stack-uri diferite, cu sau fără runner? |
| [06 — Ordine de implementare și acceptanță](06-plan-si-acceptanta.md) | În ce ordine construim, ce probăm și cum comparăm cu board + PR + CI? |
| [07 — Monitoring: Team Activity](07-monitoring-team-activity.md) | Cum vede echipa ce a făcut fiecare developer, pe un proiect sau pe mai multe, și cum verifică sursa fiecărui total? |
| [08 — Implementare și repetiție](08-implementare-si-repetitie.md) | Cum parcurgi fluxul implementat și ce s-a verificat local sau cu date simulate? |
| [09 — Detectarea semantică a conflictelor](09-detectare-conflicte-semantice.md) | Cum analizăm la cerere reguli reformulate, cu citate verificate și verdict uman? |
| [10 — Analiza impactului](10-analiza-impactului.md) | Ce criterii, teste și aprobări necesită reverificare după schimbarea unei reguli? |
| [11 — Showcase MCP cu Ask Prism](11-showcase-mcp-ask-prism.md) | Ce arătăm live prin MCP și cum distingem verificarea pe fixture de o probă live? |
| [Propunere UI/UX — audit, redesign și validare](ui-ux/README.md) | Cum ar arăta un Prism în care utilizatorul știe ce s-a salvat, ce s-a verificat și ce urmează? |

## Limita P0

P0 cuprinde **Project Brain la intrarea în flux**, **colaborare Manager + doi Developeri**, **review pe PR și dovezi legate de commit** și **același flux pe un al doilea proiect**. **Team Activity** propune un raport per proiect bazat pe aceleași dovezi; vederea centralizată pe mai multe proiecte vine în P1. Integrarea GitHub este prima cale de verificare automată a PR-urilor și checks; proiectele fără GitHub pot folosi registrul, memoria, colaborarea și dovezi manuale cu proveniența afișată.

Delivery pe orice stack înseamnă, în acest increment, că Prism poate urmări o schimbare implementată în afara lui și poate citi rezultatele CI disponibile. Generarea și execuția automată a codului pentru stack-uri arbitrare sunt o etapă separată. DishRating rămâne exemplul de prezentare, iar al doilea proiect dovedește că produsul nu depinde de el.
