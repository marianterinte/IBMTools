# Design feature, Delivery și App preview

## Design feature: specificație și design opțional

Din **Features → Design feature**, redactează specificația manual sau folosește **Generate specification with AI** pe baza ideii. Poți păstra doar brief-ul, atașa un design existent sau genera și aproba un frame editabil prin [Penpot MCP](10-design-feature-mcp-propunere.md). Figma rămâne referință. Un link lipit nu reprezintă o verificare a accesului.

**Save designed feature** creează atomic feature-ul și brief-ul. Bifa **Publish to GitHub board** deschide după salvare review-ul de publicare, cu confirmare separată. Atașamentul nu este inclus în issue. La **Implement feature** poți porni din specificație sau include explicit snapshotul citit de la frame-ul Penpot confirmat de Prism. Review-ul arată layout-ul care va ajunge la IBM odată cu implementarea.

### Publicare opțională a brief-ului

**Review GitHub publication** arată titlul și corpul exact al issue-ului, repo-ul, boardul și operația de status `Todo` (dacă statusul nu e deja stabilit). Review-ul are o fereastră scurtă de validitate. Publicarea cere repo-ul dedicat permis pe stație, boardul GitHub Projects activ, grant Projects de scriere și credențiale distincte pentru issue. Această operație publică issue-ul și încearcă asocierea cu boardul, fără branch, PR sau implementare.

Dacă issue-ul este confirmat, dar boardul nu, brief-ul și identitatea issue-ului rămân salvate. Dacă issue-ul nu a putut fi confirmat după o cerere, redeschide review-ul ca să reconciliezi operația; Prism nu creează automat un al doilea issue când tentativa precedentă ar fi putut reuși. **Implement feature** folosește același feature și același brief; reutilizează issue-ul confirmat, iar o creare încă incertă poate bloca pregătirea.

## New feature: implementezi pe profilul DishRating

