# 10 — Analiza impactului când se schimbă o regulă

**Stare: implementare inițială, verificată în Chrome pe PostgreSQL izolat.** Folosește legăturile decizie–criteriu confirmate separat în Team review. [Detectorul semantic](09-detectare-conflicte-semantice.md) ajută la găsirea unei relații, dar nu creează singur o legătură. [Ask Prism](11-showcase-mcp-ask-prism.md) citește aceeași analiză factuală.

## Parcurs disponibil

1. În **Team review → Decision links**, managerul sau reviewerul desemnat confirmă asocierea unui criteriu la o decizie aprobată și consemnează motivul.
2. În **Decision memory**, salvează un draft cu aceeași cheie și apasă **Analyze impact** pe noua versiune. Lista confirmată este separată de candidații lexicografici. Previzualizarea nu schimbă dovezile.
3. După aprobarea deciziei, criteriul asociat apare **Needs revalidation**, iar aprobarea nu mai este curentă. Criteriile fără legătură nu își pierd dovada. **Recorded history** păstrează aprobările și verdictele vechi.
4. În **Decision links**, reviewerul justifică **Criterion meaning unchanged** sau alege **Require fresh evidence**. A doua opțiune cere o nouă probă pentru criteriu; un check deja observat nu se consideră o rulare nouă. Aprobarea review-ului rămâne o acțiune separată.
5. În Ask Prism, întreabă „Impact decizie BOOKING-GAP v2”, cu cheia și revizia reale. Fără revizie, interogarea exactă vizează regula aprobată. Răspunsul citește date locale chiar dacă IBM este activ în conversație; nu reverifică MCP, GitHub sau CI.

Legăturile sunt salvate în documentul de review existent; incrementul nu cere o migrare nouă. Lista de impact este limitată la 50 de rânduri din maximum 200 de feature-uri cu legături; dacă limita este atinsă, raportul afișează acoperire parțială. Nu suportă încă text candidat nesalvat, paginare sau relații între proiecte.

## Întrebarea de produs

„Dacă modificăm regula X, ce feature-uri, criterii, teste și aprobări trebuie să reverificăm? Din ce motiv, pe ce revizie și cât de completă e lista?” O căutare după text oferă puncte de plecare, dar nu poate spune ce dovezi sunt încă valabile. Prism trebuie să separe legăturile verificate de ipoteze și să evite atât transferul unei aprobări vechi, cât și invalidarea în masă a unor verificări fără legătură.

**Astăzi:** [Team review](03-review-si-dovezi.md) are criterii și revizii, PR activ, mapări explicite la checks, verdicte manuale și istoric. [Codul de acoperire](../src/DevPrism.Api/Features/TeamWorkData.cs:8) verifică revizia criteriilor și ținta PR-ului; analiza între mai multe feature-uri la schimbarea unei decizii nu există. Un build verde nu dovedește implicit un criteriu de business.

## Prima livrare: preview + reevaluare după revizie aprobată

1. Din **Decision memory → Analyze impact**, un membru cu acces alege un draft salvat pentru previzualizare. Raportul arată lista estimată; nu schimbă decizia, istoricul, criteriile sau starea review-ului. Căile sunt limitate la proiectul activ.
2. Prism calculează lista din legături confirmate și afișează separat candidații din Project Brain. Reviewerul vede pentru fiecare rând: **de ce apare → ce criteriu → ce PR/SHA → ce dovadă → ce verificare urmează**. Un clic deschide sursa exactă, dacă utilizatorul încă are acces. Arată și zonele neacoperite: feature fără relație mapată, PR nerecitit, CI inaccesibil sau rezultat trunchiat.
3. Când revizia nouă a regulii este aprobată prin fluxul existent, marcăm ca **de reverificat față de regula nouă** doar evaluările cu legături confirmate către revizia înlocuită. Verdictul istoric și rezultatul CI original rămân neschimbate. Nu transferăm automat prezența sau rezultatul testului la noua regulă; relația cu noua revizie se confirmă în review.
4. În **Team review**, reviewerul poate revalida legătura la criteriu, poate cere o probă actualizată sau poate nota justificat că regula nouă nu schimbă semantica acelui criteriu. O legătură neconfirmată sau un candidat AI nu modifică acoperirea și nu blochează singur aprobarea. Orice cerință de reverificare aplicată în produs este locală; nu scriem în GitHub sau Azure DevOps și nu schimbăm statusul extern al PR-ului.
5. **Ask Prism**, în modul factual, afișează aceeași proiecție pentru decizia și revizia selectate. Un eventual rezumat AI este în afara acestui increment. Refresh-ul providerului rămâne o acțiune explicită, separată de răspunsul factual.

## Relații, proveniență și stări

| Relație în P0 | De unde vine | Ce putem afirma |
|---|---|---|
| Decizie aprobată la revizia N → criteriu la revizia M | Asociere explicită confirmată de un reviewer autorizat. Semnalul semantic poate sugera asocierea, nu o validează. | Criteriul declarat relevant trebuie reevaluat după înlocuirea regulii. |
| Criteriu → PR și check CI | Maparea din Team review și observația GitHub pentru repo, PR, head și rularea indicată. | Check-ul a avut rezultatul observat pentru acea țintă; nu dovedește alte criterii. |
| Criteriu → probă manuală → aprobare | Verdictul și review-ul deja înregistrate, cu actor, moment și revizii. | Proba aparține condițiilor și țintei revizuite, nu noului text sau altui SHA. |
| Candidat fără asociere | Rezultat lexical sau semantic, cu sursă, revizie și motiv. | Posibil impact, de verificat. Nu se propagă și nu invalidează nimic. |

