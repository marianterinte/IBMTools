# 04 — Implementare și validare

## Ordine propusă

| Increment | Ce livrăm | Criteriu de ieșire |
|---|---|---|
| **P0.0 — Stabilitate în timpul așteptării** | Stabilizăm mai întâi shell-ul, tabul fișei și refresh-ul boardului. Definim comportamentul la așteptare și revenire înainte să mutăm controalele. | Un refresh nu schimbă destinația sau nu aruncă un formular. Rezultatul necunoscut al unei scrieri nu este prezentat drept eșec sigur. Vezi [probele de latență](07-e2e-responsiveness.md). |
| **P0.1 — Creare și revenire** | **Features** stabil și **Board** distinct; un singur formular de cerere cu Project Brain; salvare locală înainte de design sau configurarea implementării. Refolosim `PageIntro`, `CreateDialog` și `EmptyState`. Adăugăm stil distinct de navigație și stări de feedback reutilizabile în fluxul atins. | Developer fără tracker, AI și runner salvează un draft, îl regăsește după refresh și nu vede opțiuni DishRating într-un proiect generic. Același rezultat se obține din Ask Prism fără să scrie din nou cererea. |
| **P0.2 — Review & evidence** | O singură intrare pentru dovezi. Începem cu o prezentare comună peste fluxurile actuale; păstrăm proveniența runner/CI/manual și drepturile existente. Legăm `Needs my review`, planul, PR-ul, preview-ul și istoricul. | Reviewerul vede ce lipsește și înregistrează rezultatul pe targetul corect. Un SHA nou invalidează dovezile aplicabile SHA-ului vechi, care rămân vizibile în istoric. |
| **P1 — Overview, setări și proiect nou** | `Needs your attention`, mutarea setărilor la proiect, rezultate de setup pe resursă, `Move to` cu motive clare pentru destinații nevalide. Aplicăm regulile din P0 în Design, Ask Prism și Monitoring. | Managerul remediază doar blocajul relevant; colegii ajung la acțiunile lor fără să știe cum este configurat proiectul. |
| **P2 — Finisarea sistemului vizual** | Extindem componentele și tokenurile verificate pe restul ecranelor; verificăm densitatea, temele și feedbackul din probe. | Eliminăm stilurile locale doar unde comportamentul echivalent este acoperit și accesibil. |

### Compatibilitate în timpul schimbării

- Inventariem înainte de migrare URL-urile din board, chat, review queue, raport și callbackurile OAuth. Linkurile existente `?view=prism`, `?view=review`, `?tab=delivery` și `?tab=team-review` trebuie să rămână funcționale. `/features/design` poate ajunge la editorul unic cu intenția de design păstrată, inclusiv `?revise=` pentru o iterație existentă. Ruta de implementare cu `?brief=` păstrează ID-ul și opțiunea de revenire. Nu redirecționăm un callback de autorizare înainte de a verifica datele necesare reluării.
- Refolosim fișele și aprobările existente; migrarea interfeței nu schimbă statusuri în GitHub, nu creează copii și nu reinterpretează dovezile runnerului ca verdicte manuale. Verificăm întâi dacă datele actuale permit un rezumat comun; orice criteriu care nu poate fi corelat este afișat cu proveniența proprie, nu deduplicat după text.
- Rollout pe proiectul demo și pe un proiect de alt domeniu, apoi extindere. Dacă noua navigație trebuie retrasă, rutele vechi trebuie să poată deschide aceleași fișe și drafturi salvate.

## Probe propuse în browser

Extindem [core, team și cumulative E2E](../../tools/e2e/README.md) pe o instanță și date izolate. Cazurile live cu furnizori și cele simulate se notează separat. O fixtură poate verifica ce vede utilizatorul, nu dovedește autorizarea reală sau un merge în GitHub.

