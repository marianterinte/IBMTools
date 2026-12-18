# Demo de echipă: conturi, comentarii și reguli de business

## 1. Provisionarea conturilor

Construiește [pachetul Prism](05-pornire-si-operare.md#1-construiește-pachetul) și aplică migrarea EF `TeamDemoWorkspace` pe baza dedicată. Seed-ul este separat de schema EF și se rulează explicit. În același PowerShell, furnizează `ConnectionStrings__DevPrism`, `DemoAuth__ManagerPassword` și `DemoAuth__DeveloperPassword` dintr-un store privat. Sunt necesare la crearea conturilor parole de 12–256 de caractere; la o reluare cu conturile existente nu mai sunt necesare. Nu furniza parole în argumentele de comandă.

```powershell
.\infra\seed-team-demo.ps1 -ProjectId '<GUID-ul proiectului DishRating deja configurat>' -PublishDirectory '.local/publish'
Remove-Item Env:DemoAuth__ManagerPassword,Env:DemoAuth__DeveloperPassword -ErrorAction SilentlyContinue
```

Pentru o bază demonstrativă nouă, aplică întâi migrările, apoi folosește `-CreateProject` cu un UUID ales pentru demo. Fără acel opțional, proiectul trebuie să existe deja. Seed-ul creează tranzacțional doar conturile și asocierile lipsă; nu schimbă parole, roluri deja salvate sau datele proiectului. Un rol incompatibil într-o asociere existentă oprește operația. Proiectele vechi rămân în DB și devin vizibile dacă au o apartenență explicită; nu sunt autoatribuite prin upgrade.

| Cont | Acces în demo |
|---|---|
| `manager@prism.demo` | Setările stației și ale proiectului atribuit: integrări, tracker, decizii, operații de livrare și preview. Acțiunile către furnizori păstrează aprobările proprii. |
| `developer@prism.demo` | Citește proiectul atribuit, boardul și livrarea; folosește comentariile, verificarea de rating și Ask Prism. Nu poate modifica setările proiectului sau executa publicări. |

Pornește pachetul și autentifică-te la `https://localhost:5081`. Folosește două profiluri de browser sau **Profile → Sign out** (bara de sus) între roluri. LED-ul indică disponibilitatea workspace-ului; meniul de profil afișează numele, rolul și starea **Online** când workspace-ul este disponibil. Cookie-ul local este `Secure` și `HttpOnly`; sesiunea durează cel mult 8 ore. Nu există înregistrare publică sau SSO. Providerii folosesc în continuare credențiale comune pe această stație, nu identitățile Prism. Demo-ul rămâne pe loopback și presupune conturi și surse dedicate.

**Pe stația demo:** ambele conturi sunt deja create în PostgreSQL și asociate proiectului **DishRating**. Pentru autentificare la [Prism](https://localhost:5081/), deschide [Conturi demo Prism — utilizatori și parole](conturi-demo-prism.local.md). Fișierul este versionat și conține în text clar doar parolele acestor două conturi de test Prism. Copia protejată prin Windows DPAPI este în `IBMTools/.local/team-demo-credentials.dpapi`.

### Adaugă un Developer din Admin dashboard

Contul **Manager** este adminul demo. Deschide **Admin dashboard** în meniul lateral, selectează proiectul și completează **Display name** și **Email**. Prism creează contul cu rolul Developer pe proiectul selectat și afișează o parolă inițială generată, o singură dată. Transmite parola în privat înainte să închizi confirmarea. Nu se trimite email automat. Conturile existente nu sunt modificate, iar schimbarea parolei nu face parte din demo. Nu este necesară o migrare nouă pentru această funcție.

**Verificat local:** în Chrome, pe o bază de test izolată, managerul a creat un Developer, iar noul cont s-a putut autentifica cu parola afișată și vedea proiectul. Reîncărcarea paginii nu a afișat parola din nou, iar o încercare cu același email nu a înlocuit parola inițială. Developerul nu a avut acces la dashboard; API-ul a răspuns `403` atât la listare, cât și la creare.

## 2. Scenariu de demo

1. Managerul deschide feature-ul și verifică deciziile, boardul sau livrarea disponibilă. Developerul deschide același feature și postează un comentariu în **Overview → Team discussion**.
2. Managerul vede autorul și poate răspunde. Comentariile sunt text simplu, locale în Prism; lista afișează ultimele 50. O discuție Ask Prism nouă rămâne personală; managerul poate accesa și transcripturile vechi fără autor.
3. Pentru proba deterministă, creează o înregistrare locală cu descrierea `Rating accepts only whole stars.`. În **Decision memory**, managerul creează și aprobă decizia `RATING-HALF-STARS` cu formularea `Rating allows half-star ratings.` (poți folosi și perechea `Ratingul acceptă doar stele întregi.` / `Ratingul acceptă jumătăți de stea.`). Pentru această probă, propozițiile trebuie să stea pe linii proprii.
4. În **Business rule check → Check local requirement**, arată candidatul, textul din cele două surse și reviziile lor. Alege **Confirm conflict** sau **Dismiss candidate**. Primul verdict pentru aceleași dovezi se păstrează în PostgreSQL; un alt verdict sau revizii schimbate cer reverificare. Lipsa unei reguli aprobate sau lipsa unui text care se potrivește nu confirmă compatibilitatea.
5. **Check GitHub main** este o probă distinctă, opțională. Citește fișierul `api/Program.cs` la commitul observat al repo-ului configurat și caută semnătura explicită `record RatingRequest(int Rating);`. Un rezultat candidat citează calea și commitul. Nu execută fișierul; algoritmul caută numai această semnătură, nu detectează reguli arbitrare sau un conflict dovedit. Proba locală nu depinde de repo, de model sau de RAG.

Detectorul începe deliberat cu un singur caz măsurabil. Pentru a evalua dacă merită `pgvector`, compară detecția pe formulări echivalente, reguli compatibile și excepții; măsoară ce ratează căutarea actuală și ce produce alarme false înainte de a adăuga căutare semantică. RAG vectorial nu este implementat în acest increment.

## 3. Review read-only al integrărilor

Pe 15 decembrie 2026 s-a verificat traseul **proiect → GitHub Projects/repo → verificare de surse fără IBM**, pe instanța demo deja pornită la 5081, înaintea activării noilor conturi. Rezultatele de furnizor sunt ale acelei configurații, nu ale buildului nou cu autentificare.

| Pas / sursă | Rezultat observat | Ce dovedește |
|---|---|---|
| **Check GitHub access** (`POST …/feature-plans/check`) | `Ready` pentru repo, cu SHA prezent; `ReadSucceeded` pentru board | Citire Git prin HTTPS a `main` și citire GitHub Projects prin MCP. Nu dovedește permisiuni de scriere. |
| **Verifică sursele fără IBM** (`POST …/chat/evidence/check`) | Registru `read`, cod și istoric Git `partial`, GitHub Projects MCP `read` | Colectare de dovezi pentru întrebare; repo-ul și istoricul sunt eșantioane. Nu s-a trimis o întrebare la IBM și nu s-a rulat implementarea. |
| **Penpot → Verifică fișierul** (`POST …/penpot-local/{selectionId}/inspect`) | `Ready`, fișier și revizie prezente | Citire live a API-ului Penpot local, nu MCP. |
| **DishRating** (`GET /api/health` prin preview) | HTTP `200` | Preview local disponibil; nu dovedește un rebuild sau un merge. |
| **Figma** | Profil `NotChecked`; proba pentru un frame a răspuns `409`, fără citire confirmată | Linkul poate fi folosit ca referință. Citirea Figma Remote MCP rămâne neconfirmată. |
| **Azure DevOps** | `EndpointRequired` | Nicio citire live în acest review. |

Pentru repetiție după instalarea buildului nou: conectează-te ca manager, verifică repo-ul și boardul, apoi ca developer deschide boardul și alege **Verifică sursele fără IBM**. Compară stările pe fiecare sursă. Deschiderea unui link de design, a issue-ului sau a PR-ului în instrumentul original nu este dovadă că Prism a citit conținutul prin adaptor. Dacă boardul nu răspunde, continuă scenariul cu registrul și comentariile locale.

Probele ulterioare sunt consemnate separat: [Penpot MCP a creat și recitit un frame pe un fișier temporar](10-design-feature-mcp-propunere.md#pornire-și-probă-mcp), iar [testul de reset DishRating](05-pornire-si-operare.md#demo-reset) a verificat curățarea GitHub și Prism cu trackerul și membrii păstrați. Aceste probe nu confirmă citirile Remote MCP Figma sau Azure DevOps.

## Contract și dovezi ale incrementului

- `/api/v1/auth/{login,session,logout}`: login cu parolă și limită de încercări, stare sesiune, logout. API returnează `401` fără sesiune, `403` pentru operație interzisă unui membru și `404` pentru proiect nedelegat. Readiness rămâne public pe loopback.
- `/api/v1/projects/{projectId}/features/{featureId}/comments` (`GET`, `POST`) și `/rating-conflict/{check,review}` sub același feature (`POST`). Autorul/reviewerul e stabilit de backend. Comentariile și verdictul nu se trimit la furnizori. Ștergerea feature-ului sau resetul proiectului demo șterg și aceste înregistrări.
- **Verified locally, DB sintetică:** upgrade aditiv de la `FeatureDeliveryWizard` la `TeamDemoWorkspace`, startup repetat fără DDL, seed repetat fără parole, login/logout, acces interzis pe proiect străin și setări doar pentru manager, izolare transcript, comentarii cu ambii autori și repo neconfigurat raportat separat. Verdictul a rămas salvat după restart; un verdict opus și o confirmare pe o decizie înlocuită au primit `409`. API-ul a fost rulat pe 5082 într-o copie izolată; aplicația demo existentă a rămas pe 5081.
- **Verified locally, Chromium:** login ca developer, comentarii vizibile în Overview, verdict salvat afișat după reverificare, controlul de aprobare ascuns și logout. Buildul .NET Release, `npm run lint` și `npm run build` au trecut. Detectorul din repo nu a produs un candidat verificat live în acest increment; proba pozitivă este cea pe cerința locală.

### Test E2E de autentificare

[Scenariul automat](../tools/e2e/team-auth.test.mjs) folosește Chrome instalat, Node.js și instanța Prism de la `https://localhost:5081`, cu certificatul HTTPS de încredere și conturile deja provisionate. Setează în terminal `PRISM_E2E_PROJECT_ID` cu UUID-ul proiectului demo și `PRISM_E2E_MANAGER_PASSWORD` / `PRISM_E2E_DEVELOPER_PASSWORD` din store-ul local. Din rădăcina `IBMTools`:

```powershell
npm.cmd --prefix tools/e2e ci
npm.cmd --prefix tools/e2e test
```

Pe 15 decembrie 2026, testul a trecut pe instanța demo de la 5081 (`1/1`): accesul anonim a primit `401`, managerul a putut deschide formularul de setări, developerul a putut vedea proiectul dar nu și setările, API-ul a refuzat salvarea pentru developer (`403`), iar după fiecare logout accesul la proiect a cerut din nou autentificare. Scenariul nu creează date demo și nu testează integrările externe.
