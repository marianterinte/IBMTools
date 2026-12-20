# 02 — Navigație, ecrane și fluxuri propuse

## Concept: proiectul îți spune ce e de făcut, fișa îți arată dovezile

Scenariul principal: **Developer A propune → Prism găsește context → A implementează → Developer B verifică → echipa poate explica ce a livrat**. Managerul configurează proiectul și intervine când e nevoie de o decizie sau de o permisiune. Niciun rol nu trebuie să deschidă o setare doar ca să afle de ce e blocat un pas.

### 1. Navigația

| Loc | Conținut și comportament propus |
|---|---|
| **Projects** · global | Listă și selector. Același nume de proiect rămâne vizibil la creare, review și resetarea filtrelor. Profilul arată nume, rol, `Workspace online` și `Sign out`. Administrarea stației e separată și apare numai celor care au acces. |
| **Overview** · proiect | Destinație propusă la intrarea în proiect: **Needs your attention**, **In progress** și **Recently delivered**. Fiecare rând spune *ce*, *cine* și *următorul pas*. Lista `Needs your attention` arată, de exemplu, review-uri atribuite pentru Developer și blocaje de configurare acționabile pentru Manager. Evităm dashboardul cu numere fără link. |
| **Features** | Registrul Prism. Filtre rapide: `All`, `My proposals`, `Needs my review`, `Delivered`; `Archived` în filtrul de stare. **Board** este o vedere vecină, cu numele trackerului și lista/Kanban. Dacă nu există tracker, descrie opțiunea de configurare, fără să schimbe destinația implicită. |
| **Ask Prism** | Întrebări despre proiect, cu feature-ul fixat când ai venit de pe fișa lui. Răspunsul separă surse verificate, memorie locală și informație neverificată. O cerere de creare duce către editorul unic, cu textul precompletat și editabil; conversația nu salvează și nu publică feature-ul în locul utilizatorului. |
| **Tools** | `Code`, `App preview`, `Monitoring`. Code rămâne previzualizare și navigare, cu link către repo/IDE când e nevoie. În Monitoring păstrăm **Logs**, **Development costs**, **Team activity**; graficele și totalurile duc la evenimentele din spate. Disponibilitatea preview-ului ține de proiect și revizie. |
| **Project settings** | `Integrations`, `Delivery`, `People & permissions`, `Sync history` (diagnostic). Folosirea zilnică rămâne posibilă cu configurare parțială. Setările pentru identități și branch ies din raportul Team Activity. Operațiile de ștergere/reset au zonă distinctă și afișează exact ce se atinge. |

Exemplu de prim ecran, pentru Developer B:

```text
RoomBooking / Overview                                      [New feature]

Needs your attention
  Prevent overlapping bookings       Verify one criterion   [Open review]

In progress
  Reschedule a booking               Dev A · PR #42 opened  [Open feature]

Recently delivered
  Create a booking                   Merged Dec 18 · PR #38
```

Listele de acțiuni folosesc date consultabile cu drepturile rolului curent. Dacă lista de review-uri nu se poate încărca, arată `Couldn’t load your review queue` și `Retry`; nu arată `You’re all caught up`. Overview se adaugă după ce există legături fiabile către destinațiile din Features și Review.

### 2. Un singur început: New feature

```text
RoomBooking / Features / New feature                         [Back to features]

What should change?                       What already exists
[Reject overlapping bookings…       ]     Possible conflict: Booking policy v3
[Add an acceptance criterion        ]     “Bookings can overlap in different rooms.”
                                          18 records checked locally · [View source]
Draft not saved                                             [Save draft in Prism]
```

