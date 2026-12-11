# 04 — Roadmap și acceptanță

## Etape și dependențe

| Etapă | În cod | Când este gata |
|---|---|---|
| **1. Wizard + execuție locală** | Adaugă intrarea în `FeatureWorkspace`, ecranele Describe/Review, planificare OpenCode fără istoric de conversație, persistența planului și workerul care apelează runnerul DishRating. Prima pagină de rezultat se deschide după `202`. | Două acțiuni după redactare pentru un caz clar. Un click repetat sau un refresh nu face două feature-uri. Reîncărcarea redă rezultatul și eșecurile. `main` avansat blochează rularea cerută. |
| **2. Review și publicare din feature** | Arată exact diff-ul local și probele; reutilizează livrarea/testele și PR resolverul. Persistă rezultat cu identități distincte. Aprofundează Overview/Delivery cu date externe citite prin adaptoare și adaugă tab Design după proba de acces. | Diff, task, PR, status board și verificări sunt consultabile fără a naviga în GitHub. Dacă write-ul este necunoscut, nu se face blind retry. O sursă indisponibilă nu ascunde restul. |
| **3. Preview și feedback** | Integrează start/health/stop pentru commitul testat; revizie pentru același feature, același PR deschis, fast-forward verificat. Leagă dovezile de noul head. | Încerci Rename Dish, ceri corecție, probele vechi sunt istorice, PR-ul rămâne același. După merge readback confirmat, Prism arată `Merged`. |
| **4. Ask Prism** | Fă căutarea locală și răspunsul citat accesibile separat de wizard. Leagă rezultatele din feature, decizii și artefacte disponibile; citiri live numai la cerere. Păstrează istoricul chat existent. | „Ce verificări are Rename Dish?” deschide dovada exactă internă; lipsa dovezii este menționată, nu completată de model. Nicio întrebare nu produce write. |

## Matrice de verificare

| Caz | Dovadă de colectat |
|---|---|
| Cerere clară în română • modificare în review | Captură/browser și ID-ul planului. Un request de planning normal, fără sesiune artificială. Planul editat este exact cel executat. |
| Cerere ambiguă sau provider indisponibil | O singură clarificare relevantă; provider indisponibil afișează remedierea, păstrează textul și nu pornește job. |
| Dublu click, alt tab, restart | Același `featureId`; jobul activ este unic. Starea unui job întrerupt nu este `Running` după restart și nu pornește automat o publicare. |
| `main` avansează la review sau înainte de push | `409` ori `MainMoved` înaintea scrierii afectate. Replanificarea păstrează intenția. Demonstrația negativă poate folosi un fixture explicit fără a muta demo `main` doar pentru test. |
| Teste eșuate / acoperire limitată | Raport legat de run/head; nu apare `Ready to publish` fără checkurile obligatorii. QA manual nu este etichetat drept automat. |
| Timeout după push/issue/PR, board read-only | Readback de branch/issue/PR fără dubluri; artefactele confirmate rămân accesibile; boardul se etichetează distinct. |
| Citire design sau preview indisponibilă | Stare separată per sursă; fără expunere de cache după acces revocat. Proba de acces Figma folosește ruta declarată; un fixture nu contează ca probă live. |
| Navigare și accesibilitate | Tastatură, focus după navigare, dialog, contrast și layout la 1280×720 și viewport îngust. Nu e necesar GitHub/Figma pentru walkthrough-ul normal. |

## Demo final (după acceptarea etapelor)

`Features → New feature → Rename Dish → Review plan → Execute → Review changes and publish → Try preview`. În Prism verificăm issue-ul și coloana boardului, fișierele și diff-ul, frame-ul asociat și commitul pornit. Cerem „Adaugă un mesaj de confirmare după salvare” pe același PR; pornim preview-ul nou și vedem ce s-a retestat. Încheiem cu review consultativ; un merge real este o verificare separată, numai dacă este confirmat.

**Evidență:** data, build-ul Prism, feature ID, proiect demo, model și profil, baza și head-urile, ID/link issue și PR dacă există, pași verificați, eșecuri/degradări. Etichete: `Verified live`, `Verified locally`, `Verified fixture` sau `Blocked`. Nu înscriem verificări ca făcute doar fiindcă sunt în acest plan.

## Stadiu și dovezi

