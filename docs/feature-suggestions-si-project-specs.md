# Feature suggestions și Project Specs

## Feature suggestions

Deschide **Features → Feature suggestions** sau apasă **Suggested features** sub descrierea din **New feature**. Un manager folosește **Initialize context** pentru a aduna un eșantion din registru, decizii aprobate, Project Specs și cod de pe branch-ul configurat (`main` pentru runnerul gestionat), dacă este accesibil. Acest pas nu trimite date la IBM. **Data included in this request** arată ce se va trimite; fiecare apăsare pe **Generate suggested features** autorizează un singur apel IBM. Dacă repo-ul nu e accesibil, reautorizează repo-ul privat creat de Prism sau alege **Use registry only**. Un rezultat bazat pe registru nu confirmă codul.

Ideile apar pe carduri în **To explore**, **Saved as features** și, opțional, **Dismissed**. Apasă un card pentru a vedea specificația, criteriile, motivul și sursele în același dialog. IBM primește o țintă de patru idei distincte când sursele le susțin, cu maximum șase. Prism refuză referințele inventate, elimină duplicatele clare și semnalează suprapunerile probabile. **Batch sources** arată câte idei nu au trecut validarea sau filtrul de duplicate în loturile noi. Boardul afișează cel mai recent lot valid și îl păstrează dacă IBM nu răspunde.

După **Edit specification**, alege **Save as feature** pentru a salva brief-ul local sau **Save & implement feature** pentru a deschide wizardul direct în **Design**, cu titlul, descrierea și criteriile salvate. Poți atașa designul la același feature sau alege **Skip design**, apoi **Review plan → Start implementation**. Codul pornește doar după aprobarea planului. Linkurile la cod sunt fixate pe SHA; adoptarea unei idei bazate pe cod refuză un commit schimbat.

Contextul pregătit rămâne disponibil după generare și la redeschiderea paginii, pentru același utilizator și proiect, până la opt ore sau până la repornirea Prism. **Refresh context** aduce un snapshot nou fără apel IBM și fără să înlocuiască lotul salvat. Prism verifică modelul și sursele înainte de fiecare generare; dacă ceva s-a schimbat, cere un refresh. Un fragment sau o listă goală de potriviri nu dovedește că un comportament lipsește: o cerere `Done`, o verificare pe branch și un merge consemnat sunt semnale distincte.

## Project Specs: ce nu trebuie să se strice

În **Projects → Details → Project Specs** salvezi scopul produsului și până la opt comportamente de păstrat. De exemplu: „Catalogul afișează produsele existente. După adăugare, noul produs apare lângă cele existente; formularul nu înlocuiește lista.” Fiecare aprobare creează o revizie imuabilă cu motiv, autor și dată. Ai acces la **Revision history**; pentru a reveni la o regulă veche, aprobă o nouă revizie cu conținutul dorit.

Un plan nou fixează revizia aprobată. Runnerul primește scopul și regulile ca instrucțiuni de produs, iar în **Delivery** apar dovezile legate de revizia folosită și de commitul testat. **Publish** și **Merge** din Delivery sunt blocate dacă o verificare necesară lipsește, a eșuat sau aparține altei revizii. Dacă regulile se schimbă după publicarea PR-ului, **Run Project Specs checks** poate verifica din nou același commit, fără un apel AI sau o schimbare pe GitHub.

| Tip de regulă | Dovadă |
|---|---|
| **Automatic · API response contains text** | În runnerul .NET + React suportat, Prism reconstruiește API-ul din commitul testat în Podman izolat și verifică dacă un răspuns local `GET /api/...` conține textul așteptat. De exemplu, una dintre intrările inițiale din catalog trebuie să fie prezentă. O verificare indisponibilă nu este considerată trecută. |
| **Manual · preview or design** | Managerul verifică scenariul în preview-ul commitului testat și înregistrează confirmarea. Pentru catalog: vede lista inițială, adaugă un produs și verifică lista finală. Pentru design: verifică layoutul și stările care trebuie păstrate. Confirmarea rămâne distinctă de rezultatul automat. |

O verificare de text API acoperă doar acel răspuns. Teste UI automate pe mai mulți pași, comparația de screenshoturi și persistența de producție cer teste dedicate. Pentru merge direct în GitHub, folosește branch protection și checks obligatorii în CI. Fluxul chat vechi nu publică și nu face merge pentru proiecte cu Project Specs; verificarea din Prism se face în Delivery.

Contracte: [Arhitectură și API](arhitectura-si-api.md). Verificări: [Verificare](verificare.md).
