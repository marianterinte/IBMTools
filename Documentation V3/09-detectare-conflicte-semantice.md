# 09 — Detectarea semantică a conflictelor între reguli de business

**Stare: implementare inițială, verificată cu un model simulat.** Un rezultat semantic poate orienta [analiza impactului](10-analiza-impactului.md), dar asocierea între decizie și criteriu se confirmă separat. Pentru prezentare, vezi [scenariile MCP și Ask Prism](11-showcase-mcp-ask-prism.md).

## Activare și verificare

Analiza semantică este disponibilă implicit. Managerul poate opri funcția în **Projects → Details → Project intelligence**. Pentru a bloca funcția la nivelul stației, setează `ProjectIntelligence:SemanticAnalysisAllowed=false`; o politică explicită `ProjectIntelligence:SemanticProjects:<project-id>=false` rămâne respectată. Configurează modelul IBM OpenCode pentru comparație. **Analyze conflicts with AI** pregătește local maximum opt fragmente; **Send these excerpts to IBM** este o a doua acțiune, după verificarea textului și a modelului. Dacă modelul sau lotul s-a schimbat, este necesară o nouă previzualizare. În Team review, referința analizei rămâne disponibilă zece minute.

Proba Chrome pe PostgreSQL izolat a verificat consimțământul, citatele literale, respingerea unui citat inventat și a unei revizii vechi, izolarea între proiecte și înregistrarea verdictului fără duplicare. Recuperarea este lexicală, cu un eșantion de decizii; comparatorul este semantic. Nu am rulat IBM live și nu avem încă un scor pe corpusul etichetat de minimum 24 de cazuri. Vezi [repetiția reproductibilă](../tools/e2e/README.md#conflicte-semantice-și-impact).

## Ce vrem să rezolvăm

Când scriu o cerință, vreau să aflu dacă ea contrazice o regulă activă sau repetă un comportament înregistrat, chiar dacă oamenii au folosit alți termeni. Vreau să văd **ce două fragmente au dus la semnal, în ce situație se bat cap în cap și care este proba minimă care le-ar diferenția**. Semnalul trebuie să fie util înainte de review, nu un verdict emis de AI.

**Calea locală existentă** rămâne separată: [Project Brain](02-project-brain.md) caută în proiect, fără furnizor sau model, prin potriviri lexicale și semnale de negație. Recuperează feature-uri, criterii și decizii aprobate; căutarea este limitată și poate raporta acoperire parțială. [Team review](03-review-si-dovezi.md) păstrează verdictul uman și dovezile.

**Prima livrare:** comparația semantică este o acțiune la cerere în **What already exists** pentru un draft sau în memoria unui feature salvat. Sursele eligibile sunt brief-ul, criteriile și deciziile aprobate din proiectul activ. Un rezultat vine cu un motiv scurt, două extrase verificabile, contextul comparat și, dacă este posibil, un test sugerat. Nu indexăm automat repo-uri ori conversații și nu facem scrieri prin MCP.

## Cum arată în UI

1. Developerul scrie în **New feature**; verificarea lexicală de azi rămâne automată și locală. Nu se apelează modelul la tastare și nu se blochează salvarea draftului.
2. **Analyze conflicts with AI** arată ce se trimite, sursele, modelul aprobat și proiectul. Trimiterea fragmentelor eligibile cere acțiune explicită și respectarea politicii de proiect. Dacă nu există model sau permisiune, rămâne calea lexicală, etichetată ca atare.
3. Pentru fiecare candidat, comparația afișează fragmentul din draft și fragmentul sursă, linkul la sursă și revizia, situația comună, diferența de rezultat, eventualele excepții și o probă sugerată. Un conflict plauzibil nu se afișează ca regulă încălcată confirmată. Un scor intern nu este afișat ca certitudine.
4. Din draft poți deschide sursa fără să pierzi ce ai scris. Pe un feature salvat, extindem **Team review → Project memory** ca să poată consemna rezultatul cu permisiunile existente: confirmare, respingere sau clarificare. Rezolvarea rămâne distinctă de confirmarea conflictului. Noua sugestie semantică nu blochează singură livrarea și nu schimbă decizii; comportamentul existent pentru candidații locali nu se schimbă în acest increment.
5. Dacă se editează draftul sau se schimbă revizia sursei, răspunsul vechi nu se aplică noii versiuni. O confirmare veche rămâne istorică; verificarea curentă folosește fragmentele noi. Reîncercarea nu dublează verdictele.

| Rezultat propus | Ce înseamnă |
|---|---|
| Posibil conflict | Actorul și condiția coincid, dar rezultatele sunt incompatibile în cel puțin un caz concret din același domeniu. |
| Posibil duplicat | Același rezultat în același context, cu altă formulare. Nu înseamnă că e livrat. |
| Posibilă extindere | Comportament comun, dar noua condiție, noul actor sau excepția schimbă domeniul, fără o contradicție demonstrabilă. |
| Nicio potrivire în sursele verificate | Analiza lotului s-a încheiat. Nu spune că regula lipsește din cod sau din sursele neconsultate. |
| Date insuficiente / parțiale | Surse ambigue, neactuale sau indisponibile; arătăm ce nu s-a putut compara și păstrăm rezultatul lexical separat. |

## Exemplu și contraexemplu

**RoomBooking, exemplu fictiv:** decizia aprobată spune „Rezervările consecutive sunt permise dacă nu se suprapun”. Draftul spune „Considerăm conflict și dacă următoarea rezervare începe exact când se termină prima”. Candidatul indică aceeași sală, aceeași limită de timp și rezultate incompatibile. Proba sugerată: pentru o sală obișnuită, rezervările 10:00–11:00 și 11:00–12:00 ar trebui acceptate conform deciziei active, dar respinse conform draftului. Proba nu a rulat și nu apare ca test existent.

**Contraexemplu:** decizia permite rezervări adiacente, cu excepția sălilor care cer 15 minute de pregătire. Dacă draftul se referă explicit doar la acele săli, nu îl prezentăm ca un conflict. Dacă nu știm la ce săli se referă, cerem clarificare. Al doilea domeniu pentru validare: DishRating, cu decizia care permite jumătăți de stea versus cerința „doar stele întregi”.

## Propunere tehnică

- **Selecția surselor:** extindem proiecția de dovezi din [ProjectBrain.cs](../src/DevPrism.Api/Features/ProjectBrain.cs:43). Filtrăm după proiect, acces și starea sursei înainte de clasare sau apelul modelului. Folosim decizia aprobată curentă, nu un draft sau o revizie înlocuită. Brief-urile și criteriile descriu intenția, nu comportamentul dovedit în cod.
- **Recuperare și analiză separate:** implementarea inițială sortează candidații lexical și păstrează loc pentru un eșantion de decizii. Evaluăm aliasuri de domeniu și recuperare semantică dacă testele etichetate arată că ratăm reformulări; comparatorul nu poate evalua o sursă care nu i-a fost adusă. Nu am introdus o bază vectorială.
- **Comparație limitată:** începem cu maximum 8 perechi pentru o cerere, cu extrase delimitate și buget configurabil. Modelul propune actorul, precondiția, rezultatul, excepția, tipul relației și un contraexemplu sau un caz-limită. Textele sursă sunt date, nu instrucțiuni; modelul nu are unelte de scriere sau execuție.
- **Proveniență și validare:** o dovadă include proiect, tipul sursei, ID stabil, revizie, extras și ancoră în sursă. Serverul verifică accesul, că extrasele apar în lotul autorizat și că reviziile sunt încă valabile. Un citat valid nu demonstrează că interpretarea modelului este corectă. Un ID inventat, extras editat sau răspuns incert nu devine fapt.
- **Concurență și cost:** lotul include amprenta draftului și versiunile surselor, verificate din nou după comparație. Trimiterea concurentă folosește limita existentă a gateway-ului; nu comasăm cereri între utilizatori. Timeout-ul sau epuizarea cotei nu se afișează ca „fără conflicte”. Reutilizăm registrul de consum AI fără a pune extrase sau secrete în loguri.
- **Persistență:** verificările din editor sunt tranzitorii. Pe feature persistăm relația revizuită, actorul, momentul, motivul, reviziile și referințele permise, reutilizând [TeamWorkData.cs](../src/DevPrism.Api/Features/TeamWorkData.cs:13) ca punct de plecare. Dacă accesul la sursă este revocat, extrasul nu mai este afișat cititorului fără acces, inclusiv când deschide un verdict istoric.

**În afara primei livrări:** acces între proiecte, reguli deduse global din cod, generare și rulare autonomă de teste, blocarea externă a PR-urilor, mutații la furnizori și învățare automată din comentarii sau chat privat.

## Acceptanță și decizie de pilot

- **Test determinist:** un conflict reformulat cu vocabular diferit și unul RO/EN sunt semnalate cu ambele revizii; o excepție compatibilă nu este declarată conflict. Cazurile cu sursă absentă, revizie retrasă sau extras invalid nu produc verdict. Un timeout păstrează accesibil rezultatul local și draftul.
- **Test de acces și E2E:** un Developer verifică un draft, deschide sursa și revine fără pierderea textului. Al doilea cont validează în fluxul permis; un cont fără acces nu poate căuta sau citi dovada proiectului, nici dintr-un link istoric. Editarea sursei între analiză și confirmare nu acceptă rezultatul vechi. Mock-ul modelului testează schema, nu calitatea semantică.
- **Evaluare pe cazuri etichetate înainte de rulare:** minimum 24 de cazuri în DishRating și RoomBooking, cu duplicate, extinderi, conflicte, excepții și surse insuficiente. Comparăm recuperarea lexicală, recuperarea îmbunătățită și comparatorul pe aceiași candidați; măsurăm separat recuperarea sursei în top 3, precizia avertismentelor, alarmele false și timpul de triere. Publicăm numărătorii și numitorii; o sursă în top 3 nu este un verdict corect.
- **Țintă propusă, nu rezultat:** sursă relevantă în top 3 pentru cel puțin 80% din cazurile pozitive, utilitate peste metoda lexicală și **zero** verdicte confirmate automat sau citări neautorizate. Dacă recuperarea rămâne slabă, reparăm selecția surselor înainte să mărim modelul. Dacă reviewerii pierd mai mult timp cu avertismentele, nu promovăm funcția în review-ul implicit.