- **Verified locally:** build .NET Release fără warnings, lint și build React. Migrarea aditivă `FeatureDeliveryWizard` a fost aplicată pe preview-ul local; a doua rulare nu a făcut modificări.
- **Verified live / locally:** wizardul a obținut în Chrome un plan editabil dintr-o cerere în română, fără trecere prin chat. În API, cererea Dish count a produs planul `4882a442-b0dc-4bb8-843f-95db92405b24`. Titlul editat a rămas salvat sub feature `cde04a16-d6d9-494a-959d-c7b897a6c8b4`. Replay-ul a reutilizat același feature. Runnerul a pornit din `fdee726`, a trecut buildurile și verificările profilului, a salvat local `3ad9504` și a afișat diff-ul și review-ul la revenire. În browser au trecut căutarea locală fără IBM, citirea diff-ului și anularea publicării; un SHA greșit a primit `409`.
- **Verified live:** issue-ul existent #6 (`closed`), PR-ul existent #7 (`open`) și coloana `Done` a issue-ului au fost citite separat în Prism, cu stările transmise de GitHub. Stările nu se deduc una din alta.
- **Verified live:** Ask Prism a răspuns la o întrebare despre verificările feature-ului Dish count folosind rezumatul local al rulării. Răspunsul a afișat în Chrome o referință către feature; nu a făcut o nouă citire GitHub.
- **Blocked pentru proba vizuală în Prism:** frame-ul salvat poate fi atașat din wizard, însă citirea prin conexiunea Prism Remote MCP a întors `SignInRequired`; ruta REST separată a fost `RateLimited`. O imagine obținută prin integrarea Figma a mediului de dezvoltare nu dovedește citirea din Prism.
- **Verified live — publicare și sincronizare:** pentru „Pagină de detalii pentru preparat”, Prism a refolosit issue-ul #10 și branch-ul cu `d2c0944`, a deschis PR #11 și a recitit **Done** din GitHub Projects. Boardul Prism a afișat aceeași coloană și a legat cardul de feature-ul `615fbafc-9627-4bbb-9684-ea39e130a124`.
- **Verified fixture — progres în browser:** la 900 × 760, Delivery a trecut de la implementare la verificarea React și a afișat progresul publicării în dialog. Submit a rămas dezactivat în timpul cererii. Un checkpoint nou a declanșat recitirea boardului și cardul a trecut din **In Progress** în **Done**, cu link către feature. Verificarea nu a creat un issue nou doar pentru a testa animația.
- **Verified live — recuperare:** „Anonymous Dish Rating” s-a oprit cu `RunnerUnavailable` după crearea issue-ului #12. După pornirea Podman rootless, acțiunea de retry a refolosit același feature și issue și a ajuns la `ReadyToPublish` cu commitul local `fcfdeaa`. Au trecut buildurile și verificările existente; publicarea a rămas la review.
- **Rămas:** preview-ul interactiv al aplicației, reviziile pe același PR și verificarea unui merge live din wizard. PR #11 rămâne deschis.
- **Verified live — New Dish from homepage:** Wizard → plan aprobat → builduri .NET/React și verificările de creare a unui preparat → issue #16 și PR #17 pe commitul `e3e1b9c`. GitHub a confirmat PR-ul deschis și eligibil pentru merge. Sincronizarea aceluiași issue a rămas la `Todo`: câmpul `Status` al proiectului GitHub nu oferea opțiunea `Done`. Merge-ul are o confirmare distinctă pentru diff-ul testat și nu depinde de review-ul consultativ IBM sau de sincronizarea boardului.
- **Verified locally — New Dish:** într-o instanță izolată a commitului `e3e1b9c`, formularul a respins un nume gol și a afișat imediat preparatul nou cu numele trimuit; preparatul a apărut și în API și a dispărut după restart. În Prism, **Finish: merge into main** a deschis confirmarea pentru PR-ul #17; anularea nu a modificat PR-ul, iar o cerere fără aprobare a primit `400`.
- **Verified live — revenire la o livrare:** pe proiectul DishRating, cardul „Like anonim pentru Dish” deschide Delivery în Prism. PR #21 a fost citit ca `open`, issue #20 ca `open`, iar cardul ca `Todo`. `main` avansase față de baza testată și Prism a lăsat acțiunea de merge vizibilă, explicând de ce e dezactivată. PR #17 a fost citit ca `merged`. Un draft nou „Add new dish from homepage” a afișat `feature/add-new-dish-from-homepage-ccda31b1833c`, fără să creeze sau să publice branchul.
- **Verified live — lista PR-urilor:** după ce înregistrarea locală a feature-ului nu a mai fost disponibilă, PR #21 a rămas vizibil în **Features → Open pull requests**, dintr-o citire directă GitHub. Nu se oferă merge din Prism pentru PR-uri fără livrare și dovezi asociate.
