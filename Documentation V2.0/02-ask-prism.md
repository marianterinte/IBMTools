# Ask Prism și AI settings

**Ask Prism** este un panou de întrebări despre proiectul activ. Launcherul și pagina **Project chat** folosesc același istoric. Sesiunile sunt salvate în PostgreSQL (maximum 30 pe proiect, 50 de schimburi pe sesiune); textul netrimis nu este salvat în baza de date. Ștergerea unei sesiuni elimină transcriptul, nu feature-uri salvate separat.

## Alege modul potrivit

| Acțiune | Ce consultă și ce transmite |
|---|---|
| **Local work item search** | Același registru paginat ca în **Prism features**. Poți deschide rezultatele în registru cu filtrele folosite. Nu necesită IBM sau furnizori externi. |
| **Folosește IBM AI în această conversație** | Cu acord pentru modelul afișat, transmite mesajul, fapte locale relevante (înregistrări, decizii aprobate, rezumate de livrare) și până la 12 schimburi eligibile. Nu face citiri live în modul obișnuit. |
| **Verifică în cod și GitHub Projects** | Opțiune separată, debifată implicit. La trimitere, Prism citește registrul, repo-ul configurat în **Delivery settings** prin Git și boardul activ prin GitHub Projects MCP. Contextul transmis la IBM poate include fragmente de cod, subiecte de commit, titluri/stări de carduri și rezumate din Prism. |
| **Verifică sursele fără IBM** | Face aceleași citiri la cerere și arată metadate, acoperire și linkuri. Nu trimite la IBM și nu salvează un schimb în conversație. |

Verificarea folosește un eșantion: maximum 12 înregistrări, 8 decizii aprobate, 6 fragmente de cod, 12 commituri recente pe primul părinte și 12 carduri. Codul și istoricul sunt ancorate la același commit de pe ramura implicită (sau `main` pentru ținta runnerului). Repo-ul nu este dedus din conținutul unui card. Asocierea unui card cu un feature se bazează pe o legătură Prism salvată sau pe URL-ul exact al issue-ului cunoscut. PR-urile din dovezile salvate sunt istorice; verificarea Ask Prism nu le recitește live. Figma, Penpot și Azure DevOps nu intră în acest eșantion. O sursă indisponibilă sau o citire parțială nu demonstrează că o funcționalitate lipsește.

Acordul IBM se aplică modelului afișat în sesiunea deschisă și nu se restaurează după reîncărcarea paginii. Schimbarea modelului cere un nou acord; **Refresh AI status** doar recitește configurația. Răspunsurile cu surse externe rămân în transcript, dar nu sunt retransmise automat ca istoric la alte mesaje. Cererile de creare recunoscute sunt direcționate către **New feature**; Ask Prism nu creează feature-uri, nu publică și nu pornește runnerul. Propunerile vechi rămân consultabile în istoricul salvat.

## Configurează IBM

În [**Connectivity → AI settings**](https://localhost:5081/settings/mcp?tab=ai) există câte un profil pentru **IBM Consulting Advantage (ICA)** și **IBM Coding Agents**, comune proiectelor de pe PC. Pentru Ask Prism și wizard folosește **IBM Coding Agents → Issued for → OpenCode**, cu cheia emisă pentru clientul respectiv și un model aprobat. ICA și ceilalți clienți permit salvarea setărilor, dar nu sunt folosiți pentru aceste fluxuri. Salvarea profilului validează local câmpurile; **Test model** verifică separat un profil OpenCode printr-o cerere sintetică, fără date de proiect.

Pe Windows, cheile sunt protejate cu DPAPI pentru utilizatorul curent; API-ul nu returnează valorile. Poți schimba modelul pentru același client fără să reintroduci cheia. Pentru înlocuire folosește **Edit key**, iar pentru revocare mergi la furnizor; ștergerea din Prism elimină doar copia locală. Nu introduce secrete în mesaje sau briefuri.

**Cod de referință:** [ProjectChat.tsx](../web/src/ProjectChat.tsx), [AiSettings.tsx](../web/src/AiSettings.tsx), [ProjectChatSessions.cs](../src/DevPrism.Api/Ai/ProjectChatSessions.cs), [ProjectChatPlanning.cs](../src/DevPrism.Api/Ai/ProjectChatPlanning.cs), [ProjectChatEvidence.cs](../src/DevPrism.Api/Ai/ProjectChatEvidence.cs), [IbmProfileEndpoints.cs](../src/DevPrism.Api/Ai/IbmProfileEndpoints.cs).
