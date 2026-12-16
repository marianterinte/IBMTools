# Design feature, Delivery și App preview

## Code: repo și reguli de proiect

**Code**, lângă **Features**, afișează fișierele text suportate din repo-ul GitHub configurat în **Delivery settings**. Lista și conținutul sunt legate de SHA-ul ramurii implicite; dacă aceasta avansează, **Refresh repository** deschide noua revizie. Ecranul nu modifică repo-ul și nu trimite fișierele afișate la model.

În **Agent rules**, managerul poate combina preseturi de clean code, arhitectură pe straturi, compatibilitate și review axat pe regresii, plus instrucțiuni proprii. Planul și implementarea fixează revizia regulilor înainte de aprobare; dacă regulile se schimbă, pregătește un plan nou. Review-ul AI consultativ folosește regulile salvate curent. Un refactoring cerut prin **New feature** urmează aceleași reguli și limite ale runnerului DishRating.

## Design feature: specificație și design opțional

Din **Features → Design feature**, redactează specificația manual sau folosește **Generate specification with AI** pe baza ideii. Poți păstra doar brief-ul, atașa un design existent sau, ca Manager, genera și aproba un frame editabil prin [Penpot MCP](10-design-feature-mcp-propunere.md). Acesta este traseul de specificație și design înainte de cod; **New feature** duce direct la planificarea implementării.

**Save designed feature** salvează atomic feature-ul și brief-ul în Prism. În fluxul vizual, **Create in Penpot and save feature** creează un frame în pagina verificată, îl recitește și salvează automat feature-ul cu linkul în tabul **Design**. Bifa **Publish to GitHub board**, debifată implicit, deschide după salvare review-ul de publicare, cu confirmare separată. Atașamentul nu este inclus în issue. La **Implement feature** poți porni din specificație sau bifa **Use the reviewed Penpot design in code** pentru un frame creat și confirmat prin MCP. Review-ul arată snapshotul care va ajunge la IBM dacă aprobi implementarea.

În tabul **Design**, un link atașat manual este o referință. Pentru un frame Figma configurat în wizard, **Read frame outline** și **Load preview** sunt citiri MCP separate, la cerere. Linkul original rămâne disponibil și când citirile sunt limitate de cotă. Prism nu scrie pe canvasul Figma și nu trimite frame-ul Figma la model.

### Publicare opțională a brief-ului

**Review GitHub publication** arată titlul și corpul exact al issue-ului, repo-ul, boardul și operația de status `Todo` (dacă statusul nu e deja stabilit). Review-ul are o fereastră scurtă de validitate. Publicarea cere repo-ul dedicat permis pe stație, boardul GitHub Projects activ, grant Projects de scriere și credențiale distincte pentru issue. Această operație publică issue-ul și încearcă asocierea cu boardul, fără branch, PR sau implementare.

Dacă issue-ul este confirmat, dar boardul nu, brief-ul și identitatea issue-ului rămân salvate. Dacă issue-ul nu a putut fi confirmat după o cerere, redeschide review-ul ca să reconciliezi operația; Prism nu creează automat un al doilea issue când tentativa precedentă ar fi putut reuși. **Implement feature** folosește același feature și același brief; reutilizează issue-ul confirmat, iar o creare încă incertă poate bloca pregătirea.

## New feature: implementezi pe profilul DishRating

