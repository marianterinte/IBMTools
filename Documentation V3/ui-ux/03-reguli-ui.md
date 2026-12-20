# 03 — Reguli comune de interfață

## Ierarhie și componente

Pornim din [componentele existente](../../web/src/WorkspaceUi.tsx) și [temele din cod](../../web/src/index.css). Prima livrare fixează contractul de interacțiune. Nu cere o migrare la altă librărie sau înlocuirea tuturor ecranelor.

| Element | Regulă | Exemplu în Prism |
|---|---|---|
| **Antet** | Breadcrumb cu proiectul, un singur H1 centrat pe sarcină, o propoziție utilă și cel mult o acțiune principală. | `RoomBooking / Features / Prevent overlapping bookings`; `Request review`. |
| **Acțiune principală** | Un singur accent principal vizibil pentru contextul activ. Etichetă cu verb și obiect. Poate sta în antet, în corp sau în bara wizardului, fără duplicare. | `Save draft in Prism`, `Record verification`; evităm `Continue` când se știe ce urmează. |
| **Navigație și filtre** | Link pentru navigare, buton pentru o comandă. Linkuri de secțiune cu `aria-current`; filtre cu starea selectată proprie, de ex. `aria-pressed` pentru un segment. Niciunul nu imită CTA-ul principal. | `Overview / Design / Review & evidence / Activity`; `My proposals`. |
| **Acțiuni secundare și tehnice** | Secundarele stau lângă datele pe care le folosesc. Detaliile tehnice se deschid la cerere. Modificările distructive stau separat și au confirmare cu obiect și consecințe. | `View diff`, `Open in GitHub ↗`, `Archive feature`; arhivarea nu sugerează ștergerea issue-ului. |
| **Switch vs. checkbox** | Switch pentru o opțiune independentă on/off, cu precizare dacă se aplică după salvare. Checkbox pentru selecție multiplă sau confirmarea unui fapt. Nu schimba semantica doar pentru aspect. | Switch: `Create a Penpot design space`; checkbox: selectarea a trei branch-uri pentru review de ștergere. |
| **Stări și progres** | Loading, gol, fără rezultate, neconfigurat, acces refuzat, date parțiale și eroare au texte diferite. O stare tranzitorie nu înlocuiește rezultatul persistent. | `Checking the PR…`, `No matching features`, `Last observed at …`, `Preview saved in Prism`. |
| **Formulare și dialoguri** | Label vizibil; eroare lângă câmp sau operație; draftul rămâne editabil după eșec. Confirmările arată proiectul, ținta, schimbarea și efectul exact. | `Create GitHub issue in org/room-booking` după review, urmat de link după confirmare. |

UI-ul rămâne în engleză în acest increment, conform majorității ecranelor actuale. Dacă se introduce româna, traducem fluxurile complet per limbă selectată; textele din proiect și numele furnizorilor rămân așa cum au fost introduse.

## Direcție vizuală

**Păstrăm identitatea Prism și temele existente.** Recomand o interfață mai liniștită: fundal neutru, o suprafață ridicată pentru conținut și albastru consecvent pentru acțiunea principală, adaptat fiecărei teme. Folosim violetul de brand selectiv (de ex. în marcă); verde/amber/roșu numai pentru stări semantice, întotdeauna cu text. Evităm gradientele și chenarele de accent pe toate cardurile. O zonă de context se păstrează dacă arată o decizie, o dovadă sau un blocaj care schimbă pasul următor.