1. **Scrie cererea.** Câmpuri minime: titlu, problema sau schimbarea dorită. Criteriile se pot adăuga acum sau pe fișa salvată. Salvează draftul cu sau fără AI, design, repo ori tracker. Închidere cu modificări nesalvate → `Keep editing` / `Discard unsaved changes`. După salvare, URL-ul identifică fișa; refresh și link direct păstrează rezultatul. Nu promitem autosave înainte să existe.
2. **Vezi ce există.** Project Brain sugerează `Possible duplicate`, `Possible conflict` sau `Related work`. Arată fragmentul, tipul sursei, revizia și câte înregistrări a verificat. Pentru duplicat, `Open existing feature` și `Continue this draft` sunt ambele posibile, fără pierderea textului. Lipsa unei potriviri este valabilă doar pentru sursele verificate. Dacă Project Brain e indisponibil, utilizatorul poate salva.
3. **Alege ce urmează, pe fișa salvată.** Opțiuni: `Add a design`, `Plan implementation` (unde e disponibilă) sau `Attach pull request`. `Review in Prism` este disponibil și pentru verificare manuală fără commit, cu această limită vizibilă. Nu introducem un pas obligatoriu pentru Penpot/Figma.
4. **Lucrează cu designul când ai nevoie.** `No design attached` oferă `Generate preview` (cu consimțământ pentru AI) sau `Attach existing design`, cu linkurile salvate în proiect înaintea opțiunii `Paste a different link`. Un preview generat se poate inspecta fullscreen și salva în Prism fără editor conectat. `Create frame in Penpot` sau `Create frame in Figma` apare în funcție de capabilitate și cere verificarea destinației. După confirmare, `Open in [provider]` și `Create new revision` rămân pe fișă. Un link atașat nu promite că Prism a deschis fișierul. Dacă răspunsul scrierii se pierde, acțiunea următoare este `Check whether the frame was created`.
5. **Implementează când opțiunea există.** Pentru fluxul cu runner: `Review plan` → `Start implementation` → `Review tested changes`. Ecranul dedicat păstrează proiectul, feature-ul, pasul și ieșirea. Fără runner, afișează `Use a pull request from your IDE` înainte de a cere configurări inutile. Pentru un issue extern folosește `Review GitHub issue`; actualizarea boardului are propria destinație și confirmare. Permisiunile cerute pentru aceste pași rămân separate.

### 3. Fișa are o singură intrare pentru review

**Overview** rămâne ecranul implicit indiferent de existența unui PR. Arată cererea și deciziile active, responsabilul, reviewerul, rezultatul de până acum și următorul pas. Secțiuni propuse: **Overview**, **Design**, **Review & evidence**, **Activity**. Delivery cu runner apare ca traseu de lucru și proveniență în review; PR-ul din IDE ajunge la aceeași vedere de criterii. Detaliile de build, difful și logurile rămân accesibile la cerere.

```text
RoomBooking / Features / Prevent overlapping bookings
Overview     Design     Review & evidence     Activity

1 of 2 criteria verified · PR #42 · head a1b2c3d · observed at 10:42
Build passed on a1b2c3d. One manual check is still needed.

✓ Overlapping bookings in the same room are rejected   CI · booking-tests
– Bookings in different rooms can overlap               Manual check needed

Assigned to you · Dev B                                 [Record verification]
```

- La o revizie nouă, `PR changed since review` păstrează dovezile vechi în istoric și marchează criteriile afectate pentru reverificare. Un rezultat CI nou pe același SHA poate schimba și el starea: explicăm *ce rezultat s-a schimbat*, nu spunem că s-a schimbat commitul. Dacă providerul nu răspunde, arată ultima observație și limita ei. `No PR attached` nu transformă o probă locală într-o probă pe cod versionat.
- Dev A vede `Request review` sau `Open review request`; Dev B, când e desemnat, vede `Record verification`; Managerul vede o acțiune de aprobare/configurare numai când rolul și datele o permit. **Approve evidence in Prism** și **Review merge in GitHub** au scopuri separate. Indicarea vizuală a stării reflectă verificarea pe server, nu acordă permisiuni noi.
- Pentru preview afișează unde rulează, branch-ul și SHA-ul efectiv al buildului. Afișează `Preview is on an older commit` dacă SHA-ul nu mai corespunde PR-ului. Oferă o acțiune de actualizare doar în proiectele cu profil compatibil.

### 4. Proiect nou și următorul pas

**New project** rămâne un flux scurt: **Project details → Optional integrations → Result**. Detaliile minime permit un proiect local. Repo, board, design space și folderul de monitoring sunt alegeri independente în măsura suportată de provider. Pentru repo/board cere aprobarea necesară la pasul ales și păstrează datele introduse. `Initialize starter app` afișează exact stack-urile suportate, ce resursă va fi modificată și dacă există preview; tehnologia aleasă nu promite un runner automat.

Rezultatul afișează resursele una câte una: `Created`, `Skipped`, `Needs authorization`, `Couldn’t confirm`. La `Retry` se verifică întâi resursele deja create și se reia doar ce lipsește. După configurare parțială, `Open project` este acțiunea principală dacă fișa locală a fost salvată și este utilizabilă. Configurarea suplimentară rămâne în Project settings.

### Ce se schimbă radical și ce rămâne disponibil

- **Schimbăm:** punctul implicit de lucru, cele două intrări de creare, plasarea setărilor, ierarhia review-ului. Acestea reduc deciziile premature și fac diferențiatorul vizibil.
- **Păstrăm:** boardul Kanban și mutarea manuală, designul opțional, discuția cu Ask Prism, inspectorul de cod și preview-ul. Le oferim în punctul în care sunt utile, cu source links către unelte când detaliile trebuie verificate.
- **Graniță de produs:** nu încercăm să devenim IDE, editor grafic sau dashboard Grafana. Prism arată contextul și rezultatele care ajută echipa să ia o decizie.
