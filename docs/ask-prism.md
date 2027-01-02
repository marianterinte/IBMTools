# Ask Prism și AI settings

**Ask Prism** este un panou de întrebări despre proiectul activ. Launcherul și pagina **Project chat** folosesc același istoric. Sesiunile sunt salvate în PostgreSQL (maximum 30 pe proiect, 50 de schimburi pe sesiune); textul netrimis nu este salvat în baza de date. Ștergerea unei sesiuni elimină transcriptul, nu feature-uri salvate separat.

## Scrie întrebarea și trimite

Săgeata albastră din dreapta câmpului trimite mesajul; **Ctrl+Enter** face același lucru. Dacă nu există o sesiune, primul mesaj creează una. Prism consultă automat sursele live relevante și folosește profilul IBM OpenCode afișat când întrebarea cere o explicație. Nota din formular explică ce poate fi transmis înainte de trimitere.

| Acțiune | Ce consultă și ce transmite |
|---|---|
| **Local work item search** | Același registru paginat ca în **Prism features**. Poți deschide rezultatele în registru cu filtrele folosite. Nu necesită IBM sau furnizori externi. |
| **Ask about this feature** | Alege explicit un feature sau folosește numele, cheia ori descrierea în întrebare. Pentru teste, PR și decizii, Prism răspunde direct din datele disponibile, cu revizie, commit și link când sunt disponibile. Întrebări precum „Și ce mai lipsește?” pot refolosi feature-ul din răspunsul anterior; dovezile se recitesc. |
| **Impactul unei decizii** | Scrie `Impact decizie BOOKING-GAP v2`, înlocuind cheia și revizia cu cele din proiect. Cu cheia exactă și fără revizie, Prism caută decizia aprobată. Răspunsul citește legăturile și dovezile înregistrate, fără IBM și fără să reverifice MCP, PR-uri sau CI, chiar dacă IBM este activ în conversație. |
| **Read a saved source (MCP)** | Alege o sursă salvată în proiect și apasă **Read source**. De exemplu, pentru GitHub Projects vezi un preview limitat al boardului, momentul observației și **Open original**. Rezultatul este temporar: nu se salvează în transcript și nu este trimis la IBM. |
| **Explicații despre proiect** | Trimiterea poate include la IBM întrebarea, fapte relevante și eșantioane din repo sau board. Citările sunt verificate față de contextul trimis. Dacă IBM nu răspunde sau citările nu sunt valide, Prism afișează dovezile disponibile și cauza. |
| **Erori și loguri din aplicație** | Întreabă „Ce erori sunt în aplicația noastră?”. Prism afișează rezultatele, intervalul UTC și LogQL. **Deschide în Prism Monitoring** păstrează durata și severitatea selectate pentru o citire nouă. **Deschide în Grafana Explore** păstrează interogarea și intervalul absolut din răspuns. „Și în ultima oră?” rulează o nouă citire în conversație. Logurile nu sunt trimise la IBM. |

Pentru ce rămâne de verificat după schimbarea unei reguli, vezi [analiza de impact și legăturile confirmate din Team review](analiza-impactului.md). Pentru o demonstrație a diferenței dintre o citire MCP și un răspuns din date locale, urmează [scenariile Ask Prism + MCP](prezentare-mcp.md).

**Caz existent — ce s-a testat pentru căutarea din catalog?** Deschide feature-ul **Catalog search** din scenariul DishRating și alege **Ask about this feature**. Întreabă „Ce s-a testat și ce mai lipsește?”. Răspunsul factual folosește dovezile înregistrate și commitul pe care au fost observate. După ce reviewerul folosește **Refresh PR and checks** pe un head nou, întreabă din nou: verificarea manuală făcută pe head-ul vechi poate apărea în istoric, iar pentru cel nou rămâne de făcut. [Scenariul cumulativ](../tools/e2e/cumulative-delivery.test.mjs) verifică acest parcurs cu GitHub simulat.

Investigația generală folosește un eșantion: maximum 12 înregistrări, 8 decizii aprobate, 6 fragmente de cod, 12 commituri recente pe primul părinte și 12 carduri. **Read a saved source (MCP)** este o citire separată, cu propria limită de previzualizare. Codul și istoricul sunt ancorate la același commit de pe ramura implicită (sau `main` pentru ținta runnerului). Repo-ul nu este dedus din conținutul unui card. Asocierea folosește legătura Prism sau URL-ul exact al issue-ului. Starea PR-ului salvat și starea citită live sunt afișate separat. Un card `Done` nu dovedește că funcționalitatea există în `main`. Figma, Penpot și Azure DevOps nu intră în eșantionul general.

Trimiterea din formular autorizează procesarea mesajului cu modelul afișat, când e relevant. **Refresh AI status** doar recitește configurația. Răspunsurile cu surse externe rămân în transcript, dar nu sunt retransmise automat ca istoric la alte mesaje. [Comparația semantică](conflicte-semantice.md) păstrează confirmarea separată pentru fragmentele revizuite. Crearea feature-urilor și livrarea rămân în **Features**. Propunerile vechi rămân consultabile în istoricul salvat.

**Verificat pe date sintetice:** [testul Ask Prism](../tools/e2e/ask-prism.test.mjs) a verificat în Chrome o explicație cu citare validată de server folosind IBM simulat. Pentru un proiect fără Grafana, întrebarea de runtime a afișat lipsa sursei, iar „Ce erori sunt?” a cerut clarificare. [Proba cu Grafana MCP local](monitoring.md#demo-monitoring--dishrating) a confirmat un eveniment sintetic și dovezile sale în chat.

## Configurează IBM

În [**Connectivity → AI settings**](https://localhost:5081/settings/mcp?tab=ai) există câte un profil pentru **IBM Consulting Advantage (ICA)** și **IBM Coding Agents**, comune proiectelor de pe PC. Pentru Ask Prism și wizard folosește **IBM Coding Agents → Issued for → OpenCode**, cu cheia emisă pentru clientul respectiv și un model aprobat. ICA și ceilalți clienți permit salvarea setărilor, dar nu sunt folosiți pentru aceste fluxuri. Salvarea profilului validează local câmpurile; **Test model** verifică separat un profil OpenCode printr-o cerere sintetică, fără date de proiect.

Pe Windows, cheile sunt protejate cu DPAPI pentru utilizatorul curent; API-ul nu returnează valorile. Poți schimba modelul pentru același client fără să reintroduci cheia. Pentru înlocuire folosește **Edit key**, iar pentru revocare mergi la furnizor; ștergerea din Prism elimină doar copia locală. Nu introduce secrete în mesaje sau briefuri.

**Cod de referință:** [ProjectChat.tsx](../web/src/ProjectChat.tsx), [AiSettings.tsx](../web/src/AiSettings.tsx), [ProjectChatSessions.cs](../src/DevPrism.Api/Ai/ProjectChatSessions.cs), [ProjectChatPlanning.cs](../src/DevPrism.Api/Ai/ProjectChatPlanning.cs), [ProjectChatEvidence.cs](../src/DevPrism.Api/Ai/ProjectChatEvidence.cs), [IbmProfileEndpoints.cs](../src/DevPrism.Api/Ai/IbmProfileEndpoints.cs).
