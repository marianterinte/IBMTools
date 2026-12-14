# 04 — Cum demonstrăm valoarea AI și de ce rămânem web

## Scenariul recomandat: o cerere, un feature, dovezile la un loc

**Proiect:** DishRating. **Cerere:** o îmbunătățire mică încadrată în runnerul existent, de exemplu „Permite redenumirea unui preparat din listă. Numele gol este respins și după salvare apare o confirmare.” Folosește date sintetice și un repo/board dedicate. Repetă aceeași cerere în repetiție și confirmă că rămâne o schimbare nouă pentru baza demo; dacă funcția există deja, folosește un exemplu comparabil, nu presupune că runnerul produce diff pe o operație deja realizată.

| Pas | Ce vede publicul | Ce pune AI în plus |
|---|---|---|
| Board → New feature | Proiect/board active, repo și baza curentă, Figma opțional și fără switch între taburi. | Nimic necesar încă: încărcarea boardului nu costă apel AI. |
| Cerere → Review plan | Criterii și ipoteze editabile; referințe pe care le poate deschide; ce a intrat și ce n-a intrat în plan. | Traduce cererea în criterii verificabile, folosește o decizie aprobată când se potrivește, cere o clarificare doar dacă schimbă comportamentul. |
| Start implementation → Delivery | Stadiul real și artefactul testat, diff, SHA, checks și verificări rămase. | Produce o editare limitată și explică legătura dintre criterii și schimbare. Buildul/testele sunt dovezi de runner, nu judecata modelului. |
| Publicare cu aprobare sau vizualizare rezultat pregătit | Issue/PR și board citite în Prism, cu linkuri originale; un board read-only nu anulează dovada PR. | Aprobarea și scrierea sunt controlate de Prism. Modelul nu decide ce se publică. |
| Ask Prism | „Ce s-a verificat și ce trebuie să verific manual?” → răspuns cu link la dovadă din feature. | Transformă probele existente într-un răspuns pe care PM, QA sau reviewer îl pot folosi la predare. |

**Plan B:** o livrare validată în repetiție, etichetată „Rulare anterioară” cu data și SHA, sau o demonstrație clar etichetată „Fixture — fără acces live”. Poți porni o rulare și deschide alta pregătită dacă execuția durează prea mult. Dacă Figma e limitat, arată linkul și starea reală, nu înlocui în tăcere MCP-ul cu REST sau cu un screenshot static. Pentru un demo scurt, oprește-te la review sau PR. Nu depinde de merge ori de preview al unui branch neverificat. Un preview local disponibil arată în UI SHA-ul efectiv rulat; nu îl numi pre-merge dacă vine din `main`.

## Ce ne diferențiază

**Demonstrație de bază:** feature-ul este unitatea de lucru, iar dovada continuă după ce conversația se termină. Un reviewer știe *de ce* se schimbă ceva, *ce* repo și ce commit a fost testat și *ce* lipsește pentru acceptare. Următorul coleg poate începe de la card, nu de la transcriptul agentului.

**Idei în ordinea valorii pentru demo:**

1. **Criteriu → sursă → dovadă.** Arată o regulă aprobată, criteriul derivat, pasajul din diff și checkul care îl acoperă. Dacă testul acoperă doar API-ul și nu mesajul din UI, Prism spune „QA manual”. Pornește de la date structurate și citabile; modelul explică, testul decide verdictul.
2. **Predare pe roluri, din același feature.** PM vede rezultat și ipoteze, developerul vede fișiere/teste, QA vede pași de acceptare, designerul deschide frame-ul original. Pentru demo sunt perspective, nu roluri de securitate deja implementate.
3. **O alertă de impact explicabilă (după stabilizare).** Dacă se schimbă `main`, frame-ul validat sau o decizie versionată, arată ce dovadă a îmbătrânit. Compararea SHA/reviziei este deterministă; o neconcordanță sugerată de AI se etichetează ca posibilă și cere confirmare. Nu începe cu un graf generalist sau vector store.
4. **Comparație observabilă cu fluxul actual.** Rulează aceeași cerere cu editor/board/Figma separat și în Prism, pe bază echivalentă. Măsoară timpul până la plan/diff, schimbările de aplicație, reluările, câte criterii au dovadă și câte rămân manuale. Notează providerul și rerulările; nu transforma o singură probă într-o afirmație de productivitate.

**Poziționare realistă:** [OpenCode](https://opencode.ai/docs/) are CLI, desktop și web. [VS Code](https://code.visualstudio.com/docs/agents/overview) oferă agenți și MCP în jurul editorului, iar [GitHub Copilot în cloud](https://docs.github.com/en/copilot/concepts/agents/cloud-agent/about-cloud-agent) poate deja porni din issue, produce PR și consuma context extern. Existența MCP, AI care codează sau forma desktop nu constituie singure diferențiator. Prism poate fi util prin dosarul de feature cross-provider, persistența deciziilor, acoperirea verificărilor și predarea clară între roluri.

## Web vs desktop vs extensie IDE

| Formă | Când ajută | Costuri / limitări | Recomandare |
|---|---|---|---|
| **Web local existent** (SPA + serviciu pe laptop) | UX comun pentru PM/QA/dev, linkuri directe, board, review; serviciul local deja gestionează Git, Podman și stocare. | Setup/health al serviciului local, certificat, Podman și DB. Loopback nu înseamnă multi-user. | **MVP:** păstrează. Prioritizează experiența „launch + check setup + recover”, cu instrucțiuni predictibile și predare internă la feature. |
| **Fereastră instalabilă / launcher** | Click de pornire, aplicație în Start menu/taskbar. Un launcher ar putea porni și controla serviciul local; o fereastră instalabilă nu înlocuiește launcherul. | Trebuie stabilit cine controlează procesul, certificatul, restartul și upgrade-ul. Dacă investigăm PWA, fără cache persistent pentru conținut sensibil. | Primul experiment dacă utilizatorii se lovesc de pornire, înainte de un shell desktop complet. |
| **Desktop (shell peste web + serviciu local)** | Util dacă sunt necesare lifecycle control, selectare de repo/worktree, integrare OS, file watcher/keychain ori notificări native. | Instalare/semnare/update, permisiuni pentru IPC/bridge, QA pe platforme; aceleași autentificări, quota și sandbox, niciun avantaj automat pentru MCP. | După demo, dacă măsurăm fricțiune locală pe care un launcher nu o rezolvă. Refolosește web UI și serviciul. |
| **Extensie VS Code** | Dev poate deschide feature-ul, fișierul sau diff-ul la SHA; handoff între editor și Prism. | Exclude colegii fără IDE; distribuție și context suplimentar. | Opțional după MVP: deep-link/„Open in editor”, apoi extensie subțire dacă se repetă nevoia. |
| **Web partajat + runner local opțional** | Mai mulți utilizatori reali, acces pe rol și aceeași stare a feature-ului. | Necesită autentificare, autorizare proiect/rol, izolare de date, conturi provider individuale sau integrare explicit delegată, audit pe actor, runner înrolat și izolarea joburilor. | Direcție pentru produs. Nu publica runtime-ul actual în LAN și nu trata o DB comună ca autorizare de echipă. |

**Prag pentru desktop:** întâi măsurăm dacă participanții pierd timp la pornire/OAuth/runner sau la pașii din wizard. Dacă blocajul e acces la provider ori replanificare, remedierea e în flux și serviciu. Dacă blocajul e operarea locală repetată și integrarea cu OS, comparăm un launcher simplu cu un client desktop subțire. Ține boardul, feature-urile și autoritatea aprobărilor în același backend.
