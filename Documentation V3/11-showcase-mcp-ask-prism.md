# 11 — Showcase MCP: Ask Prism în prim-plan

**Stare: prezentare pregătită, demo de repetat.** Noul PowerPoint în română, `IBM-PRISM-AI-MCP-si-fluxul-software.pptx`, este un livrabil separat, în afara repo-ului. Are 11 slide-uri editabile cu note de prezentator: scopul, un exemplu MCP, de ce există Prism, traseul Ask Prism și direcțiile pentru un pilot. Prezentarea pilot anterioară a rămas neschimbată.

Traseul principal rămâne Ask Prism + MCP. Ca introducere opțională înainte de demo, tabul [MCP setup demo](https://localhost:5081/settings/mcp?tab=mcp-demo) compară Figma, Grafana și GitHub Projects cu exemple de configurare, fără tokenuri reale și fără citiri noi la furnizori. [Detectorul semantic](09-detectare-conflicte-semantice.md) și [analiza de impact](10-analiza-impactului.md) au o implementare inițială verificată în Chrome pe PostgreSQL izolat, cu model simulat. Arătăm o citire MCP live numai după repetiție pe stația și sursa aprobate.

## Mesajul prezentării

**MCP aduce observații din instrumentele echipei într-un flux de lucru, nu doar într-un chat.** În Ask Prism putem verifica o sursă selectată, putem vedea ce a răspuns și putem deschide originalul. Unele trasee funcționează fără IBM. Dacă alegem să cerem modelului o explicație, trimiterea textului este o decizie separată. Valoarea se vede când rezultatul răspunde la ceva concret: „Unde este cardul?”, „Ce eroare vedem?”, „Ce dovadă lipsește înainte de review?”.

MCP standardizează interacțiunea cu uneltele furnizorului; nu creează automat un model comun de permisiuni, nu corelează semantic toate sursele și nu transformă o observație într-o dovadă de livrare. **Prism** adaugă proiectul, operația permisă, indicarea originii, interpretarea limitelor și controlul efectelor. Nu spunem că același credential dă acces la toate sursele sau că toate citirile existente trec prin MCP.

## Scenariul principal — 3–4 minute, fără scrieri externe

**Întrebare:** „Pe schimbarea asta, ce apare pe board și ce putem confirma din dovezile echipei?”

| Pas | Ce arătăm | Ce spunem și la ce ne uităm |
|---|---|---|
| 1. Ask Prism: pornește dintr-un feature pregătit | În conversația proiectului DishRating, caută feature-ul selectat prin **Get feature facts**. Alege un feature care are card legat și istoric de review relevant. | „Astea sunt datele noastre înregistrate. Nu pretindem că am recitit totul live.” Arată criteriul și una dintre dovezi, când există. |
| 2. Ask Prism: citește un board salvat | Deschide **Read a saved source (MCP)**, selectează boardul GitHub Projects al demo-ului și apasă **Read source**. Arată titlul boardului, cardul vizibil cu starea lui, ora observației și **Open original**. | „Prism a cerut prin MCP o citire pe sursa aleasă, fără să trimită datele la IBM.” Dacă răspunsul e limitat, arată eticheta: preview-ul nu dovedește că un card absent nu există. |
| 3. Ask Prism: verifică sursele pentru aceeași întrebare | Scrie „Ce putem confirma despre [cheia feature-ului]?” și apasă **Verifică sursele fără IBM**. Arată lista de surse și acoperirea. Dacă vrem și o explicație AI, o demonstrăm separat: explicăm ce tipuri de date pot fi trimise și activăm explicit opțiunea IBM și, dacă e necesară, includerea surselor live. | „Boardul e o citire GitHub Projects MCP, eșantionul din repo vine din Git peste HTTPS, iar un PR și check-urile sale sunt verificate separat în Team review prin GitHub REST.” Citirea temporară din pasul anterior nu intră automat în prompt. |
| 4. Închide pe decizia de review | Deschide **Team review** pe propunerea pregătită și arată un criteriu fără dovadă sau cu probă pe altă revizie. | „Cardul Done nu dovedește implementarea și CI verde nu dovedește un criteriu nemapat. Verificăm pe ce versiune avem dovada.” Dacă scena cu CI verde folosește fixture, etichetăm înainte să arătăm rezultatul. |

**Replica de prezentare:** „Încep cu o întrebare în Ask Prism. Din aceeași conversație pot verifica un board autorizat prin MCP, fără model. Prism îmi arată apoi ce știm din review și ce nu putem încă demonstra. Nu confundă o stare din board cu o probă că s-a livrat.”

**Pregătire obligatorie:** preview-ul boardului este limitat, deci recitește boardul înainte de prezentare și verifică dacă feature-ul ales chiar apare în preview. Dacă nu apare, arată preview-ul ca observație despre board, apoi folosește feature-ul cu legătură verificată pentru verdict. Dacă furnizorul nu răspunde, arată o captură sau un fixture marcat; nu afirma că s-a făcut citirea live. Vezi [Ask Prism](../Documentation%20V2.0/02-ask-prism.md) și [componenta de citire a sursei](../web/src/ChatMcpReads.tsx:59).

## Scenarii suplimentare — alegem unul live și unul de rezervă

| Scenariu și stare | Parcurs și rezultat vizibil | Beneficiul MCP și limita lui |
|---|---|---|
| **B. Ask Prism → Grafana Explore · Azi** | În preview-ul DishRating pregătit, declanșează o eroare sintetică. În Ask Prism, apasă **Verifică erorile Grafana**. Arată evenimentul, ID-ul care coincide și linkul Explore cu intervalul interogării. | Citire Grafana MCP pe sursa Loki configurată, fără IBM în acest traseu. Arată ce s-a observat; nu afirmă cauza incidentului, commitul care l-a introdus sau amploarea impactului. [Runbook Grafana](../Documentation%20V2.0/11-grafana-local.md). |
| **C. Azure DevOps Boards din Ask Prism · Azi, opțional** | Într-un proiect cu profil Entra aprobat, salvează un link exact de work item. Din **Read a saved source (MCP)**, arată titlul, starea și revizia dacă sunt returnate, apoi deschide itemul original. | A doua sursă de cerințe prin același tip de acțiune din Ask Prism; furnizorul și schema diferă. Nu arătăm listare de board Azure, import persistent, Azure Repos sau scriere. [Configurare Azure DevOps](../Documentation%20V2.0/03-conectivitate.md). |
| **D. Design feature → frame Penpot · Azi, opțional** | Într-un fișier temporar, verifică destinația editorului și arată schița înainte de confirmare. Doar dacă scrierea este aprobată, creează frame-ul, deschide linkul exact și arată straturile editabile. | Uneltele MCP pot produce un artefact verificabil după o aprobare de destinație, nu doar text. PAT-ul Penpot și sesiunea pluginului sunt diferite. Spune dacă layout-ul a fost pre-generat sau modelul a fost simulat. [Runbook canvas](../Documentation%20V2.0/10-design-feature-mcp-propunere.md). |
| **E. Ask Prism → Figma frame · Azi, rezervă** | Alege o sursă Figma Remote MCP cu nod exact și arată confirmarea răspunsului și linkul canonic. Pentru o demonstrație de structură sau imagine, folosește fluxul separat din tabul **Design**, dacă a fost verificat. | Acces la o referință de design precisă. Cardul din chat nu redă contextul brut și nu promite o revizie nativă. Figma REST și verificarea disponibilității Desktop MCP nu țin loc de citire Remote MCP. [Limitele integrării](../Documentation%20V2.0/03-conectivitate.md). |
| **F. De la cerință la impact → Ask Prism · Implementat, probat cu fixture** | În **New feature**, previzualizează și compară fragmentele. Treci la o decizie cu un criteriu legat în **Team review → Decision links**. Deschide **Analyze impact** pe draftul salvat și întreabă apoi în Ask Prism „Impact decizie BOOKING-GAP v2”. După aprobare, doar criteriul legat revine la revalidare; proba veche rămâne în istoric. | În aceeași conversație poți citi separat boardul prin MCP. Raportul de impact vine din datele locale, fără apel IBM sau MCP. Analiza semantică e o acțiune separată, cu acord pentru fragmente, și nu creează legături sau aprobări automat. |

**Recomandare pentru prezentare:** A (Ask Prism + GitHub Projects MCP) este traseul principal; B arată cel mai clar că același workspace acoperă și operațiuni, fără a transforma prezentarea într-un tur de setări. D merită când vrem să arătăm diferența dintre o citire și o acțiune cu aprobare. Încheiem cu F: fluxul este implementat și verificat cu un model simulat; pilotul trebuie să măsoare cât ajută în review-uri reale. C și E sunt rezerve dacă accesul la provider a fost verificat.

## Ce trebuie să se vadă pe ecran

| Origine | Etichetă corectă | Exemplu de concluzie care nu e permisă |
|---|---|---|
| GitHub Projects | **MCP · board** · sursă, oră, previzualizare limitată când e cazul | „Boardul e Done, deci codul este în main.” |
| Repo și PR/checks | **Git peste HTTPS · cod** și **GitHub REST · PR/checks** | „Prism a citit tot codul prin MCP” sau „un build verde dovedește orice criteriu”. |
| Grafana | **MCP · citire Loki prin Grafana** · interval și link Explore | „Ultimul PR a cauzat această eroare.” |
| Penpot | **MCP · canvas** · destinație verificată, aprobare, link recitit | „S-a scris într-un frame” înainte de confirmare sau folosind doar un PAT. |
| Prism | **Înregistrat în proiect** · dovadă curentă sau istorică, după revizie | „Sugestia AI este o aprobare” sau „lipsa unei legături dovedește lipsa impactului”. |

Afișăm cât ne permite UI-ul actual, fără a inventa un badge. Dacă protocolul nu e vizibil în UI, îl etichetăm în slide sau în scenariu. Înainte de pilot, putem adăuga o prezentare consecventă a provenienței în Ask Prism, cu sursă, moment, revizie dacă există și acoperire; această uniformizare este un increment propus, nu o condiție a mini-demo-ului de azi.

## Repetiție, validare și ordine de lucru

1. **Arătăm ce avem:** pregătim un proiect DishRating dedicat, un card vizibil pe board, un feature cu istoric și un cont potrivit. Pentru Grafana, verificăm contul de serviciu și o citire Loki reală pe proiect, nu doar health. Pentru Penpot, verificăm pagina dintr-un singur tab conectat și folosim fișier temporar. Nu afișăm credențiale și nu schimbăm accesul pe scenă.
2. **Notăm ce am probat:** pentru fiecare scenă, înregistrăm buildul Prism, sursa exactă (etichetă de demo, nu secrete), transportul, dacă e live sau fixture, ce s-a trimis la model, dacă a existat o scriere și linkul sau ID-ul rezultat. Un eșec de acces se arată ca indisponibil, nu ca rezultat gol.
3. **Repetăm cele două funcții:** rulăm [testele Chrome izolate](../tools/e2e/README.md#conflicte-semantice-și-impact) pentru exemplul RoomBooking. Pentru pilot rămân de pregătit exemple etichetate comparabile în DishRating și RoomBooking, de măsurat acoperirea lexicală și calitatea semantică și de consemnat separat o repetiție live cu surse aprobate.
4. **Actualizăm prezentarea după verificare:** deschidem cu beneficiul MCP observabil, arătăm A și B, apoi separăm „azi” de „următoarea etapă”. Închidem cu o invitație concretă: un reviewer, un PR aprobat pentru pilot și o regulă care a fost greu de verificat. Măsurăm timpul până la verdictul corect, erorile și alarmele false, nu numărul de conectori.
