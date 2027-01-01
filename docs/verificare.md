# Verificare și repetiție

## Trasee de verificat

| Unde | Ce poți face |
|---|---|
| **New feature**, **Design feature**, **Edit proposal** | **What already exists** caută automat și lexical în feature-urile aceluiași proiect, criteriile salvate și deciziile aprobate. Marchează candidații ca duplicat, suprapunere sau posibil conflict și citează sursa. Deschide un rezultat într-un tab separat ca să păstrezi draftul. |
| **What already exists / Team review → Project memory** | [**Analyze conflicts with AI**](conflicte-semantice.md) previzualizează fragmentele selectate local; **Send these excerpts to IBM** cere acord separat pentru lot și model. Serverul verifică citatele, iar echipa consemnează verdictul pe un feature salvat. Sugestia semantică nu blochează singură livrarea. |
| **New feature → Design → Project fit** | [Proba Piese auto](../tools/e2e/feature-design-context.test.mjs) verifică faptul că o cerere de adăugare produs găsește feature-ul de adăugare și exclude căutarea de produse. Verifică și cele două apeluri (evaluare, apoi specificație) cu fragmente Git fixate la commit și respingerea unei citări inventate. Răspunsurile modelului sunt simulate. |
| **Admin dashboard → Assign an existing developer** | Managerul poate atribui un cont existent altui proiect prin email, fără să îi schimbe parola. |
| **Features → My proposals / My reviews** | Developerul își găsește propunerile și cererile de review alocate. Poate crea și revizui un record local fără runner. Poate propune o decizie din **Overview**; aprobarea rămâne la Manager. |
| **Feature → Team review** | Autorul atașează un PR existent după număr, configurează criterii cu dovadă manuală, automată sau ambele și alege un coleg pentru review. Colegul poate verifica maparea la un check CI, salva verdictul manual și aproba dovezile. La un head nou, rezultatele vechi rămân în istoric. Dacă verificarea lexicală găsește un posibil conflict nerezolvat, Managerul îl examinează înainte de aprobarea dovezilor. |
| **Decision memory → Analyze impact** | [Previzualizarea impactului](analiza-impactului.md) pe un draft salvat separă criteriile legate explicit de candidații neconfirmați, fără să schimbe dovezile. |
| **Team review → Decision links** | Managerul sau reviewerul desemnat confirmă legătura dintre o decizie aprobată și un criteriu. După aprobarea unei noi revizii a regulii, revalidează criteriul legat, justificând că sensul nu s-a schimbat sau cerând probe noi. Aprobările anterioare rămân în **Recorded history**. |
| **Ask Prism** | Întrebarea „Impact decizie BOOKING-GAP v2” folosește cheia și revizia reale pentru a citi aceleași legături și dovezi, fără IBM sau MCP. Citirea unui board salvat prin MCP este o acțiune separată; vezi [scenariile de prezentare](prezentare-mcp.md). |
| **Monitoring → Team Activity** | Managerul vede contribuții per proiect sau pentru proiectele administrate și poate filtra după perioadă, persoană și tip. Developerul vede propriul raport. Raportul folosește numai activitatea înregistrată și PR-urile asociate. |

## Setup pentru o stație de test

