# Decizii tehnice în vigoare

Identificatorii ADR apar și în comentariile codului. Tabelul păstrează pe scurt limitele încă relevante; detaliile operaționale sunt în ghidul indicat. Jurnalul original și propunerile înlocuite se găsesc în istoricul Git.

| ADR | Decizie și referință |
|---|---|
| ADR-01–05, ADR-11, ADR-17 | Backend .NET, frontend React, PostgreSQL dedicat. Feature-ul și deciziile versionate sunt date locale; observațiile furnizorilor păstrează proveniența și nu rescriu politica proiectului. Căutarea implicită este lexicală. [Arhitectură](arhitectura-si-api.md) · [Project Brain](project-brain.md) |
| ADR-08, ADR-09, ADR-24, ADR-30, ADR-41, ADR-46 | Runner local izolat, verificări pe o bază fixată, preview pe commitul testat. Ajustarea păstrează dovezile anterioare și cere verificări noi; actualizarea PR-ului, boardul și merge-ul se confirmă separat. [Delivery](livrare.md) |
| ADR-19, ADR-23, ADR-25, ADR-31 | Figma REST rămâne o cale de citire separată de MCP, repo-ul se citește prin Git sau adaptorul specific fluxului, iar Projects OAuth nu acordă acces la repo. Citirea la cerere fără IBM este separată de trimiterea contextului. [Conectivitate](conectivitate.md) · [Ask Prism](ask-prism.md) |
| ADR-26, ADR-28, ADR-29, ADR-35 | Preview dedicat, upgrade aditiv la pornire doar opt-in și reset cu confirmare numai pe ținta demo. Reconciliere când o etapă externă nu poate fi confirmată. [Operare Windows](operare-windows.md) |
| ADR-32–34, ADR-40 | Brief și design salvate local. Salvarea explicită a unei schițe cu text și forme în fișierul implicit Penpot poate folosi API-ul local cu tokenul de cont. Sesiunea pluginului rămâne separată pentru resurse legate și citirea din editor. [Design](design.md) |
| ADR-36, ADR-37, ADR-39 | Grafana MCP local folosește un token separat; logurile demo și costurile IBM au proveniență distinctă. Registrul de costuri raportează estimări, nu facturi. [Monitoring](monitoring.md) |
| ADR-38, ADR-43 | Code afișează sursa la SHA. Crearea unui folder și ștergerea branch-urilor sunt operații restrânse și confirmate, cu verificarea reviziei țintă. [Code](livrare.md#code-repo-și-reguli-de-proiect) |
| ADR-42, ADR-44 | Integrarea la crearea proiectului este opțională; autorizările și readback-ul sunt specifice destinației. Ștergerea locală este implicită; resursele externe provisionate cer review separat. [Workspace](workspace.md#registru-și-tracker) |
| ADR-45 | Analiza semantică este implicit disponibilă în lipsa unei preferințe sau a unei blocări. Trimiterea lotului exact de extrase la IBM cere confirmare. [Conflicte semantice](conflicte-semantice.md) |
| ADR-47 | Publicarea GitHub poate crea sau reutiliza un issue după confirmare. Managerul poate importa issue-uri fără scrieri remote. GitHub deține statusul boardului; Prism deține starea feature-ului și dovezile sale. [Workspace](workspace.md#registru-și-tracker) |
| ADR-48 | Sugestiile folosesc un eșantion revizuit înainte de un singur apel IBM; adoptarea este locală. Project Specs păstrează revizii aprobate, iar Delivery cere dovezi pe commitul testat și pe revizia curentă înainte de publicare și merge. [Feature suggestions și Project Specs](feature-suggestions-si-project-specs.md) |

## Corespondență pentru antetele istorice din surse

Comentariile mai vechi pot cita nume din pachetul de specificații sau din ghidurile numerotate. Pentru contractul curent folosește pagina de mai jos; pentru textul citat la momentul respectiv folosește istoricul Git.

| Subiect din antet | Pagini curente |
|---|---|
| UI/UX, workspace, registre, tracker și sync | [Workspace](workspace.md) · [Conectivitate](conectivitate.md) |
| Arhitectură, model de date, API și evenimente | [Arhitectură și API](arhitectura-si-api.md) |
| Project Brain, chat și acțiuni | [Project Brain](project-brain.md) · [Ask Prism](ask-prism.md) · [Delivery](livrare.md) |
| Review, roluri, impact și contribuții | [Review și echipă](review-si-echipa.md) · [Impact](analiza-impactului.md) · [Monitoring](monitoring.md) |
| Operare, conturi și probe de acceptanță | [Operare Windows](operare-windows.md) · [Demo de echipă](demo-echipa.md) · [Verificare](verificare.md) |
