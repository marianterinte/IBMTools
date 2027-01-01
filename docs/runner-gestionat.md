# Runner gestionat pentru proiecte .NET + React

Activitățile de echipă, Project Brain și review-ul pot funcționa fără runner. Pentru execuție locală, Prism poate pregăti un runner pentru un starter gestionat .NET + React și păstrează separat profilul demo DishRating.

## Configurații suportate

| Configurație | Ce poate face proiectul |
|---|---|
| **Local, fără integrare** | Creează proiect, adaugă membri, salvează feature-uri, criterii, decizii și comentarii, caută suprapuneri local, păstrează review manual. Dacă dovada este declarată, apare ca atare. Modelele AI și conturile la furnizori nu sunt condiții de intrare. |
| **Repo GitHub existent, stack la alegere** | Managerul selectează repo-ul și branch-ul țintă, Prism verifică accesul, developerii asociază PR-uri, iar Prism citește stări, revizii și checks. Protocolul Git/CI urmărește dovezile, fără reguli pentru limbaje sau directoare specifice. Boardul, designul și monitoringul sunt opționale. |
| **Repo GitHub nou** | Cu .NET, React, **Initialize starter app** și **Create private GitHub repo and board** selectate, confirmarea creează repo-ul privat și încearcă să publice starterul verificat, să pregătească runnerul local și să pornească preview-ul. Stările repo-ului, boardului și preview-ului sunt separate. |
| **Altă găzduire Git** | Linkuri de referință și review manual; verificarea automată a PR-urilor și checks este disponibilă pentru GitHub. |
| **Execuție locală și preview** | Runnerul gestionat de Prism acceptă starterul .NET + React publicat pentru proiect. Runnerul DishRating rămâne separat. Un repo existent poate folosi preview-ul CI sau linkul de lucru al echipei. |

## Setup complet și reluare din Prism

1. În **Projects → New project**, păstrează valorile implicite .NET, React și **Initialize starter app**. La integrări, selectează repo-ul privat și boardul GitHub și autorizează contul din Prism. Penpot și Grafana rămân opționale. **Create project** confirmă destinația exactă pentru publicarea inițială.
2. Prism adaugă codul numai într-un repo privat creat și verificat pentru acel proiect, cu un `main` care conține doar README. Păstrează README-ul și nu suprascrie cod existent. Starterul trece prin build și verificări de bază în Podman rootless, iar **App preview** afișează commitul rulat. Un preview în construcție nu este încă disponibil.
3. Dacă proiectul există deja sau un pas nu a fost confirmat, folosește **Project details → Delivery setup → Resume setup**. Dacă accesul a expirat, autorizează din Prism și apasă din nou **Resume setup**. Reluarea verifică pasul înregistrat, fără să recreeze proiectul sau să înlocuiască briefurile. Din feature-ul existent, folosește **Implement feature**.
4. Cu profilul IBM OpenCode configurat: **New feature → Review plan → Start implementation**. Planurile gestionate noi permit editarea `api/Program.cs`, `web/src/main.jsx` și crearea sau editarea `web/src/App.jsx`, modulelor `.jsx` și `.css` direct sub `web/src/pages/` și `web/src/components/`, plus modulelor `.cs` direct sub `api/Endpoints/`, `api/Services/`, `api/Contracts/`, `api/Domain/` și `api/Data/`. Limita este de 16 module pe fiecare parte și 96.000 de caractere cumulate în sursele editabile. Dependențele și configurația de build rămân fixe. Codul rămâne local până la aprobarea separată a publicării PR-ului.

**Standard Prism pentru codul generat:** planificarea și implementarea folosesc surse din commitul exact și evidențiază până la opt module existente ca posibilități de reutilizare, pe baza numelui fișierului și a termenilor cererii. `main.jsx` montează aplicația; paginile compun componente reutilizabile, iar dialogurile și stilurile noi au fișiere proprii. Pe backend, `Program.cs` configurează și înregistrează modulele, iar rutele, logica și datele au fișiere proprii când schimbarea le necesită. Un feature exclusiv UI nu are nevoie de fișiere API artificiale.

