# Analiza impactului când se schimbă o regulă

**Stare: implementare inițială, verificată în Chrome pe PostgreSQL izolat.** Folosește legăturile decizie–criteriu confirmate separat în Team review. [Detectorul semantic](conflicte-semantice.md) ajută la găsirea unei relații, dar nu creează singur o legătură. [Ask Prism](prezentare-mcp.md) citește aceeași analiză factuală.

## Parcurs disponibil

1. În **Team review → Decision links**, managerul sau reviewerul desemnat confirmă asocierea unui criteriu la o decizie aprobată și consemnează motivul.
2. În **Decision memory**, salvează un draft cu aceeași cheie și apasă **Analyze impact** pe noua versiune. Lista confirmată este separată de candidații găsiți lexical. Previzualizarea nu schimbă dovezile.
3. După aprobarea deciziei, criteriul asociat apare **Needs revalidation**, iar aprobarea nu mai este curentă. Criteriile fără legătură nu își pierd dovada. **Recorded history** păstrează aprobările și verdictele vechi.
4. În **Decision links**, reviewerul justifică **Criterion meaning unchanged** sau alege **Require fresh evidence**. A doua opțiune cere o nouă probă pentru criteriu; un check deja observat nu se consideră o rulare nouă. Aprobarea review-ului rămâne o acțiune separată.
5. În Ask Prism, întreabă „Impact decizie BOOKING-GAP v2”, cu cheia și revizia reale. Fără revizie, interogarea exactă vizează regula aprobată. Răspunsul citește date locale chiar dacă IBM este activ în conversație; nu reverifică MCP, GitHub sau CI.

Legăturile sunt salvate în documentul de review existent; incrementul nu cere o migrare nouă. Lista de impact este limitată la 50 de rânduri din maximum 200 de feature-uri cu legături; dacă limita este atinsă, raportul afișează acoperire parțială. Nu suportă încă text candidat nesalvat, paginare sau relații între proiecte.

## Relații, proveniență și stări

| Relație | De unde vine | Ce putem afirma |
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

## Implementare și verificare

[DecisionImpact.cs](../src/DevPrism.Api/Features/DecisionImpact.cs) ia criteriile legate și observațiile salvate din [review](review-si-echipa.md). Nu indexează codul și nu scrie la furnizori. O schimbare concurentă poate cere reîncărcarea înainte de confirmare. Vezi [probele de impact](verificare.md#conflicte-semantice-și-impact).