Pentru un simplu record folosește **Save local record**, disponibil și când pregătirea planului nu reușește. Pentru fluxul automatizat, configurează **Delivery settings** cu `.NET`, `React` și repo-ul GitHub dedicat și setează profilul IBM OpenCode. Stația trebuie să recunoască același proiect/repo în `Bootstrap` și să aibă clona și imaginile Podman rootless disponibile. Trackerul GitHub Projects este necesar pentru sincronizarea boardului, nu pentru plan, implementare sau PR. Vezi [configurarea runnerului](05-pornire-si-operare.md#runnerul-și-preview-ul-dishrating).

1. **Readiness by step** arată prerechizitele pentru salvare, plan, implementare și publicare. **Check GitHub access** citește `main` și boardul configurat, cu starea și coloanele observate. Nu contactează modelul sau designul și nu scrie în GitHub. Un runner oprit blochează implementarea, nu redactarea.
2. **Review plan** transmite la IBM cererea, context de cod limitat și decizii aprobate relevante; poate întoarce o clarificare. Planul fixează `main` prin SHA, repo-ul, trackerul, modelul, sursele consultate și profilul de verificare. Pentru un plan nou poți edita titlul, descrierea, criteriile și ipotezele, nu graful intern de sarcini. Un brief existent este preluat ca atare. Wizardul poate atașa un frame Figma salvat, dar nu îi trimite conținutul la IBM. Editările formularului se pot recupera în același tab; planul serverului expiră după 30 min.
3. **Start implementation** verifică dacă ambele imagini chiar pornesc cu profilul izolat și dacă fișierele de build și test corespund bazei aprobate. Workerul folosește regulile Code și deciziile aprobate consultate în plan. Preferă editări mici, ancorate în text unic, în `api/Program.cs`, `web/src/main.jsx` și `web/src/dishes.js`. Testele rulează offline în Podman rootless pe profilul `Standard`, `CreateDish` sau `DeleteDish`; conținutul editat se verifică în UTF-8 înainte de crearea commitului. Probele profilului nu echivalează cu verificarea automată a fiecărui criteriu.
4. **Review changes and publish** cere o nouă aprobare, legată de diff-ul și commiturile verificate (`base`/`head`). Implementarea locală nu publică; abia aici Prism poate publica branch-ul, crea/reutiliza issue-ul și deschide PR-ul. **Review with IBM AI** este consultativ și nu înlocuiește aprobarea sau testele.
5. **Update board** este separat: `In Review` pentru PR deschis sau `Done` după merge, dacă schema și grantul boardului o permit. Prism verifică starea PR-ului și recitește boardul după operație. Un PR confirmat rămâne publicat chiar dacă statusul boardului nu a putut fi confirmat.
6. **Merge into main** cere confirmare distinctă. Serverul reverifică PR-ul asociat, diff-ul, head-ul testat, baza și eligibilitatea în GitHub. Când `main` a avansat, nu folosi planul vechi ca dovadă de integrare. Un merge confirmat din Prism încearcă să programeze rebuild-ul preview-ului pentru proiectul configurat.

**Acoperirea criteriilor:** review-ul arată separat ce a testat profilul automat și ce cere verificare manuală. Dovada automată este legată de commit și se acordă numai pentru un comportament acoperit explicit, de exemplu `POST /api/dishes returns 400 for a blank name` cu profilul `CreateDish`. Un build verde nu confirmă automat comportamente precum căutarea sau aspectul paginii.

**Recuperare:** după restart, joburile vechi nefinalizate pot deveni `Interrupted`, iar o publicare întreruptă `PublishUnknown`. Reluarea este explicită, pe aceeași înregistrare. Dacă `main` a avansat, rezultatul necesită un plan nou. Dacă publicarea este incompletă sau incertă, **Verify publication** caută branch-ul, issue-ul și PR-ul original fără a le crea; confirmările găsite rămân pe același feature. Un retry care poate scrie în GitHub are propria aprobare.

**Fix and rerun checks** folosește codul candidat păstrat înaintea testelor și diagnosticul acelei versiuni. Dacă rularea s-a întrerupt după salvarea candidatului, reluarea îl retestează fără să-l regenereze. Candidatul rămâne local și este eliminat după ce Prism a salvat rezultatul testat și diff-ul.

**Erori de plan și cod:** wizardul diferențiază răspunsurile trunchiate, JSON-ul invalid, criteriile nepotrivite și dependențele invalide. Încearcă o singură corecție pentru un draft de plan nevalid și păstrează cererea pentru editare sau salvare locală. Pentru o implementare eșuată la `WritingCode`, **View failure details** poate indica răspuns trunchiat, JSON invalid, lipsa editărilor, fișier nepermis sau depășirea limitei (16.000 de caractere per fișier), fără a afișa răspunsul brut al modelului. Un HTTP `200` la citirea stării Delivery confirmă numai că starea a fost citită.

**Verificat pe date sintetice:** în Chrome, cererea și profilul de verificare au fost recuperate după refresh în același tab, iar salvarea locală a deschis feature-ul, fără IBM sau tracker. Cu Git și IBM configurate, wizardul a generat un plan fără board și a reutilizat planul la retrimiterea aceleiași cereri. Runnerul neconfigurat a blocat execuția fără să creeze un feature. Probele de validare au verificat diagnosticul pentru răspuns trunchiat și criterii invalide, precum și diferența dintre un test legat de commit și un criteriu de căutare neacoperit. Publicarea și merge-ul nu au fost executate în această verificare.

## App preview: rulezi aplicația demo

- **Start Podman** pornește, la cerere, mașina Windows existentă și verifică legătura rootless; nu construiește aplicația.
- **Start from checkout** construiește fișierele din clona locală configurată, inclusiv modificările locale, fără `git pull`. **Restart from main** citește `main` din GitHub, afișează commitul rulat și reconstruiește în Podman fără să modifice clona sau să apeleze IBM. Dacă o schimbare este doar într-un branch, PR deschis sau pe alt calculator, ea nu apare în preview-ul din `main`. Un build nou nereușit poate lăsa preview-ul anterior în funcțiune.
- **View live** se oferă când răspund frontendul și `/api/health` prin proxy; deschide `http://127.0.0.1:5181/`. **Stop preview** oprește doar podul demo, cu date temporare, nu mașina Podman. Deschiderea paginii de status nu pornește nimic.
- **Run branch preview**, lângă și în **Review and merge**, verifică în GitHub că PR-ul asociat este deschis pe SHA-ul testat, apoi construiește acel commit în Podman. **Open branch preview** deschide aplicația la `http://127.0.0.1:5182/`. Există un singur pod de review pe stație: pornirea altui PR înlocuiește preview-ul de review după build. Preview-ul `main` rămâne separat, pe `5181`. Poți opri preview-ul de branch din Delivery.

Preview-ul nu oferă încă revizii de cod din feedback pe același PR. Runnerul este pentru profilul DishRating, nu un scheduler de agenți sau un executor de comenzi arbitrare pentru proiecte generice.

**Verificare preview de branch:** serviciul a construit un branch istoric DishRating la `5a602684742f` și a servit frontendul și API-ul pe `5182`. Un SHA diferit a fost respins, iar preview-ul obișnuit de pe `5181` a rămas disponibil. Această probă nu a publicat și nu a integrat un PR.

**Cod de referință:** [FeatureDesigner.tsx](../web/src/FeatureDesigner.tsx), [FeatureWizard.tsx](../web/src/FeatureWizard.tsx), [FeatureDeliveryView.tsx](../web/src/FeatureDeliveryView.tsx), [FeatureBrief.cs](../src/DevPrism.Api/Ai/FeatureBrief.cs), [FeatureWizard.cs](../src/DevPrism.Api/Ai/FeatureWizard.cs), [FeatureWizardWorker.cs](../src/DevPrism.Api/Ai/FeatureWizardWorker.cs), [DishRatingFeature.cs](../src/DevPrism.Api/Ai/DishRatingFeature.cs), [DishRatingPreview.cs](../src/DevPrism.Api/Projects/DishRatingPreview.cs).