Înainte de build, **Checking source structure** verifică schimbările pentru UI nou în fișierele de intrare, mai multe componente React declarate la nivel de fișier, stiluri încorporate în JSX, dialoguri noi în afara componentelor și rute sau tipuri noi în `Program.cs`. O abatere blochează salvarea commitului testat; **Fix and rerun checks** folosește diagnosticul pentru a corecta aceeași implementare. Acestea sunt verificări de structură, nu o garanție că logica nu este duplicată sau că toate criteriile sunt îndeplinite. Profilul demo DishRating își păstrează lista proprie de fișiere.

Un plan deja aprobat păstrează domeniul de editare aprobat atunci. Pentru o implementare testată și încă neintegrată, **Delivery → Request adjustment** permite o refactorizare din commitul testat. Dacă implementarea a intrat deja în `main`, pregătește un feature de refactorizare pe noul `main`.

Workspace-ul runnerului este pe stația care a efectuat setup-ul. Grantul pentru repo este separat de conexiunea GitHub Projects, rămâne în memorie cel mult 30 de minute și se pierde la repornirea Prism. **App preview** afișează **Authorize GitHub repository access** dacă grantul lipsește, inclusiv după reload sau **Check status**. După acordul în GitHub, revii direct la același preview și alegi **Start preview** sau **Restart from main**. **App preview** rulează `main` verificat; pentru un branch de feature folosește preview-ul din **Delivery**. Dacă repo-ul are deja cod, folosește fluxul pentru repo-uri existente; acest setup nu migrează cod și nu modifică regulile de branch din GitHub.

## Reguli tehnice de reutilizare

- Datele și capabilitățile se rezolvă din proiectul activ: repo autorizat, branch țintă, membri, politica de AI, sursele și ce poate face fiecare adaptor. Dacă proiectul nu are o sursă, nu se cade pe profilul altui proiect. Aceeași verificare cu alt project ID nu poate citi alt repo printr-un link introdus arbitrar.
- Separă **modelul feature-ului și al dovezilor** de clienții providerilor și de workerul demo. GitHub și CI adaugă observații cu proveniență și identitate verificată. Observația providerului nu înlocuiește criteriile, deciziile sau verdictele. Sursele proiectului se pot schimba fără să rescrie istoria citită; pentru o sursă schimbată, vechile observații sunt istorice.
- Mapează feature, repo, PR, head și check prin identificatori expliciți. Tratează `404`, accesul revocat, quota, rezultatul parțial și repo-ul fără branch ca stări distincte pentru operator; la refuz de acces nu afișa conținut din cache unui membru care și-a pierdut dreptul. Un proiect existent fără aceste setări continuă să aibă acces la înregistrările proprii.
- **Ulterior:** dacă pilotul cere generare directă în Prism pentru mai multe stack-uri, definim profiluri acceptate explicit, cu build/test în mediu izolat, căi și permisiuni de scriere configurate și un contract separat de preview. Nu condiționăm valoarea Project Brain și a review-ului de acel runner.

## Proba că nu este hardcodat

Pe lângă DishRating, creăm **RoomBooking**, cu un repo GitHub cu branch țintă `trunk` și o aplicație mică Python sau alt stack diferit de .NET + React. Repo-ul conține un test de business pentru suprapunerea rezervărilor și un check CI dedicat. Echipa adaugă o decizie „O sală nu poate avea două rezervări în intervale care se suprapun”, asociază un PR făcut în IDE și citește rezultatul pe SHA. O cerere despre „rezervarea aceleiași săli în același interval” trebuie evaluată în raport cu regula și cu feature-ul sursă. O cerere pentru o **altă** sală la aceeași oră este control negativ.

[Starterul RoomBooking](../tools/demo/room-booking/README.md) folosește Node.js, include teste independente și workflow-ul de demo. Dacă GitHub raportează check-ul pe un commit de integrare diferit de head, Prism nu îl echivalează cu un check al head-ului; acoperirea lipsă rămâne explicită.

Aceiași pași de setup, căutare și review funcționează pentru ambele proiecte. Niciunul nu găsește feature-urile celuilalt prin căutarea automată. Proba eșuează dacă RoomBooking are nevoie de vreo configurație `Bootstrap` pentru DishRating, de un check cu numele `CreateDish`, de un repo prestabilit sau de modificarea codului Prism pentru a adăuga domeniul nou.