Pentru un simplu record folosește **Save local record**, disponibil și când pregătirea planului nu reușește. Pentru fluxul automatizat, configurează **Delivery settings** cu `.NET`, `React` și repo-ul GitHub dedicat și setează profilul IBM OpenCode. Stația trebuie să recunoască același proiect/repo în `Bootstrap` și să aibă clona și imaginile Podman rootless disponibile. Trackerul GitHub Projects este necesar pentru sincronizarea boardului, nu pentru plan, implementare sau PR. Vezi [configurarea runnerului](05-pornire-si-operare.md#runnerul-și-preview-ul-dishrating).

1. **Readiness by step** arată prerechizitele pentru salvare, plan, implementare și publicare. **Check GitHub access** citește `main` și boardul configurat, cu starea și coloanele observate. Nu contactează modelul sau designul și nu scrie în GitHub. Un runner oprit blochează implementarea, nu redactarea.
2. **Review plan** transmite la IBM cererea, context de cod limitat și decizii aprobate relevante; poate întoarce o clarificare. Planul fixează `main` prin SHA, repo-ul, trackerul, modelul, sursele consultate și profilul de verificare. Pentru un plan nou poți edita titlul, descrierea, criteriile și ipotezele, nu graful intern de sarcini. Un brief existent este preluat ca atare. Wizardul poate atașa un frame Figma salvat, dar nu îi trimite conținutul la IBM. Editările formularului se pot recupera în același tab; planul serverului expiră după 30 min.
3. **Start implementation** aprobă planul și înregistrează jobul în PostgreSQL. Workerul rulează separat de conexiunea browserului. Folosește modelul pentru editări limitate la `api/Program.cs`, `web/src/main.jsx` și `web/src/dishes.js`; manifestele și fișierele de teste existente rămân neschimbate. Buildurile .NET/React și verificările rulează offline în Podman rootless. Profilurile sunt `Standard`, `CreateDish` și `DeleteDish`. Probele profilului nu echivalează cu verificarea automată a fiecărui criteriu.
4. **Review changes and publish** cere o nouă aprobare, legată de diff-ul și commiturile verificate (`base`/`head`). Implementarea locală nu publică; abia aici Prism poate publica branch-ul, crea/reutiliza issue-ul și deschide PR-ul. **Review with IBM AI** este consultativ și nu înlocuiește aprobarea sau testele.
5. **Update board** este separat: `In Review` pentru PR deschis sau `Done` după merge, dacă schema și grantul boardului o permit. Prism verifică starea PR-ului și recitește boardul după operație. Un PR confirmat rămâne publicat chiar dacă statusul boardului nu a putut fi confirmat.
6. **Merge into main** cere confirmare distinctă. Serverul reverifică PR-ul asociat, diff-ul, head-ul testat, baza și eligibilitatea în GitHub. Când `main` a avansat, nu folosi planul vechi ca dovadă de integrare. Un merge confirmat din Prism încearcă să programeze rebuild-ul preview-ului pentru proiectul configurat.

**Acoperirea criteriilor:** review-ul arată separat ce a testat profilul automat și ce cere verificare manuală. Dovada automată este legată de commit și se acordă numai pentru un comportament acoperit explicit, de exemplu `POST /api/dishes returns 400 for a blank name` cu profilul `CreateDish`. Un build verde nu confirmă automat comportamente precum căutarea sau aspectul paginii.

**Recuperare:** după restart, joburile vechi nefinalizate pot deveni `Interrupted`, iar o publicare întreruptă `PublishUnknown`. Reluarea este explicită, pe aceeași înregistrare. Dacă `main` a avansat, rezultatul necesită un plan nou. Dacă publicarea este incompletă sau incertă, **Verify publication** caută branch-ul, issue-ul și PR-ul original fără a le crea; confirmările găsite rămân pe același feature. Un retry care poate scrie în GitHub are propria aprobare.

**Erori de plan:** wizardul diferențiază răspunsurile trunchiate, JSON-ul invalid, criteriile nepotrivite și dependențele invalide. Încearcă o singură corecție pentru un draft nevalid și păstrează cererea pentru editare sau salvare locală. **View failure details** arată diagnosticul de implementare, când este disponibil, fără răspunsul brut al modelului.

**Verificat pe date sintetice:** în Chrome, salvarea locală funcționează fără IBM sau tracker. Cu Git și IBM configurate, wizardul a generat un plan fără board și a reutilizat planul la retrimiterea aceleiași cereri. Runnerul neconfigurat a blocat execuția fără să creeze un feature. Probele de validare au verificat diagnosticul pentru răspuns trunchiat și criterii invalide, precum și diferența dintre un test legat de commit și un criteriu de căutare neacoperit. Publicarea și merge-ul nu au fost executate în această verificare.

## App preview: rulezi aplicația demo

- **Start Podman** pornește, la cerere, mașina Windows existentă și verifică legătura rootless; nu construiește aplicația.
- **Start from checkout** construiește clona locală configurată. **Restart from main** construiește fișierele de la un commit GitHub `main` verificat, fără să comute clona. Un build nou nereușit poate lăsa preview-ul anterior în funcțiune.
- **View live** se oferă când răspund frontendul și `/api/health` prin proxy; deschide `http://127.0.0.1:5181/`. **Stop preview** oprește doar podul demo, cu date temporare, nu mașina Podman. Deschiderea paginii de status nu pornește nimic.

Preview-ul curent nu lansează branch-ul testat înainte de merge și nu oferă un circuit de revizii automate pe același PR din feedback-ul de preview. Runnerul este pentru profilul DishRating, nu un scheduler de agenți sau un executor de comenzi arbitrare pentru proiecte generice.

**Cod de referință:** [FeatureDesigner.tsx](../web/src/FeatureDesigner.tsx), [FeatureWizard.tsx](../web/src/FeatureWizard.tsx), [FeatureDeliveryView.tsx](../web/src/FeatureDeliveryView.tsx), [FeatureBrief.cs](../src/DevPrism.Api/Ai/FeatureBrief.cs), [FeatureWizard.cs](../src/DevPrism.Api/Ai/FeatureWizard.cs), [FeatureWizardWorker.cs](../src/DevPrism.Api/Ai/FeatureWizardWorker.cs), [DishRatingFeature.cs](../src/DevPrism.Api/Ai/DishRatingFeature.cs), [DishRatingPreview.cs](../src/DevPrism.Api/Projects/DishRatingPreview.cs).
