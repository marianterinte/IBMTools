# Ask Prism și AI settings

**Ask Prism** este un panou de întrebări despre proiectul activ. Launcherul și pagina **Project chat** folosesc același istoric. Sesiunile sunt salvate în PostgreSQL (maximum 30 pe proiect, 50 de schimburi pe sesiune); textul netrimis nu este salvat în baza de date. Ștergerea unei sesiuni elimină transcriptul, nu feature-uri salvate separat.

## Alege modul potrivit

| Acțiune | Ce consultă și ce transmite |
|---|---|
| **Local work item search** | Același registru paginat ca în **Prism features**. Poți deschide rezultatele în registru cu filtrele folosite. Nu necesită IBM sau furnizori externi. |
| **Ask about this feature / Get feature facts** | Alege explicit un feature sau folosește numele, cheia ori descrierea în întrebare. Pentru teste, PR și decizii, Prism răspunde direct din înregistrări, cu revizie, commit și link când sunt disponibile. Întrebări precum „Și ce mai lipsește?” pot refolosi feature-ul din răspunsul anterior; dovezile se recitesc. |
| **Impactul unei decizii** | Scrie `Impact decizie BOOKING-GAP v2`, înlocuind cheia și revizia cu cele din proiect. Cu cheia exactă și fără revizie, Prism caută decizia aprobată. Răspunsul citește legăturile și dovezile înregistrate, fără IBM și fără să reverifice MCP, PR-uri sau CI, chiar dacă IBM este activ în conversație. |
| **Read a saved source (MCP)** | Alege o sursă salvată în proiect și apasă **Read source**. De exemplu, pentru GitHub Projects vezi un preview limitat al boardului, momentul observației și **Open original**. Rezultatul este temporar: nu se salvează în transcript și nu este trimis la IBM. |
| **Folosește IBM AI în această conversație** | Pentru explicații, trimite faptele relevante și schimburile eligibile numai cu acord pentru modelul afișat. Prism validează referințele din răspuns față de dovezile trimise. Dacă modelul nu răspunde sau returnează citări invalide, utilizatorul primește dovezile disponibile și cauza. Citările verifică identitatea sursei, nu corectitudinea semantică a fiecărei interpretări. |
| **Verifică surse live** | Debifată implicit. Pentru întrebări factuale despre un feature, verifică PR-ul și cardul asociat, când există și pot fi citite. Pentru o explicație IBM, poate adăuga eșantioane din repo și boardul GitHub Projects. Citirea live și acordul de trimitere la IBM sunt separate. |
| **Verifică sursele fără IBM** | Face aceleași citiri la cerere și arată metadate, acoperire și linkuri. Nu trimite la IBM și nu salvează un schimb în conversație. |

Pentru ce rămâne de verificat după schimbarea unei reguli, vezi [analiza de impact și legăturile confirmate din Team review](analiza-impactului.md). Pentru o demonstrație a diferenței dintre o citire MCP și un răspuns din date locale, urmează [scenariile Ask Prism + MCP](prezentare-mcp.md).

**Caz existent — ce s-a testat pentru căutarea din catalog?** Deschide feature-ul **Catalog search** din scenariul DishRating și alege **Ask about this feature**. Întreabă „Ce s-a testat și ce mai lipsește?”. Răspunsul factual folosește dovezile înregistrate și commitul pe care au fost observate. După ce reviewerul folosește **Refresh PR and checks** pe un head nou, întreabă din nou: verificarea manuală făcută pe head-ul vechi poate apărea în istoric, iar pentru cel nou rămâne de făcut. [Scenariul cumulativ](../tools/e2e/cumulative-delivery.test.mjs) verifică acest parcurs cu GitHub simulat.

Investigația generală folosește un eșantion: maximum 12 înregistrări, 8 decizii aprobate, 6 fragmente de cod, 12 commituri recente pe primul părinte și 12 carduri. **Read a saved source (MCP)** este o citire separată, cu propria limită de previzualizare. Codul și istoricul sunt ancorate la același commit de pe ramura implicită (sau `main` pentru ținta runnerului). Repo-ul nu este dedus din conținutul unui card. Asocierea folosește legătura Prism sau URL-ul exact al issue-ului. Starea PR-ului salvat și starea citită live sunt afișate separat. Un card `Done` nu dovedește că funcționalitatea există în `main`. Figma, Penpot și Azure DevOps nu intră în eșantionul general.

Acordul IBM se aplică modelului afișat în sesiunea deschisă și nu se restaurează după reîncărcarea paginii. Schimbarea modelului cere un nou acord; **Refresh AI status** doar recitește configurația. Răspunsurile cu surse externe rămân în transcript, dar nu sunt retransmise automat ca istoric la alte mesaje. Cererile de creare recunoscute sunt direcționate către **New feature**; Ask Prism nu creează feature-uri, nu publică și nu pornește runnerul. Propunerile vechi rămân consultabile în istoricul salvat.

**Verificat pe date sintetice:** în Chrome, răspunsul factual a rămas în istoric după reload, iar întrebarea următoare a păstrat feature-ul și a afișat că trackerul lipsește. Modelul simulat a returnat o explicație cu citare rezolvată de server; o referință la o sursă inexistentă a fost respinsă. Cererea de creare din chat a dus la **New feature**, fără a crea o înregistrare.

## Configurează IBM

În [**Connectivity → AI settings**](https://localhost:5081/settings/mcp?tab=ai) există câte un profil pentru **IBM Consulting Advantage (ICA)** și **IBM Coding Agents**, comune proiectelor de pe PC. Pentru Ask Prism și wizard folosește **IBM Coding Agents → Issued for → OpenCode**, cu cheia emisă pentru clientul respectiv și un model aprobat. ICA și ceilalți clienți permit salvarea setărilor, dar nu sunt folosiți pentru aceste fluxuri. Salvarea profilului validează local câmpurile; **Test model** verifică separat un profil OpenCode printr-o cerere sintetică, fără date de proiect.

Pe Windows, cheile sunt protejate cu DPAPI pentru utilizatorul curent; API-ul nu returnează valorile. Poți schimba modelul pentru același client fără să reintroduci cheia. Pentru înlocuire folosește **Edit key**, iar pentru revocare mergi la furnizor; ștergerea din Prism elimină doar copia locală. Nu introduce secrete în mesaje sau briefuri.

**Cod de referință:** [ProjectChat.tsx](../web/src/ProjectChat.tsx), [AiSettings.tsx](../web/src/AiSettings.tsx), [ProjectChatSessions.cs](../src/DevPrism.Api/Ai/ProjectChatSessions.cs), [ProjectChatPlanning.cs](../src/DevPrism.Api/Ai/ProjectChatPlanning.cs), [ProjectChatEvidence.cs](../src/DevPrism.Api/Ai/ProjectChatEvidence.cs), [IbmProfileEndpoints.cs](../src/DevPrism.Api/Ai/IbmProfileEndpoints.cs).
