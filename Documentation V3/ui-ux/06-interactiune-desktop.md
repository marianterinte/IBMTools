# 06 — Contract de interacțiune și organizare desktop

## Principiul de lucru

La fiecare acțiune, utilizatorul trebuie să poată răspunde imediat la trei întrebări: **Prism mi-a înregistrat acțiunea? Ce a confirmat până acum? Ce pot face cât aștept?** Un spinner răspunde cel mult la prima. Un mesaj bun arată obiectul, ultima stare confirmată și acțiunea disponibilă, în locul în care utilizatorul a dat comanda.

## Ce se blochează și ce rămâne disponibil

| Tip de operație | Reacție imediată | Ce rămâne utilizabil | După întârziere, eșec sau revenire |
|---|---|---|---|
| **Prima citire** a fișei, listei sau PR-ului | Păstrăm shell-ul, proiectul și secțiunea selectată. Afișăm un placeholder în zona datelor care lipsesc. | Navigația și celelalte date confirmate; acțiunile care nu depind de citirea respectivă. | Eroare și `Retry` în aceeași zonă. `No records` apare doar după un rezultat gol confirmat. |
| **Refresh** al unei surse cunoscute | Ultimul rezultat rămâne în loc, cu ora observației. Refresh-ul automat obișnuit poate fi discret; nu anunță un nou loading la fiecare poll. | Citirea cardurilor, căutarea, scroll-ul și selecția. O comandă de scriere rămâne disponibilă doar dacă poate revalida ținta înainte să scrie. | La 503/timeout: mesaj lângă sursă, ultima observație marcată. La schimbarea proiectului, contului ori la revocarea confirmată a accesului: nu afișăm datele vechi în contextul nou. |
| **Salvare locală** | `Saving draft…` lângă acțiune; păstrăm textul în pagină. Blocăm retrimiterea aceleiași cereri. | Restul ecranului; în fluxurile cu efect asupra aceleiași versiuni nu permitem o mutație concurentă. | `Draft saved in Prism` cu link după confirmare. Dacă răspunsul se pierde, recuperăm rezultatul aceleiași încercări unde există idempotency; altfel indicăm că salvarea nu a putut fi confirmată. |
| **Generare AI / verificare la cerere** | `Generating a specification…` / `Checking board access…` / `Waiting for IBM…`, în funcție de acțiune și unde știm ce se execută. | Citirea, navigarea sau editarea zonelor independente. Rezultatul generării rămâne legat de textul și revizia trimise. | Dacă utilizatorul a editat între timp, afișăm propunerea ca rezultat al unei versiuni anterioare. `Apply suggestion` este explicit; răspunsul nu suprascrie tastarea. `Stop waiting` oprește urmărirea locală numai acolo unde putem explica ce s-a întâmplat cu cererea și eventualul cost. |
| **Job local admis** — implementare/preview, unde există stare durabilă | `Submitting…` → `Queued` doar după acceptare → ultimul stadiu observat. | Plecarea de pe pagină și lucrul pe alte fișe. Nu relansăm aceeași execuție la revenire. | Link la operație sau la fișa care o deține, ultimul checkpoint, rezultat. Dacă starea nu se mai poate citi: `Last update at …`; nu deducem că jobul s-a oprit. |
| **Scriere externă** — PR, mutare board, merge, canvas, integrare | Review explicit al țintei. După comandă: `Submitting approval`, apoi ce confirmă serverul (`Branch confirmed`, de exemplu). | Ținem inactive numai comenzile care pot retrimite sau schimba ținta curentă. Permitem ieșirea cu revenire dacă endpointul oferă un rezultat recuperabil. | Timeout după dispatch: `Outcome not confirmed` și `Verify outcome`. O recitire poate confirma o scriere deja efectuată. `Retry write` apare doar când știm că nu s-a aplicat sau contractul evită o dublură. |

### Cât și cum comunicăm așteptarea