| Regulă aplicabilă | Verificare |
|---|---|
| Culori bazate pe roluri: `action / action-hover / focus / text / muted / surface / border / success / warning / danger`. | Aceeași componentă rămâne lizibilă în Dark Violet, Graphite, Midnight Blue și Light. Un buton disponibil se distinge de unul dezactivat fără să depindă doar de opacitate. |
| Ritm: 4/8/12/16/24/32 px pentru spații; text de corp 15–16 px; etichetele secundare nu iau locul mesajului principal. | Headerul, formularul, lista și review-ul par parte din același produs. Lungimile reale ale titlurilor nu rup layoutul. |
| Pe desktop, lățimea zonei de lucru primează. Într-o fereastră îngustată sau cu zoom, inspectorul poate fi restrâns; bara de acțiuni nu acoperă formularul sau focusul. | Verificăm ferestre de dimensiuni diferite și zoom, conform [contractului desktop](06-interactiune-desktop.md). Scroll orizontal numai în regiuni justificate, de ex. diff sau Kanban. |
| WCAG 2.2 AA ca țintă: text obișnuit ≥ 4,5:1, text mare și componente/stări relevante ≥ 3:1 când se aplică. Ținte interactive ≥ 24×24 CSS px conform criteriului AA (sau excepție justificată); preferabil ≥ 44 px pentru acțiuni tactile. | Test la tastatură, focus vizibil și neacoperit, dialog cu revenire a focusului, nume accesibile pentru icon-only, reduced motion. Folosește `role=status` pentru progres și `role=alert` pentru eroarea care cere atenție. |

## Mesaje: obiect + rezultat + ce urmează

Păstrăm separat **starea fișei Prism**, **statusul boardului**, **starea PR-ului** și **dovezile de review**. Nu afișăm un singur `Done` care să le sugereze pe toate. Textele de mai jos sunt exemple pentru stări confirmate; nu ghicim cauza când răspunsul furnizorului nu o dovedește.

| Situație | Exemplu de mesaj | Acțiune |
|---|---|---|
| Repo privat neautorizat | `Prism can’t read this repository. Your draft is saved.` | Manager cu drepturi: `Authorize GitHub repository access`. Developer: `Ask a project manager` și `Back to feature`. |
| Branch neconfirmat | `Prism couldn’t verify main in org/repo.` Dacă știm că lipsește: `GitHub did not find main. Check the branch name or push its first commit.` | `Check again` sau `Open repository settings`, după rezultat și rol. |
| Scriere board lipsă sau fără coloane valide | `Board read verified. Moving cards requires write access.` / `No other status is configured in GitHub Projects.` | `Authorize board writing` / `Review missing statuses`, numai cu drepturi. Nu trimite utilizatorul la repo auth pentru o problemă de board. |
| Editor lipsă, preview generat | `Preview ready · not saved yet.` / `Preview saved in Prism. No frame was created in Penpot.` | `Save preview in Prism` / `Open saved preview` sau `Attach existing design`. Conexiunea API de citire și sesiunea editorului pentru scriere au stări distincte. |
| Scriere cu rezultat necunoscut | `Prism hasn’t confirmed whether the frame was created. Your feature is saved.` | `Check whether the frame was created`; nicio a doua scriere implicită. |
| Runner neconfigurat | `This project can’t run code generation in Prism yet. You can still review a pull request from your IDE.` | `Attach pull request`; setarea runnerului e secundară și autorizată. |
| Compilare eșuată înainte de publicare | `Build failed during the .NET checks. Your plan is saved. No PR was opened for this run.` când asta confirmă starea. | `View failed check`, apoi `Revise plan` sau `Retry checks` numai dacă operația este recuperabilă. |
| Build verde, criteriu lipsă | `Build passed on a1b2c3d. 1 of 2 criteria verified.` | `Record verification` pentru reviewer, `View evidence` pentru citire. |
| Commit schimbat ori provider indisponibil | `PR now points to d4e5f6a. Earlier evidence applies to a1b2c3d.` / `Couldn’t refresh the PR. Showing the last observation from 10:42.` | `Review current commit` / `Refresh PR and checks`; istoric disponibil. |
| Răspuns parțial în Ask Prism | `I found the booking policy in Prism. GitHub could not be checked, so I can’t confirm the current behavior.` | `View policy`, `Check sources again`; sursa, revizia și data sunt vizibile. |

### Regulă pentru acțiuni indisponibile

Ascunde un control dacă rolul nu trebuie să îl folosească. Dacă utilizatorul este deja într-un flux în care se așteaptă la acțiune, explică în text ce lipsește și arată alternativa posibilă. Un buton inactiv sau un tooltip singur nu transmite blocajul. `Retry` se aplică numai operației care a eșuat; după OAuth revii la același pas, iar publicarea, mutarea și merge-ul cer în continuare confirmarea lor proprie.