Raportul de impact are stările **De reverificat**, **Posibil impact**, **Dovadă istorică** și **Date parțiale / indisponibil**. **Nicio legătură înregistrată** nu înseamnă „nu există impact în aplicație”. Un verdict manual consemnat pe un SHA nu este o atestare independentă a buildului unui preview extern.

## Exemplu de scenariu, cu două rezultate diferite

În RoomBooking, regula R-10 permite intervale adiacente pentru sălile obișnuite. Echipa propune o pauză de 15 minute pentru toate sălile, nu doar pentru cele cu pregătire specială.

| Rând în preview | Legătură și dovadă | Ce ar trebui făcut |
|---|---|---|
| C-1: acceptarea unei rezervări la limita celei anterioare | Legătură confirmată la R-10 rev. 3; check dedicat trecut pe SHA A. | Schimbarea poate inversa rezultatul la 10:00–11:00 și 11:00–12:00. Actualizează criteriul și verifică testul pentru noua regulă. |
| C-2: mesajul de disponibilitate | Legătură confirmată la aceeași regulă; verdict manual pe SHA A. | Verifică interfața pentru intervalul afectat. Verdictul anterior rămâne istoric după schimbarea regulii. |
| C-3: afișarea capacității sălii | Nicio legătură confirmată și nicio probă semantică suficientă. | Nu schimba starea dovezii. Spune ce acoperire avem, fără a certifica lipsa impactului. |

Dacă regula rămâne identică, dar PR-ul trece de la A la B, aplicăm regula existentă de review pe SHA. Dacă SHA rămâne A, dar regula aprobată trece de la rev. 3 la rev. 4, rezultatul CI de pe A rămâne un fapt; **validitatea lui ca dovadă pentru rev. 4** este cea care cere reevaluare. Acestea sunt două motive diferite, afișate separat.

## Propunere tehnică

- **Date:** persistăm o asociere cu proiect, ID și revizie de decizie, ID și revizie de criteriu, sursă, actor, moment și stare confirmată/retrasă. Identitățile și istoricul existente rămân. Nu completăm relații fictive din livrări vechi. O observație de impact este o proiecție citibilă, nu un al doilea registru al aprobărilor.
- **Calcul:** un serviciu comun traversează determinist din decizie către criterii confirmate și apoi către observațiile existente despre PR, checks și verdict. P0 nu traversează proiecte, nu ghicește relații prin lanțuri arbitrare și nu indexează simboluri din cod. Rezultatele limitate sunt etichetate. Nicio sursă indisponibilă nu devine o stare favorabilă.
- **Acces:** autorizăm sursa și fiecare nod înainte de a-l arăta sau include într-o explicație. Dacă o sursă nu poate fi citită de utilizator, nu afișăm nici titlul, extrasul sau linkul ei. Reluăm verificarea de acces după revocări; nicio permisiune la un board nu acordă implicit acces la repo, checks ori logs.
- **Aprobare și concurență:** preview-ul are perechea reviziilor regulii și versiunile relevante ale legăturilor. Revalidăm înainte de a confirma o reevaluare ca să nu aplicăm decizii pe o fotografie veche. Pentru P0 derivăm starea curentă prin compararea reviziilor înregistrate, fără un worker care rescrie în masă date istorice. Dacă o schimbare apare în timpul confirmării, răspunsul cere recitirea.
- **Integrare:** aceeași proiecție pentru Decision memory, Team review și Ask Prism; reutilizăm legările de PR și checks existente. MCP poate aduce context explicit, dar PR/checks din implementarea actuală rămân citiri GitHub REST. Logurile Grafana și referințele de design nu devin dependințe certificate doar fiindcă apar în același proiect.

**În afara P0:** graful codului la nivel de funcții sau servicii, impact între proiecte, legarea automată a incidentului de deploy, execuția testelor, notificări în masă și blocarea PR-urilor la furnizor.

## Acceptanță

1. Preview-ul pentru o decizie încă neaprobată explică minimum două criterii legate și un candidat neconfirmat, fără scrieri. Rularea repetată pe aceleași revizii are aceleași rânduri și nu dublează nimic.
2. După aprobarea reviziei, criteriul legat explicit cere reevaluare, dovada veche este încă în istoric și un criteriu fără legătură nu își schimbă starea. Se disting cazurile cu head nou, check rerulat și criteriu editat.
3. Un candidat AI poate fi respins sau confirmat de persoana autorizată. Până la confirmare, nu modifică niciun review. Un repo fără checks nu primește probe fabricate. O revocare sau o schimbare concurentă împiedică afișarea ori confirmarea vechii observații.
4. Același rezultat se vede în UI și în Ask Prism factual, fără apel la model. În testul de pilot, reviewerul trebuie să identifice atât proba care trebuie reluată, cât și proba care nu trebuie repetată; măsurăm omisiunile și revalidările inutile, nu doar numărul de rânduri găsite.