1. Construiește frontendul și pachetul API folosind [runbook-ul Windows](operare-windows.md). Aplică toate migrările, inclusiv `20261230222600_FeatureTrackerSync` pentru coada de sincronizare și setarea trackerului. Feature-urile anterioare rămân accesibile, iar cele fără autor înregistrat nu sunt atribuite retroactiv.
2. Intră ca Manager, alege un proiect dedicat și adaugă sau atribuie doi Developeri. Pentru fluxul fără runner, sunt suficiente proiectul și conturile. Configurează repo-ul GitHub în **Delivery settings** pentru a atașa PR-uri. În **Monitoring → Team Activity → Team delivery settings** poți configura branch-ul țintă (de exemplu `trunk`) și asocia conturile GitHub pentru raport.
3. Repo-urile publice se citesc fără credential de provider. Pentru un repo privat, operatorul injectează un credential GitHub limitat la **metadata, pull requests și checks, doar citire**, prin `TeamDelivery__GitHubReadToken`, și aprobă destinația exactă în `TeamDelivery__PrivateRepositories__<project-guid>=owner/repo`. O schimbare din UI nu poate redirecționa credentialul către alt repo. Folosește un store privat; setup-ul OAuth pentru GitHub Projects este separat.
4. Pentru comparația semantică live, configurează un [model aprobat IBM Coding Agents → OpenCode](ask-prism.md#configurează-ibm). Funcția este activă implicit pe proiect; trimiterea fragmentelor cere confirmare. Verificarea lexicală și raportul de impact funcționează fără model.

## Repetiția cu trei conturi

1. Dev A creează un record din **New feature → Next → Skip design → Save feature**. Dev B formulează o cerere similară și vede sursa în **What already exists**. Dacă decide să continue cu o extindere, salvează propunerea și înregistrează relația din **Team review → Project memory**.
2. Pe o propunere pregătită, autorul atașează un PR cu un check CI. În **Team review** salvează un criteriu automat și unul manual, apoi solicită review. Reviewerul deschide **Features → My reviews**: CI poate fi verde, dar criteriul manual rămâne neacoperit.
3. Reviewerul înregistrează proba manuală pe head-ul observat și aprobă dovezile. Dacă head-ul se schimbă, **Refresh PR and checks** încarcă noua revizie, iar vechiul verdict rămâne disponibil în **Recorded history**. Aprobarea se reverifică la GitHub înainte de salvare și este distinctă de merge.
4. Managerul deschide **Team Activity** și urmărește numerele până la feature, PR sau verificare. Conturile GitHub fără asociere explicită nu primesc credit automat.

## Ce a fost verificat

- **Local, PostgreSQL izolat:** migrarea, autentificarea cu trei conturi, creare de propunere, candidați la duplicat și conflict, queue de review, verdict manual, refuzul unei revizii vechi, raportul individual și izolarea între proiecte. Un conflict nerezolvat a oprit aprobarea, Developerul nu l-a putut respinge, iar rezoluția Managerului a permis continuarea. Editarea ulterioară a propunerii a făcut aprobarea istorică.
- **Chrome, instanță izolată:** verificare automată în wizard, salvare ca Developer, verificare și aprobare de către coleg, raportul Managerului și vederea proprie a Developerului.
- **Fixture GitHub:** PR pe `trunk`, check CI verde pe head-ul A, criteriu manual încă deschis, atribuire prin identitatea GitHub și refuzul aprobării vechi după trecerea la head-ul B. Fixture-ul a răspuns în locul GitHub; nu dovedește accesul unui repo real.
- **GitHub REST live, doar citire:** pe o instanță și o bază de test separate, Prism a atașat PR-ul public DishRating #34, a observat merge-ul și head-ul `631b6704933a`. Endpointul Check Runs a răspuns cu zero checks pentru acel head; proba nu dovedește un rezultat CI verde live.
- **RoomBooking:** [starter local și workflow de exemplu](../tools/demo/room-booking/README.md), cu teste pentru suprapunere, camere diferite, intervale adiacente și cereri invalide.

### Regresii după review

- **Chrome, PostgreSQL izolat:** 9 verificări trecute, 0 eșuate, 3 scenarii live omise. Suitele acoperă autentificarea și rolurile, salvarea brief-ului și a draftului, recuperarea canvasului cu Figma/Penpot simulate, respingerea confirmărilor depășite pentru board/merge și [fluxul de echipă](../tools/e2e/team-v3.test.mjs).
- **API cu fixture GitHub:** aprobarea rămâne legată de rulările CI examinate. Un rerun reușit pe același SHA cere un nou review; un răspuns CI parțial nu mai poate acoperi criteriul automat. Schimbarea head-ului păstrează rezultatele istorice fără să le aplice noii revizii.
- **API cu PostgreSQL izolat:** două reguli în conflict de pe același feature pot fi revizuite separat; rezolvarea uneia nu permite aprobarea cât timp cealaltă este deschisă. Verdictul manual cere o alegere explicită.

### Conflicte semantice și impact

- **Chrome și PostgreSQL izolate: 2 trecute, 0 eșuate, 0 omise.** Rularea separată a inclus fluxul de reguli de business și review-ul de echipă. Comparația a folosit un model simulat și a verificat consimțământul, citatele literale, respingerea citatelor inventate și a rezultatelor depășite, precum și permisiunile pentru verdict.
- Proba de impact a verificat previzualizarea fără scrieri, revalidarea doar a criteriului legat, păstrarea aprobării istorice, o nouă aprobare după reverificare și răspunsul factual din Ask Prism. Nu a verificat IBM sau MCP live și nu a modificat instanța demo. Pentru reproducere, vezi [suita de conflicte și impact](../tools/e2e/README.md#conflicte-semantice-și-impact).

### Preview, ajustare și board GitHub

- Regresiile wizardului verifică salvarea locală fără plan, restaurarea draftului după reload, păstrarea designului pentru review, pregătirea planului pe brief-ul salvat și aprobarea separată a publicării. [Comenzi și condiții de rulare](../tools/e2e/README.md). Acoperirea din test nu reprezintă un rezultat de rulare.
- **Chrome, Git și Podman — 2/2, 31 decembrie 2026:** [livrarea gestionată](../tools/e2e/managed-delivery.test.mjs) a verificat un `main.jsx` care montează aplicația, pagina și componenta din fișiere separate, preview-ul commitului testat și citirea modulelor din `main` la un plan ulterior. [Scenariul de ajustare](../tools/e2e/managed-adjustment.test.mjs) a verificat refuzul unui edit la `package.json`, recuperarea după un build eșuat și publicarea unui modul footer în același PR. GitHub și modelul IBM au fost simulate.
- **Chrome cu API simulat — 28/28, 30 decembrie 2026:** [regresiile desktop](../tools/e2e/desktop-responsiveness.test.mjs) au trecut, inclusiv progresul la pornirea Podman, reverificarea automată în wizard fără App preview și progresul la reverificare când conexiunea rootless nu răspunde. Testele nu pornesc Podman real.
- **Chrome și PostgreSQL izolat:** `pwsh -NoProfile -File tools/e2e/run-business-rules.ps1 -TrackerOnly` a verificat sincronizarea la salvare, recuperarea după pierderea răspunsului MCP la adăugarea cardului, `Mark done` și `Reopen` pe același issue, importul repetabil și schimbarea la `Done` a unui card importat. Scrierile GitHub REST și MCP au fost simulate; accesul la un board live nu a fost verificat.
- **Setarea inițială și navigarea:** proba `-TrackerOnly` a confirmat că un proiect nou cu board GitHub pornește cu sincronizarea activă și respectă dezactivarea explicită la creare. Testele Chrome cu API simulat au verificat bifa din wizard și accesul la **Tracker settings** din **Features** și **Connections → GitHub Projects**.
- **Design și implementare:** `run-cumulative.ps1 -RegressionOnly`: 49 trecute, 0 eșuate, 2 probe IBM live omise. [Proba Piese auto](../tools/e2e/feature-design-context.test.mjs) verifică payloadurile de specificație și schiță cu PostgreSQL izolat, un repo Git sintetic și răspunsuri IBM simulate. [Proba de handoff](../tools/e2e/penpot-handoff.test.mjs) verifică boardul, CSS-ul și tokenii pe un API de plugin simulat. Separat, `run-cumulative.ps1 -RegressionOnly -PenpotLive`: 1 trecut, 0 eșuate; verifică în Penpot real crearea proiectului și a unui singur fișier implicit, frame-uri distincte în același fișier, redeschiderea după reload și [reutilizarea asseturilor și snapshotul planului](design.md#pornire-și-probă-mcp). Răspunsul IBM este simulat.
- **Design dintr-un feature existent:** 34/34 teste Chrome desktop cu API simulat, inclusiv aprobarea și afișarea linkului exact după reload. `run-cumulative.ps1 -RegressionOnly -PenpotLive` a verificat și fluxul complet în Chrome, PostgreSQL izolat și Penpot local real: generare cu IBM simulat, salvare locală cu editorul deconectat, reconectare, salvare și atașare, reload în Prism și editarea textului din frame-ul deschis prin link.
- **Salvare directă fără editor:** `run-cumulative.ps1 -RegressionOnly -PenpotLive` a salvat cu tokenul unui cont de test în Penpot 2.20 real, cu editorul închis. Chrome a salvat din feature, a reîncărcat Prism și a deschis linkul exact; textul din frame a fost editabil. API-ul a confirmat și atașarea unui frame la un brief nou. Modelul IBM a fost simulat.
- **New project → New feature → Design → Implement:** `run-business-rules.ps1 -PenpotJourney` — 1 trecut, 0 eșuate. Chrome a salvat direct în Penpot real cu editorul închis, a redeschis frame-ul atașat și a verificat că straturile acestuia au ajuns în cererea de implementare. Verificările runnerului au trecut și Chrome a confirmat rezultatul în preview-ul Podman al commitului `d724b6b95109`. IBM și GitHub au fost simulate.

### Limite rămase

- Project Brain caută automat local, lexical, cu semnale de negație. Comparația semantică la cerere analizează numai fragmentele selectate lexical; nu caută semantic în toate sursele și nu deduce comportamentul din cod. Un candidat cere verdict uman. Calitatea pe corpusul propus de minimum 24 de cazuri și o probă IBM live rămân de măsurat.
- Raportul de impact acoperă legăturile confirmate din proiect. Lipsa unei legături nu dovedește lipsa impactului, iar candidații neconfirmați nu modifică starea dovezilor.
- PR-urile se atașează explicit. Citirea folosește GitHub REST și Check Runs pe SHA, iar Prism nu atribuie un build generic drept test de business fără o mapare explicită. Verdictul manual înregistrează declarația reviewerului pe ținta observată; Prism nu certifică automat SHA-ul buildului dintr-un preview extern.
- Repetiția live pe un repo RoomBooking cu CI real, măsurătorile de utilizare și cazul live de provider privat rămân deschise. Scenariile de test au rulat separat de stația de demo.

## Probe Remote MCP

Citirile autentificate din Prism pentru Azure DevOps și Figma Remote MCP rămân neconfirmate în probele consemnate aici. Pentru fiecare, alege o resursă demo autorizată, verifică accesul în instrumentul original, apoi folosește [profilul și verificarea sursei din Prism](conectivitate.md#configurează-și-verifică). Notează data, transportul, permisiunea, rezultatul, identitatea sursei și dacă providerul a furnizat o revizie. Nu folosi un răspuns REST, un fixture sau descoperirea tool-urilor ca dovadă a citirii MCP live.

Pentru o probă izolată Azure DevOps, rulează `dotnet run --project tools/DevPrism.AdoMcpProbe -c Release` într-un terminal interactiv, cu un client public Entra aprobat (`http://localhost`, `wit.read`). Selectează un work item demo, confirmă `READ` și autentifică-te în browser. Proba nu scrie la furnizor, iar succesul ei nu înlocuiește proba din Prism.