| Scenariu | Dovada de acceptanță |
|---|---|
| **U1 — Proiect local, Developer** | Din New feature se salvează o cerere cu Project Brain indisponibil; după refresh rămân cererea și criteriile. Fără repo, AI, tracker sau runner. Features deschide același registru și după conectarea trackerului într-un test cu răspunsuri simulate. Back păstrează filtrele. |
| **U2 — Design acum și mai târziu** | Previziualizare generată, nepublicată, apoi salvată în Prism; refresh și fullscreen. Se alege un link de proiect fără copy/paste. Simulăm răspuns pierdut la crearea unui frame: UI cere verificare și nu creează al doilea frame. Se verifică separat o scriere reală pe o destinație de test aprobată dacă există capabilitate. |
| **U3 — Repo, Board, runner independent** | Repo accesibil / board fără grant / runner absent; invers: board autorizat și repo necitibil. Mesajele și CTA-urile diferă. Managerul revine din OAuth la aceeași confirmare neexecutată; Developerul nu primește o comandă fără drepturi. `main` lipsă sau repo gol nu apare ca „totul conectat”. |
| **U4 — Doi developeri, o dovadă incompletă** | A propune, atașează PR, cere review; B găsește rapid `Needs my review`, vede build verde și criteriul manual lipsă. Înregistrează verdictul pe SHA A. Refresh la SHA B cere reverificare. Aprobarea dovezilor nu face merge și nu confundă starea boardului. |
| **U5 — Ask Prism cu context și proveniență** | Se pleacă din fișă. „Ce mai lipsește?” rămâne despre acel feature. Răspunsul vede verdictul A, apoi explică de ce nu se aplică automat lui B. Cu surse parțiale, indică explicit ce a verificat. Cererea din chat precompletează editorul fără să salveze. |
| **U6 — Cumulativ, fără DishRating** | **RoomBooking:** listă → creare → respingerea suprapunerilor în aceeași sală → reprogramare. Fiecare pleacă de la revizia anterioară verificată și păstrează comportamentele precedente; confirmăm în preview SHA-ul fiecărui pas unde există runner. Pe un proiect fără runner repetăm crearea, asocierea PR și review-ul, fără a pretinde că Prism a generat codul. |
| **U7 — Board și accesibilitate desktop** | `Move to` funcționează la tastatură, iar drag-and-drop are același rezultat; coloana fără mapare nu acceptă mutarea și explică de ce. Pe fereastră normală, îngustată și cu zoom, parcurgem salvare, review și confirmare: focus vizibil, fără blocaj sau scroll orizontal la nivel de pagină. |
| **U8 — Proiect nou cu rezultat parțial** | Proiectul local se deschide chiar dacă o integrare opțională a eșuat. Reîncercarea confirmă resursele deja create, nu le dublează. Nicio alegere de stack nu implică runner gata configurat. |

## Cum aflăm dacă utilizatorii sunt mai mulțumiți

Facem un baseline pe UI-ul actual și repetăm aceleași sarcini pe propunere, cu 5–6 colegi, din ambele roluri, care nu au implementat fluxul. Folosim proiecte de test echivalente, alternăm ordinea dacă aceiași colegi trec prin ambele variante și nu le indicăm înainte ce buton să apese. Este o probă de utilizare, nu un studiu statistic.

| Sarcină pe care o dăm | Ce observăm | Țintă pentru pilot |
|---|---|---|
| „Salvează ideea și găsește-o din nou.” | Timp, click-uri până la salvare, intrări inutile în Settings, dacă știe unde s-a salvat. | ≥ 80% fără ajutor în cel mult 2 minute; nimeni nu are nevoie de integrare pentru salvare. |
| „Build-ul e verde. E gata de livrat?” | Dacă găsește criteriul lipsă, proprietarul pasului și SHA-ul; dacă deosebește aprobarea de merge. | ≥ 80% identifică criteriul și revizia în ≤ 60 s; orice confuzie repetată între build și aprobare se tratează înainte de extindere. |
| „Ai generat designul, dar Penpot nu scrie. Salvează și revino.” | Dacă poate continua local, dacă știe care obiect a fost salvat și dacă găsește linkul ulterior. | ≥ 80% fără ajutor; 0 scrieri neconfirmate sau duplicate în probele de recuperare. |
| „Mută cardul fără mouse; acum explică de ce nu se poate în proiectul de control.” | Reușita la tastatură; dacă mesajul indică grantul sau lipsa unui status configurat. | Acțiunea alternativă și remedierea identificate fără a încerca drag-and-drop. |

După fiecare sarcină întrebăm: **„Cât de ușor ți-a fost?”** (1–7) și **„Ce ai face în continuare?”**. Raportăm rezultatul împreună cu timpii, blocajele și eșecurile; nu ne bazăm pe scorul vizual sau pe impresia din demo. Dacă timpii scad, dar utilizatorul nu mai știe ce a salvat sau ce a aprobat, redesignul nu a trecut.