- **Imediat după click:** confirmare locală până la următorul paint; vederea trebuie să înregistreze comanda fără să aștepte serverul. Pentru sarcini foarte rapide e suficientă starea din buton; evităm animația care clipește pentru un refresh scurt.
- **După aproximativ 1 secundă:** dacă operația inițiată de utilizator încă durează, explică ce așteaptă Prism în zona afectată. Pentru `Review plan`, de exemplu, afișăm `Preparing a plan from the reviewed request`; dacă backendul nu publică stadii ale planificării, nu pretindem că tocmai citește fișierul X sau că IBM a început să genereze.
- **După aproximativ 8–10 secunde:** explică dacă se pot face alte lucruri și dacă cererea are deja o referință de revenire. Dacă există checkpoint, afișează vârsta lui și ultima etapă cunoscută. Timpii sunt praguri de UX de testat, nu timeouts de server sau estimări de finalizare. Etapa `Fixing failed checks` se vede ca o încercare legată de verificarea care a eșuat, fără să redesenăm trecutul.
- **La rezultat:** mesajul tranzitoriu este înlocuit de o stare persistentă cu obiectul, sursa/revizia și următorul pas. Focusul rămâne unde lucrează utilizatorul, cu excepția unei navigări deliberate sau a deschiderii/închiderii de dialog. Un `role=status` anunță schimbări semnificative, fără anunț la fiecare tick; avertismentul care cere intervenție rămâne lângă obiect.

### Ce înseamnă `Back`, `Stop waiting`, `Cancel operation` și `Retry`

`Back to feature` închide vederea, fără să anuleze automat o comandă deja acceptată. `Stop waiting` nu pretinde că serverul sau providerul s-a oprit. `Cancel operation` apare numai dacă backendul poate confirma ce a anulat și ce efecte au rămas. `Retry read` este o recitire. După un rezultat ambiguu la scriere, butonul principal este `Verify outcome`, nu `Retry`. `Continue from latest version` cere review nou pentru ținta schimbată; nu reutilizează o aprobare pe alt SHA, board sau canvas.

Eșecurile temporare de sesiune și readiness necesită reguli distincte: păstrăm ruta și drafturile în contextul contului curent; conținutul protejat sau datele nesalvate nu se restituie unui alt cont. La un 503 de sesiune, nu afișăm `Signed out` și nu permitem operații protejate cu acces incert. La un 401 confirmat, închidem accesul și cerem autentificare; restaurarea draftului, dacă e suportată, e scoping pe același cont și proiect, fără salvarea parolelor sau tokenurilor. Serverul rămâne sursa autoritativă pentru drepturi.

## Cum organizăm desktopul

**Structură stabilă:** navigația proiectului în stânga; lucrul curent în centru; inspector în dreapta numai când explică sau verifică decizia curentă. Titlul proiectului, ID-ul fișei și secțiunea nu se mută la refresh. Acțiunea primară stă lângă obiectul pe care îl schimbă. Eliminăm blocurile explicative repetitive din calea critică; ajutorul despre setup apare lângă blocajul respectiv.

