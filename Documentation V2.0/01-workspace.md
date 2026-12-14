# Workspace, Features și decizii

## Proiecte și navigare

1. Deschide Prism la [https://localhost:5081](https://localhost:5081). Când baza este `ready`, autentifică-te cu unul dintre [conturile provisionate](09-demo-echipa.md). Vezi numai proiectele atribuite contului.
2. În **Projects**, alege un proiect sau creează unul cu **New project** (nume și slug unic). Crearea nu contactează furnizori.
3. **Features** este ecranul de lucru. **Connectivity/Connections** configurează conturile, profilurile și sursele; **Delivery settings** salvează stack-ul și repo-ul țintă; **App preview** arată runtime-ul demo. **Sync** afișează jurnalul local de încercări, fără să declanșeze o sincronizare. **Ask Prism** folosește proiectul activ, inclusiv când este deschis din Settings.

## Registru și tracker

- **Fără tracker activ:** **Features** deschide registrul local. Ca să adaugi un element fără furnizori sau cheie AI, alege **New feature → Save local record** și selectează **Feature** sau **User Story**. Ambele au același spațiu de chei pe proiect. Caută după nume, cheie ori descriere și filtrează după tip; lista este paginată.
- **Cu tracker activ:** **Features** deschide trackerul; **Prism features** deschide în continuare registrul. Salvează mai întâi o sursă în **Connections**, apoi alege-o în **Tracker settings**. Există cel mult un tracker activ; **No active tracker** îl dezactivează fără să șteargă înregistrările sau asocierile. GitHub Projects v2 este listabil; pentru Azure DevOps se poate selecta un proiect și deschide originalul, dar nu există listare de board în Prism. Un work item Azure individual sau un design nu poate fi tracker.
- **GitHub board:** Prism afișează până la 200 de carduri grupate după **Status**, fără să reproducă filtrele/layoutul unei vederi GitHub. Recitește boardul la deschidere, la revenirea în fereastră, după schimbări de livrare și la aproximativ 90 s cât boardul este vizibil. O eroare de acces nu schimbă trackerul în modul local. Ai și **Refresh board**.
- **Asocieri:** dintr-un card nelegat, **Link existing feature** leagă o înregistrare, iar **Add Prism details** deschide un formular precompletat pentru a crea local și asocia în aceeași tranzacție. Se pot lega doar carduri observate recent pe boardul activ (dovada expiră după 15 min sau după restart). Asocierea păstrează identitatea, titlul observat și momentul citirii; **Unlink** șterge doar legătura Prism. Pentru a șterge o sursă asociată, dezactiveaz-o întâi ca tracker și elimină legăturile dependente.
- **Open pull requests:** pe trackerul GitHub, lista arată până la 30 de PR-uri deschise, inclusiv drafturi, dacă proiectul și repo-ul corespund profilului de livrare dedicat. Un PR asociat deschide **Delivery**; unul neasociat rămâne vizibil cu link la GitHub, fără acțiune de merge în Prism. Citirea unei liste sau legarea unui card nu importă și nu rescrie registrul.

## Pagina unui feature

**Overview** afișează descrierea sau brief-ul, asocierile la carduri și memoria deciziilor. **Delivery** apare pentru un feature cu livrare și este afișată implicit când există un PR confirmat; **Design** apare dacă există o referință atașată. Issue-ul, PR-ul și coloana boardului se citesc separat: un card `Done` nu dovedește că PR-ul a fost integrat. În Delivery, issue/PR se recitesc la aproximativ 60 s, iar boardul la 90 s cât vederea este activă; erorile pot încetini sau suspenda reîmprospătarea automată. Un record simplu dintr-un proiect fără tracker poate oferi handoff manual **Issue → code → draft PR**: pregătește câmpuri și linkuri, nu publică.

În **Decision memory**, salvezi un draft cu o cheie, o formulare și o justificare, apoi aprobi revizia exactă. Modificarea se face printr-o revizie nouă; textul versiunilor anterioare rămâne neschimbat. Aprobarea mută versiunea anterioară în `Superseded`, dacă versiunea de bază încă este cea revizuită. Deciziile aprobate pot fi incluse drept context în Ask Prism și în planul de implementare. Nu există verificare automată de derivă între surse.

**Delete** din registru cere confirmarea elementului și a reviziei. Șterge înregistrarea și asocierile/deciziile ei locale, nu conversații sau resurse externe. Un record cu livrare sau aprobare salvată în chat nu este eligibil pentru ștergere individuală. [Demo reset](05-pornire-si-operare.md#demo-reset) este separat.

**Cod de referință:** [ProjectWorkspace.tsx](../web/src/ProjectWorkspace.tsx), [FeatureWorkspace.tsx](../web/src/FeatureWorkspace.tsx), [ProjectBoard.tsx](../web/src/ProjectBoard.tsx), [FeatureEndpoints.cs](../src/DevPrism.Api/Features/FeatureEndpoints.cs), [DecisionEndpoints.cs](../src/DevPrism.Api/Features/DecisionEndpoints.cs), [FeatureBoardLinkEndpoints.cs](../src/DevPrism.Api/Features/FeatureBoardLinkEndpoints.cs).
