# 05 — Proiecte noi, fără dependență de DishRating

**Prioritate P0.** A crea un proiect nou înseamnă că activitățile de echipă, Project Brain și review-ul pot funcționa cu resursele acelui proiect, fără ID, repo, branch, fișier, endpoint sau vocabular DishRating în logica produsului. Exemplul DishRating și configurația stației sunt date pentru demo.

## Suportul așteptat

| Configurație | Ce poate face proiectul |
|---|---|
| **Local, fără integrare** | Creează proiect, adaugă membri, salvează feature-uri, criterii, decizii și comentarii, caută suprapuneri local, păstrează review manual. Dacă dovada este declarată, apare ca atare. Modelele AI și conturile la furnizori nu sunt condiții de intrare. |
| **Repo GitHub existent, stack la alegere** | Managerul selectează repo-ul și branch-ul țintă, Prism verifică accesul, developerii asociază PR-uri, iar Prism citește stări, revizii și checks. Protocolul Git/CI urmărește dovezile, fără reguli pentru limbaje sau directoare specifice. Boardul, designul și monitoringul sunt opționale. |
| **Repo GitHub nou** | Din proiectul nou, leagă un repo aprobat, creat separat sau confirmat de wizardul V2. Un repo gol păstrează registrul funcțional; UI arată că lipsesc un commit de bază, un PR și/sau rezultate CI. Configurarea și citirea de PR sunt distincte de provisionarea repo-ului și a boardului. La o creare incertă în wizard, se verifică resursa inițială înainte de a repeta scrierea. |
| **Altă găzduire Git** | În P0, linkuri de referință și review manual; verificarea automată a PR-urilor și checks cere un adaptor confirmat. UI arată această limită în setup. |
| **Execuție locală și preview** | Starterul .NET + React și runnerul DishRating rămân opțiuni existente. Un proiect generic poate folosi preview-ul confirmat de CI sau linkul de lucru furnizat de echipă, etichetat după proveniență. Lipsa runnerului Prism nu blochează restul fluxului. |

## Reguli tehnice de reutilizare

- Datele și capabilitățile se rezolvă din proiectul activ: repo autorizat, branch țintă, membri, politica de AI, sursele și ce poate face fiecare adaptor. Dacă proiectul nu are o sursă, nu se cade pe profilul altui proiect. Aceeași verificare cu alt project ID nu poate citi alt repo printr-un link introdus arbitrar.
- Separă **modelul feature-ului și al dovezilor** de clienții providerilor și de workerul demo. GitHub și CI adaugă observații cu proveniență și identitate verificată. Observația providerului nu înlocuiește criteriile, deciziile sau verdictele. Sursele proiectului se pot schimba fără să rescrie istoria citită; pentru o sursă schimbată, vechile observații sunt istorice.
- Mapează feature, repo, PR, head și check prin identificatori expliciți. Tratează `404`, accesul revocat, quota, rezultatul parțial și repo-ul fără branch ca stări distincte pentru operator; la refuz de acces nu afișa conținut din cache unui membru care și-a pierdut dreptul. Un proiect existent fără aceste setări continuă să aibă acces la înregistrările proprii.
- **Ulterior:** dacă pilotul cere generare directă în Prism pentru mai multe stack-uri, definim profiluri acceptate explicit, cu build/test în mediu izolat, căi și permisiuni de scriere configurate și un contract separat de preview. Nu condiționăm valoarea Project Brain și a review-ului de acel runner.

## Proba că nu este hardcodat

Pe lângă DishRating, creăm **RoomBooking**, cu un repo GitHub cu branch țintă `trunk` și o aplicație mică Python sau alt stack diferit de .NET + React. Repo-ul conține un test de business pentru suprapunerea rezervărilor și un check CI dedicat. Echipa adaugă o decizie „O sală nu poate avea două rezervări în intervale care se suprapun”, asociază un PR făcut în IDE și citește rezultatul pe SHA. O cerere despre „rezervarea aceleiași săli în același interval” trebuie evaluată în raport cu regula și cu feature-ul sursă. O cerere pentru o **altă** sală la aceeași oră este control negativ.

[Starterul RoomBooking](../tools/demo/room-booking/README.md) folosește Node.js, include teste independente și workflow-ul de demo. Dacă GitHub raportează check-ul pe un commit de integrare diferit de head, Prism nu îl echivalează cu un check al head-ului; acoperirea lipsă rămâne explicită.

Aceiași pași de setup, căutare și review funcționează pentru ambele proiecte. Niciunul nu găsește feature-urile celuilalt prin căutarea automată. Proba eșuează dacă RoomBooking are nevoie de vreo configurație `Bootstrap` pentru DishRating, de un check cu numele `CreateDish`, de un repo prestabilit sau de modificarea codului Prism pentru a adăuga domeniul nou.