| Suprafață | Centrul ecranului | Context și comportament |
|---|---|---|
| **Overview / Features** | `Needs your attention`, `Features` și filtre. Listă scanabilă: titlu, responsabil, stare specifică și următorul pas; CTA stabil de creare. | Fără rail permanent doar pentru a explica decizii și sync. Deschiderea unei fișe și revenirea păstrează căutarea, filtrul, sortarea și, când are sens, rândul din care ai plecat. |
| **Board** | Lățime prioritară pentru coloane; toolbar stabil cu sursă, mod List/Kanban și ultima citire. | Detaliile cardului pot fi într-un inspector la cerere. `Move to` rămâne în același loc și are alternativă la drag. Dacă un refresh schimbă cardul tras, arată conflictul la încercarea de confirmare, fără a muta automat alt card ori a confirma statusul vechi. |
| **Create / Design** | Formularul și acțiunea `Save draft in Prism` sau `Save preview` au localizare constantă; rezultate separate de intrare. | Project Brain stă alături când există lățime utilă și lângă cererea relevantă când fereastra se îngustează. Verificarea editorului și detaliile IBM nu împing CTA-ul sub alte panouri. Wizard dedicat numai pentru pași concentrați, ca review-ul planului. |
| **Review & evidence** | În ordine: `Next action` + rezumat → criterii → proveniență și istoric. O persoană poate scana ce lipsește înainte de a deschide diff sau loguri. | Un antet compact fixează PR/SHA și ultima citire. Diff/preview pot folosi un spațiu amplu dedicat, cu revenire la criteriul selectat. Dacă se schimbă ținta, nu închidem dialogul automat; păstrăm ce inspecta reviewerul, afișăm că versiunea nu mai este curentă și blocăm confirmarea veche. |
| **Ask Prism** | Transcript și composer utilizabile în aceeași vedere la înălțime redusă. Mesajul trimis și rezultatul lui sunt grupate. | Surse sub răspuns sau într-un inspector opțional; profilul IBM într-un control compact. Nu derulăm automat către un răspuns nou când utilizatorul citește mai sus. Păstrăm scroll-ul și focusul în contextul sesiunii corecte. |
| **Setup și operații în curs** | Setup-ul stă în Project settings sau la pasul afectat; rezultatul proiectului nou are stare pe provider. | În P0, joburile recuperabile sunt vizibile în fișă și marcate în registru. Un indicator de activitate cu link în bara proiectului are sens ulterior, dacă joburile pot fi listate după cont și proiect; evităm un centru global care arată activitate incompletă. |

### Spațiu ferestrei și scroll

- Verificăm **1920×1080**, **1366×768** și **1280×720**, plus fereastră de **~1024 px CSS** și zoom de browser **125–150%**. Zoom-ul real are o probă manuală separată de schimbarea viewportului în Playwright. Sunt condiții de desktop: split-screen, display scalat, participare la un call sau lucru lângă IDE.
- Inspectorul deschis are o lățime maximă orientativă de **320–360 px**. Dacă lasă sub **~720 px** pentru review sau editorul principal, trece la inspector restrâns, secțiune deschisă la cerere sau structură în linie. Aceste valori pornesc de la măsurătorile auditului și se verifică cu text real. Nu micșorăm fontul ca să păstrăm artificial trei coloane.
- Fiecare ecran are o zonă verticală principală de scroll. Diff, arborele de fișiere, transcriptul sau Kanban pot avea scroll dedicat când ajută, cu delimitare și acces la tastatură. Headerul sau footerul sticky nu acoperă controlul focalizat sau mesajul de eroare la înălțime mică.
- Pentru refresh e importantă *poziția* acțiunii. Când CTA-ul devine indisponibil, păstrăm locul și explicăm motivul; dacă datele zilei schimbă ordinea cardurilor în timp ce cineva le folosește, aplicăm actualizarea după ce se încheie interacțiunea sau afișăm `New results available`, după caz.

## Cât backend ne trebuie

1. **P0, cu API-urile existente:** rută și shell stabile, citiri separate de mutații, status local de așteptare, păstrarea ultimei observații autorizate, `Retry` versus `Verify outcome`, draftul wizardului recuperat în aceeași sesiune. Refolosim checkpoint-urile și confirmările existente înainte de a adăuga un model nou.
2. **Doar pentru operații care au nevoie de revenire după închiderea paginii:** verificăm dacă răspunsul poate furniza identitatea durabilă, ținta aprobată și etapa observată: `operationId`, proiect/feature, tipul acțiunii, `updatedAt`, rezultat sau referință de reconciliere. Timpul unei citiri reușite și timpul ultimei schimbări sunt lucruri diferite. Pentru operațiile fără aceste date nu promitem `runs in background` sau anulare.
3. **Transport:** polling vizibil și adaptiv este suficient ca prim pas pentru joburi locale deja disponibile. Citirile din fundal au backoff și nu declanșează automat scrieri la reconnect. Comparăm un feed server doar dacă măsurăm cost real sau întârziere semnificativă de status; streaming-ul de chat nu este prerechizită pentru feedback bun.

Vezi [matricea de probe și praguri](07-e2e-responsiveness.md).
