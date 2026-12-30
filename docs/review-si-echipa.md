# Review pe commit și lucru în echipă

Prism poate urmări un feature implementat în VS Code, Cursor, OpenCode sau alt editor. **Review & evidence** este tabul pentru PR-uri și dovezi de echipă; **Delivery** urmărește rularea și publicarea din runnerul Prism. Cele două fluxuri pot fi folosite separat.

## Fluxul de review

1. **Manager:** configurează repo-ul în **Delivery settings**, branch-ul țintă și, opțional, identitățile GitHub în **Monitoring → Team Activity → Team delivery settings**. Atribuie developerii în **Admin dashboard**. [Conturi și repetiție](demo-echipa.md).
2. **Autor:** creează o propunere în **Features**. Din **Review & evidence**, atașează PR-ul existent prin numărul lui și citește starea și checks pe head-ul observat. Atașarea nu schimbă nimic la furnizor. Poți face și review manual fără PR.
3. **Autor:** adaugă criterii cu dovadă **Manual**, **Automatic** sau **Both**. Pentru dovada automată alege check-ul relevant; un job generic de build nu dovedește o regulă de business. Alege colegul cu **Request review**.
4. **Reviewer:** deschide **Features → My reviews**, verifică ținta, mapează un check dacă e cazul și salvează verdictul manual, cu motiv. Prism îl etichetează **reviewer-reported**: nu certifică automat ce revizie rula într-un preview extern. Reviewerul desemnat aprobă dovezile; autorul nu-și aprobă propria propunere.
5. **Echipa:** citește verdictul, sursa și revizia. **Evidence approved in Prism** exprimă aprobarea dovezilor, independent de aprobările și merge-ul GitHub. Un conflict local nerezolvat sau o [decizie schimbată care cere revalidare](analiza-impactului.md) poate bloca aprobarea.

### Alegerea dovezii pentru fiecare criteriu

| Mod | Ce trebuie să existe în **Evidence on this target** | Exemplu |
|---|---|---|
| **Manual** | Reviewerul desemnat alege **Passed** sau **Failed**, completează **Review note** și apasă **Record verification**. Fără PR, observația rămâne locală, fără SHA. | Formularul de rezervare rămâne lizibil pe un ecran îngust. |
| **Automatic** | Criteriul are un **CI check** selectat, iar rularea observată pe head-ul PR-ului a trecut. Dacă selecția nu mai apare la recitire, UI afișează **Previously mapped check** în formular; examinează maparea actuală. | API-ul respinge o rezervare care se suprapune pentru aceeași sală. |
| **Both** | Sunt necesare și verificarea manuală, și check-ul CI. | Echipa verifică și codul de răspuns, și mesajul afișat utilizatorului pentru o rezervare respinsă. |

După **Save criteria**, folosește **Request review** pentru a desemna un alt membru al proiectului. **Approve evidence in Prism** este acțiunea finală a reviewerului. Dacă PR-ul se schimbă în timp ce review-ul este deschis, folosește **Refresh PR and checks** și repetă verificările necesare. **Recorded history** păstrează revizia, actorul și, când există, head-ul și ID-urile rulărilor CI.

## Ce face o dovadă istorică

- Un head nou cere dovezi pentru noul commit. Dovezile anterioare rămân în **Recorded history**. **Refresh PR and checks** recitește providerul; dacă accesul lipsește, ultima observație nu se prezintă ca dovadă curentă.
- Aprobarea este legată și de criteriile, mapările și rulările CI examinate. Un rerun CI poate cere un review nou chiar pe același SHA. Un check de pe commitul de squash, merge sau de pe alt head nu se aplică automat la head-ul analizat.
- O decizie legată explicit de criteriu se [revalidează după revizie](analiza-impactului.md). Dovezile istorice își păstrează actorul, data și ținta. O citire parțială a CI nu se afișează ca succes.

**Exemplu:** check-ul API dedicat confirmă validarea unui câmp gol pe SHA-ul afișat, dar aspectul formularului rămâne **Evidence needed** până la proba manuală. După un nou push, repetă verificarea pe noul head.

## Roluri și date comune

Administratorul stației gestionează credențialele comune; Managerul proiectului stabilește sursele și deciziile aprobate. Developerul atribuit poate lucra pe propunerea proprie, comenta și revizui unde este desemnat. Drepturile Prism și drepturile furnizorului rămân separate. **Team discussion** este comună pe feature; conversațiile Ask Prism noi sunt personale. Demo-ul este local, cu acces verificat pe proiect.
