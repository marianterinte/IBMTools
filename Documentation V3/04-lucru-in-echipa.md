# 04 — Lucru în echipă și experiența din UI

**Prioritate P0.** După configurarea inițială, doi developeri trebuie să poată propune, implementa și verifica feature-uri fără să depindă de Manager pentru fiecare pas. Datele importante rămân în feature, astfel încât un coleg să poată prelua lucrul fără să citească transcriptul altcuiva.

## Roluri și acces

| Acțiune | Manager / arhitect cu drept de administrare | Developer membru al proiectului |
|---|---|---|
| Repo, branch țintă, board, surse MCP, politică de folosire AI și reguli de review | Configurează o dată și verifică accesul la sursa exactă; gestionează membrii proiectului | Vede disponibilitatea și ce poate folosi în proiect; nu trebuie să introducă secrete sau să refacă setup-ul |
| Credențiale comune, utilizare AI | Adminul stației gestionează conexiunile partajate în setup-ul local. Managerul de proiect decide ce integrări și ce date sunt permise în proiectul său. | Poate folosi numai capabilitățile aprobate; pentru trimiterea de conținut la model rămâne consimțământul explicit din UI |
| Propunere, draft, criterii și colaborare | Poate propune sau revizui cerința și asigna responsabili | Creează și editează draftul propriu, cere review, comentează și propune o decizie sau actualizare |
| Asociere PR, citire dovezi și verificare manuală | Poate inspecta și revizui; aprobă derogările/schimbările de politică cu motiv | Atașează PR-ul din repo-ul aprobat, poate solicita refresh read-only și revizui feature-ul colegului dacă e desemnat; vede motivele pentru dovezi lipsă |
| Decizii aprobate, rezolvarea conflictului cu o regulă obligatorie | Aprobă revizia exactă, cu justificare | Propune soluția și documentează efectele. Schimbarea unei reguli aprobate necesită o nouă aprobare |
| Scrieri în instrumente externe | Numai când politica și permisiunile furnizorului permit, cu confirmare distinctă dacă sunt inițiate din Prism | Poate lucra în IDE și în GitHub cu propriile drepturi. Nu primește implicit dreptul de a publica, muta boardul sau face merge prin credențialele configurate de Manager |

Drepturile de proiect se verifică pe server la fiecare acțiune. Accesul la un proiect nu acordă acces la altul sau la setările globale. O integrare configurată central oferă acces doar la datele și operațiile aprobate pentru acel proiect. Identitatea Prism, o identitate delegată și actorul confirmat de provider se afișează separat. Setup-ul V2 rămâne o stație loopback: demo-ul cu trei sesiuni de browser dovedește roluri și colaborare locală, nu distribuție în rețea. SSO, acces remote și operare multi-stație fac parte dintr-un pilot separat.

## Parcursul celor trei persoane

1. **Manager** setează sursele, rolurile și politica de review. În setup vede distinct `Cont configurat`, `Sursă verificată`, `Citire permisă`, `Scriere permisă` și `Necesită reconectare`, după operație. Aprobă decizia de business și adaugă Dev A și Dev B la proiect.
2. **Dev A** deschide **Features → New feature**, vede imediat ce există deja și alege să extindă un feature în loc să-l dubleze. Implementează în editorul preferat, atașează PR-ul la noua propunere și cere review.
3. **Dev B** vede cererea în **De revizuit**. Deschide feature-ul în Prism și vede criteriul, decizia activă, head-ul PR-ului, ce spune CI și ce probă îi revine. După proba manuală, salvează verdictul; Dev A îl vede cu autorul și SHA-ul. Cei doi își pot inversa rolurile pe următorul feature. Un Manager intervine când e nevoie de o decizie, o derogare sau de configurare.

## Ce trebuie să fie ușor de găsit

| Ecran | Comportament și criteriu UX |
|---|---|
| **Features** | Vedere comună cu filtre **Ale mele**, **De revizuit**, **În lucru**, **Livrate**. Distinge starea feature-ului de pe board, starea PR-ului și starea dovezilor. Afișează responsabilul și următorul pas; filtrele rămân la revenirea din detaliu. |
| **New feature / Design feature** | Aceeași verificare din Project Brain, fără wizard separat. Rezultatul apare lângă cerere, cu motiv și acțiune clară. Trecerea la un feature găsit păstrează draftul. Statusurile „Se verifică”, „Date parțiale” și „Surse indisponibile” au mesaje distincte. |
| **Feature → Overview** | Cerința, deciziile active, persoanele implicate și rezumatul **Ce / Când / Cine** sunt vizibile fără să deschizi altă aplicație. Istoricul și comentariile rămân pe feature. |
| **Feature → Delivery** | Head-ul revizuit și starea dovezilor sunt vizibile lângă acțiunea principală. Afișează criteriile cu rezultatele, apoi diff, loguri și surse în detalii. Developerul vede o acțiune utilă sau motivul pentru care nu o poate efectua. |
| **Monitoring → Team Activity** | Managerul vede contribuțiile observate în proiect și poate deschide feature-ul, PR-ul sau verdictul din spatele unui total. Developerul își vede propria activitate agregată; contribuțiile colegilor rămân vizibile în contextul feature-urilor la care are acces. [Contractul raportului](07-monitoring-team-activity.md). |

**Probă de utilizare:** un Developer care nu a făcut setup-ul trebuie să poată găsi feature-ul livrat cu sursa și autorii înregistrați, apoi să afle ce criteriu mai trebuie verificat fără să deschidă altă aplicație. Pentru logul complet sau analiza de cod, poate urma linkul la sursa originală. Testăm căutarea și review-ul la tastatură, mesaje de stare lizibile fără coduri de culoare și layout fără scroll orizontal la 390 px pentru fluxul de bază; difful brut poate avea propriul scroll.

**Demonstrație locală:** contul Manager și Developerul seed-uit pot fi refolosiți; al doilea Developer se adaugă din [Admin dashboard V2](../Documentation%20V2.0/09-demo-echipa.md#adaugă-un-developer-din-admin-dashboard), prin canalul privat prevăzut în runbook. Pentru scenariul V3 se folosesc trei sesiuni separate, același proiect, plus un proiect de control inaccesibil developerilor. Probele pe provider folosesc ținte dedicate.
