# 08 — Implementare și repetiție

## Operațiuni disponibile în acest increment

| Unde | Ce poți face |
|---|---|
| **New feature**, **Design feature**, **Edit proposal** | **What already exists** caută după o pauză în feature-urile aceluiași proiect, criteriile salvate și deciziile aprobate. Marchează candidații ca duplicat, suprapunere sau posibil conflict și citează sursa. Deschide un rezultat într-un tab separat ca să păstrezi draftul. |
| **Admin dashboard → Assign an existing developer** | Managerul poate atribui un cont existent altui proiect prin email, fără să îi schimbe parola. |
| **Features → My proposals / My reviews** | Developerul își găsește propunerile și cererile de review alocate. Poate crea și revizui un record local fără runner. Poate propune o decizie din **Overview**; aprobarea rămâne la Manager. |
| **Feature → Team review** | Autorul atașează un PR existent după număr și configurează criterii cu dovadă manuală, automată sau ambele. Alege un coleg pentru review. Colegul poate verifica maparea la un check CI, salva verdictul manual și aproba dovezile. La un head nou, rezultatele vechi rămân în istoric. Dacă memoria găsește un posibil conflict nerezolvat, Managerul îl examinează înainte de aprobarea dovezilor. |
| **Monitoring → Team Activity** | Managerul vede contribuții per proiect sau pentru proiectele administrate și poate filtra după perioadă, persoană și tip. Developerul vede propriul raport. Raportul folosește numai activitatea înregistrată și PR-urile asociate. |

## Setup pentru o stație de test

1. Construiește frontendul și pachetul API folosind [runbook-ul Windows](../Documentation%20V2.0/05-pornire-si-operare.md). Aplică migrarea aditivă `20261220060143_TeamDeliveryWorkspace` pe baza aleasă pentru V3. Feature-urile anterioare rămân accesibile, iar cele fără autor înregistrat nu sunt atribuite retroactiv.
2. Intră ca Manager, alege un proiect dedicat și adaugă sau atribuie doi Developeri. Pentru fluxul fără runner, sunt suficiente proiectul și conturile. Configurează repo-ul GitHub în **Delivery settings** pentru a atașa PR-uri. În **Monitoring → Team Activity → Team delivery settings** poți configura branch-ul țintă (de exemplu `trunk`) și asocia conturile GitHub pentru raport.
3. Repo-urile publice se citesc fără credential de provider. Pentru un repo privat, operatorul injectează un credential GitHub limitat la **metadata, pull requests și checks, doar citire**, prin `TeamDelivery__GitHubReadToken`, și aprobă destinația exactă în `TeamDelivery__PrivateRepositories__<project-guid>=owner/repo`. O schimbare din UI nu poate redirecționa credentialul către alt repo. Folosește un store privat; setup-ul OAuth pentru GitHub Projects este separat.

## Repetiția cu trei conturi

1. Dev A creează un record din **New feature → Save local record**. Dev B formulează o cerere similară și vede sursa în **What already exists**. Dacă decide să continue cu o extindere, salvează propunerea și înregistrează relația din **Team review → Project memory**.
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

- **Chrome, PostgreSQL izolat:** 9 verificări trecute, 0 eșuate, 3 scenarii live omise. Suitele acoperă autentificarea și rolurile, salvarea brief-ului și a draftului, recuperarea canvasului cu Figma/Penpot simulate, respingerea confirmărilor depășite pentru board/merge și [fluxul V3 de echipă](../tools/e2e/team-v3.test.mjs).
- **API cu fixture GitHub:** aprobarea rămâne legată de rulările CI examinate. Un rerun reușit pe același SHA cere un nou review; un răspuns CI parțial nu mai poate acoperi criteriul automat. Schimbarea head-ului păstrează rezultatele istorice fără să le aplice noii revizii.
- **API cu PostgreSQL izolat:** două reguli în conflict de pe același feature pot fi revizuite separat; rezolvarea uneia nu permite aprobarea cât timp cealaltă este deschisă. Verdictul manual cere o alegere explicită.

### Limite rămase

- Project Brain folosește căutare lexicală și semnale de negație, cu acoperire afișată. Nu există încă scorul măsurat pe setul de 24 de cazuri, căutare semantică, reguli structurale despre actori/excepții sau inferență a funcționalității din cod. Un candidat cere verdict uman.
- PR-urile se atașează explicit. Citirea folosește GitHub REST și Check Runs pe SHA, iar Prism nu atribuie un build generic drept test de business fără o mapare explicită. Verdictul manual înregistrează declarația reviewerului pe ținta observată; Prism nu certifică automat SHA-ul buildului dintr-un preview extern.
- Repetiția live pe un repo RoomBooking cu CI real, măsurătorile de utilizare și cazul live de provider privat rămân deschise. Scenariile de test au rulat separat de stația de demo.
