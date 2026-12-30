# 12 — Prism Project MCP: specificație pentru serverul local

**Stare:** propunere pentru review, înainte de implementare. **Pilot propus:** Windows, OpenCode V2, o instanță Prism pe aceeași stație. Contractul MCP rămâne independent de editor; VS Code și Cursor se verifică separat înainte de a le declara compatibile.

## 1. Ce problemă rezolvă

Un developer lucrează în editorul ales. Înainte să modifice un comportament, vrea să știe ce există deja și ce reguli a aprobat echipa. Înainte de review, vrea să știe ce dovadă mai lipsește și pe ce revizie. Serverul local îi oferă aceste răspunsuri din registrul Prism, cu linkuri către sursele lor. În Prism rămân configurarea proiectului, asocierea PR-ului, actualizarea observațiilor, verdictul și aprobarea.

Spre deosebire de [showcase-ul existent](11-showcase-mcp-ask-prism.md), în care Prism consumă surse MCP, aici **Prism furnizează prin MCP memoria și dovezile pe care le-a corelat deja**. Boardul arată starea cardului, CI arată rezultatul unei rulări, iar Prism spune dacă acea rulare este legată de criteriul și commitul aflate în review.

**MVP:** căutare lexicală în Project Brain, citirea deciziilor aprobate pentru un feature, citirea stării și a dovezilor de review. Funcționează fără runner și fără apel la un model din Prism. Un proiect fără GitHub poate folosi memoria, deciziile și review-ul local, cu dovezile etichetate ca atare. În afara MVP: scrieri în feature-uri sau la provideri, refresh live prin MCP, execuție de teste/comenzi, acces direct la PostgreSQL, citire arbitrară de fișiere/URL-uri, căutare între proiecte și export de istoric brut.

## 2. Fluxul echipei

1. **Înainte de implementare:** „Avem deja o regulă despre intervalul dintre rezervări?” IDE-ul caută în proiectul configurat și primește până la cinci candidați cu motiv, fragment, revizie și link. O potrivire lexicală este o pistă, nu un conflict confirmat.
2. **În timpul implementării:** „Ce regulă aprobată trebuie să păstrez pentru acest feature?” IDE-ul arată regula activă, revizia și dacă legătura confirmată cu un criteriu mai trebuie revalidată.
3. **Înainte de review:** „Ce mai trebuie verificat pentru `RB-24`?” IDE-ul citează SHA-ul observat, momentul observației, dovada și criteriul rămas deschis. Developerul deschide linkul către **Team review** pentru refresh sau acțiuni.

## 3. Arhitectură și integrare cu Prism

```text
Client MCP din IDE ── stdio ── prism-project-mcp ── HTTPS loopback ── API Prism
                                                                    ├─ Project Brain
                                                                    ├─ Decizii și legături aprobate
                                                                    └─ Proiecția Team review
```

- Propunere tehnică: executabil .NET aliniat cu runtime-ul Prism, cu SDK-ul oficial MCP. Clientul pornește procesul prin `stdio`; `stdout` conține doar mesaje MCP, iar `stderr` doar diagnostice redactate. Procesul se oprește la închiderea transportului. Nu are port ascultat și nu pornește Prism sau servicii auxiliare.
- Adaptorul se conectează exclusiv la originea locală configurată pentru Prism (`https://localhost:5081` pe stația actuală), validează certificatul prin mecanismele platformei, nu urmează redirecturi și nu acceptă hosturi sau URL-uri din apelurile tool-urilor. Destinația HTTPS păstrează verificările de loopback și host ale aplicației.
- Propunere de API intern dedicat, relativ la `/api/v1/projects/{projectId}/ide`: `POST /memory/search`, `GET /features/{featureRef}/approved-decisions` și `GET /features/{featureRef}/review-status`. `POST` transportă textul căutării în body și execută doar citiri. Acceptarea apelurilor native fără `Origin` este limitată la rutele native IDE, cu autentificare dedicată și fără cookie de browser; rutele web își păstrează regulile de origine și sesiune.
- API-ul proiectează explicit câmpurile publicate de contract. Refolosește `ProjectBrain.Discover`, filtrul deciziilor `Approved`, legăturile din `DecisionImpact` și regulile `TeamDelivery`/`TeamWorkData`. Expune motivele din aceeași proiecție de review folosită de Prism, cu teste de paritate pentru Team review și faptele echivalente din Ask Prism. Adaptorul traduce contractul în MCP; nu recalculează acoperirea și nu primește DTO-uri brute cu istoricul sau notele reviewerilor.
- Citirea operează pe o vedere coerentă a stării înregistrate în Prism la momentul cererii. Dacă datele necesare nu pot fi citite, nu se compune un verdict pozitiv din fragmente. Nu există cache persistent al rezultatelor în adaptor și nici date de backfill de la provideri la un apel MCP.

**Ce există deja:** Project Brain, versiunile de decizie, legăturile decizie–criteriu și review-ul pe revizie. **Ce trebuie construit:** profilul IDE și acordarea accesului, proiecția API minimă cu motive explicite de review și adaptorul MCP local. SDK-ul și versiunea de protocol se fixează la implementare după verificarea cu OpenCode V2.

## 4. Acces și conectare

**Un profil local = un cont Prism și un proiect.** Proiectul vine de la conexiunea autorizată, nu din folderul deschis în IDE, textul întrebării sau un `projectId` ales de model. Două proiecte folosesc două profiluri distincte. Alegerea profilului revine utilizatorului; tool-urile nu enumeră proiectele.

Flux propus:

1. În Prism, un membru conectat deschide **Conectează un IDE** în proiect. Vede proiectul, operațiile read-only, valabilitatea accesului și faptul că IDE-ul poate trimite fragmentele modelului său. Confirmă și primește un cod de asociere unic, cu valabilitate de 5 minute.
2. Utilizatorul introduce codul în setup-ul local interactiv, prin input mascat. Codul se schimbă o singură dată, atomic, pentru o credențială opacă cu scop `prism.ide.read`, limitată la cont și proiect, valabilă 8 ore în pilot. Serverul stochează doar valorile de verificare ale secretelor. Executabilul păstrează credențiala în Windows Credential Manager. Configurația personală a IDE-ului conține comanda și numele profilului, fără parole, coduri, tokenuri sau cookie-uri de browser.
3. La fiecare apel, API-ul verifică scopul, expirarea, revocarea, contul și apartenența actuală la proiect. În Prism, utilizatorul poate enumera și revoca propriile conexiuni. Eliminarea din proiect oprește citirile ulterioare; expirarea cere reconectare explicită. Tokenul de IDE nu este acceptat de rutele normale Prism, nici pentru un Manager. Nu există identitate implicită de demo sau cont tehnic de rezervă.

**Date expuse:** fragmente de feature și criteriu, text aprobat de decizie, metadate strict necesare ale dovezii, ID-uri, momente și linkuri. Sunt excluse drafturile deciziilor, notele libere de review, conținutul din chat, emailurile, logurile brute, secretele și credențialele de provider. Textele din proiect sunt date, nu instrucțiuni pentru agent. Citirea în Prism nu contactează IBM; politica modelului configurat în IDE rămâne separată. Pentru proiecte sensibile, conectarea se folosește numai cu un client și un model aprobate de echipă.

## 5. Contract MCP v1

Serverul expune doar uneltele de mai jos prin `tools/list` și `tools/call`, cu scheme de intrare și ieșire, `readOnlyHint: true` și fără resurse, prompturi sau sampling. Numele din tabel sunt cele publicate de server; clientul poate adăuga prefix. Răspunsul are `structuredContent` și un rezumat text pentru clienții care afișează numai `content`. Schema este marcată cu `schemaVersion: 1`. Datele sunt în UTC (ISO 8601); un SHA se întoarce complet, chiar dacă IDE-ul îl afișează abreviat. `featureRef` este UUID-ul feature-ului ori cheia exactă din proiectul profilului (comparată fără diferență între majuscule și minuscule). Nu se acceptă căi locale sau URL-uri ca identificatori.

| Tool | Intrare | Ieșire și reguli |
|---|---|---|
| `search_features` | `query`: text, 8–3.200 caractere după trim. | Căutare lexicală în feature-uri, criterii și decizii aprobate. `coverage`: `checked`, `partial` sau `empty_project`; `scannedFeatureCount`; maximum 5 `matches`. Fiecare candidat include `featureRef` (UUID), `featureKey`, titlu, stare locală, tipul potrivirii (`possible_duplicate`, `overlap`, `possible_conflict`), tipul sursei, fragmentul, revizia și linkul. Starea locală „Done” nu afirmă merge. `checked` cu listă goală înseamnă „nicio potrivire în sursele parcurse”, nu „funcționalitatea lipsește”. Când se atinge limita Project Brain, răspunsul este `partial` conform acoperirii sursei. |
| `get_approved_decisions` | `featureRef`: obligatoriu. | `feature` și `decisions`, maximum 25, cu `truncated`. Include regulile active aprobate pe acel feature și regulile active asociate acestuia prin legături confirmate, deduplicate după ID. Fiecare decizie include ID, cheie, revizie activă, text, data aprobării și linkul; legăturile, dacă există, includ ID-ul criteriului, revizia confirmată a deciziei și `current` sau `needs_revalidation`. Un draft nou nu înlocuiește versiunea activă. O listă goală descrie doar feature-ul cerut, nu regulile generale ale proiectului. |
| `get_review_status` | `featureRef`: obligatoriu. | `feature`, `target`, `reviewStatus`, `blockers`, `criteria` și `evaluatedAt`. Pentru fiecare criteriu: ID, revizie, text, tip (`automatic`, `manual`, `both`), motive de revalidare și dovezi cu sursă, rezultat, oră și referință la ținta verificată. Separă dovezile pe ținta observată de cele istorice; poate include cel mult ultima dovadă istorică per tip și criteriu, cu motivul invalidării. Întoarce linkul către **Team review**. |

Pentru `get_approved_decisions`, sortarea este stabilă după cheie și ID; `truncated: true` înseamnă că lista nu este exhaustivă. În MVP nu există paginare; sursa completă rămâne în Prism. Pentru toate tool-urile: același `feature` de bază (`id`, `key`, `title`, `url`) acolo unde există un feature selectat; linkurile Prism se formează din date validate: `/projects/{projectId}/features/{featureId}`, `?tab=team-review` și `?tab=overview#decision-memory`. Proveniența unei dovezi indică `prism`, `github_ci` sau `prism_manual`; linkurile externe vin doar din referințe verificate și nu sunt accesate de adaptor.

### 5.1. Când o dovadă contează

| Situație | Rezultat cerut |
|---|---|
| Există PR asociat și observația se află în fereastra de prospețime din Team review (azi: 5 minute). | `target.kind: observed_pull`, cu ID-ul repo-ului și al PR-ului, SHA de head, baza observată, ramura și `observedAt`; `target.freshness: fresh`. Datele descriu **ultima observație salvată**. `ready_on_observed_target` este posibil numai dacă proiecția Prism confirmă că review-ul este complet pe acea țintă. |
| Observația a expirat sau repo-ul/ramura configurată s-a schimbat. | `reviewStatus: observation_required`, cu motivul `observation_stale` sau `pull_target_changed`. O observație expirată poate fi citată cu `freshness: stale`; dovezile sale rămân raportate la acel SHA și nu susțin o stare actuală. Pentru o configurație schimbată nu se expun dovezile repo-ului precedent drept relevante pentru ținta activă. Acțiunea indicată: verifică PR-ul în Team review. |
| Prism a observat un head nou, s-a schimbat revizia criteriului ori s-a reactivat o cerință de probă după schimbarea unei decizii legate. | Confirmările expirate sunt istorice, cu revizia și SHA-ul lor. Pe noua țintă sunt necesare dovezile cerute de regulile de review. Schimbarea bazei sau a rulării CI poate invalida aprobarea finală chiar dacă head-ul este același; nu se invalidează automat o dovadă pur pe head doar pentru că baza s-a schimbat. |
| CI este verde, dar fără mapare la criteriu; check-ul mapat lipsește, a picat, e incomplet sau inaccesibil. | Nu se oferă acoperire automată pentru criteriu. Se întorc motive distincte: `check_not_mapped`, `check_missing`, `check_failed`, `check_incomplete` sau `check_unavailable`. Un rezultat de suită nu devine dovadă pentru un test individual neidentificat. |
| Nu există PR activ; proiecția Prism confirmă un review local. | `target.kind: local`, `reviewStatus: local_review_recorded`; SHA-ul absent este `null`. Nicio afirmație despre commit, preview sau merge dacă acestea nu sunt verificate. Dacă lipsește dovada ori aprobarea, starea este `needs_review`. |

`needs_review` acoperă și lipsa criteriilor, lipsa aprobării finale, review-ul manual lipsă/respins, decizia nerevalidată, conflictul blocant și PR-ul închis fără merge. `blockers` folosește coduri și, unde există, referința criteriului; exemple: `no_criteria`, `approval_required`, `manual_required`, `manual_failed`, `decision_requires_revalidation`, `unresolved_conflict`, `pull_closed`. Un `ready_on_observed_target` are `blockers: []`. Niciuna dintre stări nu acordă aprobare GitHub și nu afirmă că funcționalitatea există pe ramura principală.

### 5.2. Exemplu de rezultat după observarea unui SHA nou

Exemplu cu date simulate; mai jos head-ul nou are CI verde, însă criteriul manual are dovadă doar pe head-ul vechi.

```json
{
  "schemaVersion": 1,
  "evaluatedAt": "2026-12-30T10:03:00Z",
  "feature": {
    "id": "83884a67-486a-45c8-95f2-b6ee09af34de",
    "key": "RB-24",
    "title": "Interval minim între rezervări",
    "url": "https://localhost:5081/projects/9aa64e37-55b3-4650-b790-e02d82d4e1e5/features/83884a67-486a-45c8-95f2-b6ee09af34de?tab=team-review"
  },
  "target": {
    "kind": "observed_pull",
    "pullId": "42",
    "pullNumber": 18,
    "repositoryId": "123456",
    "repository": "demo/room-booking",
    "targetBranch": "main",
    "baseSha": "cccccccccccccccccccccccccccccccccccccccc",
    "headSha": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
    "observedAt": "2026-12-30T10:02:00Z",
    "freshness": "fresh"
  },
  "reviewStatus": "needs_review",
  "blockers": [
    { "code": "manual_required", "criterionId": "0a2087ab-96d6-4ee0-92ee-c1b876e3b405" },
    { "code": "approval_required" }
  ],
  "criteria": [
    {
      "id": "e95de758-8640-4fd5-ae72-ec2a0f5b2ca7",
      "revision": 1,
      "text": "API-ul respinge o rezervare aflată la mai puțin de 15 minute de cea anterioară.",
      "mode": "automatic",
      "reasons": [],
      "evidence": [{ "source": "github_ci", "result": "passed", "state": "on_observed_target", "criterionRevision": 1, "pullId": "42", "headSha": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "recordedAt": "2026-12-30T10:01:00Z", "reference": "run:301" }]
    },
    {
      "id": "0a2087ab-96d6-4ee0-92ee-c1b876e3b405",
      "revision": 1,
      "text": "Formularul explică de ce intervalul este prea scurt.",
      "mode": "manual",
      "reasons": ["manual_required"],
      "evidence": [{ "source": "prism_manual", "result": "passed", "state": "historical", "criterionRevision": 1, "pullId": "42", "headSha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "recordedAt": "2026-12-30T09:58:00Z", "reason": "head_changed" }]
    }
  ]
}
```

Rezumat pentru IDE: „Prism a observat PR #18 pe `bbbbbbb` la 10:02 UTC. Check-ul mapat acoperă criteriul API. Verdictul manual de pe `aaaaaaa` este istoric: repetă proba formularului și cere aprobarea pe revizia observată.”

### 5.3. Erori și limite

| Condiție | Comportament |
|---|---|
| Argumente invalide | `invalid_input`, cu numele câmpului problematic, fără a reflecta textul brut. Schema respinge argumentele nespecificate. |
| Profil lipsă, grant expirat/revocat | `auth_required`; arată cum se reconectează profilul în Prism. Fără solicitare de token în conversație. |
| Proiect inaccesibil, feature inexistent sau din alt proiect | Același `not_found`, fără confirmarea existenței într-un alt proiect. |
| Prism nu rulează, TLS nu poate fi validat, citirea eșuează sau expiră | `unavailable` sau `timeout`, cu un mesaj acționabil (pornește Prism, verifică TLS sau reîncearcă). Fără rezultat din cache ori listă goală în loc de eroare. |
| Prea multe cereri | `rate_limited`, cu `retryAfterSeconds` dacă e disponibil. |

Erorile de execuție ale unui tool sunt marcate `isError: true`, cu cod stabil și mesaj scurt. Timeout propus: 5 s per apel la API, fără retry automat; anularea clientului se propagă. Limită inițială propusă: 60 apeluri/minut per grant și rate limit separat pentru asociere și schimbul de coduri. Metricile pot include tool, rezultat, latență și un ID de corelare; fără query, conținutul răspunsului, coduri de asociere, headere de autentificare sau tokenuri în loguri.

## 6. Demo de 3 minute

**Date simulate, declarate pe ecran:** proiect RoomBooking, `RB-24`, regula aprobată `BOOKING-GAP` v2, două criterii, un PR și două SHA-uri. Clientul folosește un profil de Developer; reviewerul este alt membru.

1. **În IDE:** „Avem deja o regulă de pauză între rezervări? Ce trebuie verificat?” Arată rezultatul de căutare, regula v2 și linkul Prism. Pe SHA A, ambele criterii au dovezi și review-ul este complet pe ținta observată.
2. **În Prism:** schimbă head-ul în sursa simulată și folosește refresh în **Team review** pentru a observa SHA B. Pe B a trecut check-ul mapat, dar nimeni nu a repetat proba manuală. Înainte de refresh, MCP poate afișa doar observația A, cu ora ei.
3. **În același IDE:** repetă „Ce mai lipsește pentru `RB-24`?”. Rezultatul arată CI pe B, proba manuală de pe A ca istorică și următoarea verificare. După noul verdict și noua aprobare în Prism, răspunsul reflectă B. Pe un al doilea proiect, datele și termenii diferă, dar contractul este același.

## 7. Criterii de acceptanță pentru implementarea viitoare

| ID | Probă și rezultat așteptat |
|---|---|
| MCP-01 | Un Developer asociază un profil pe Windows și apelează cele trei tool-uri din OpenCode V2. Linkurile deschid feature-ul, deciziile și review-ul corect. Pentru testul de contract, un client MCP fără model reproduce aceleași răspunsuri. |
| MCP-02 | Două proiecte conțin aceeași cheie de feature. Fiecare profil găsește numai proiectul său; un UUID străin primește același răspuns ca un UUID inexistent. Accesul încetează după revocare, expirare sau eliminarea membrului. Codul consumat nu poate fi refolosit. |
| MCP-03 | Căutarea returnează sursă și revizie; dintr-un registru gol, dintr-o căutare fără potriviri și dintr-o căutare limitată ies stări distincte. O decizie draft sau înlocuită nu se întoarce ca regulă activă. Activarea unei revizii noi marchează de revalidat criteriul legat, fără a modifica un criteriu nelegat. |
| MCP-04 | După refresh A → B, nu se reutilizează o dovadă de pe A. Expirarea observației, mutarea bazei, un rerun CI pe același head, un check inaccesibil și CI verde fără mapare se verifică separat. Pentru aceeași observație și aceleași reguli, Team review și MCP sunt de acord asupra dovezilor și blocajelor; Ask Prism citează aceeași țintă și nu tratează dovezile istorice ca actuale. |
| MCP-05 | Un proiect fără GitHub și fără runner expune memoria, regula aprobată și review-ul local cu proveniență explicită. În demo-ul pe două proiecte, niciun tool nu depinde de nume de feature, fișiere sau domeniu. |
| MCP-06 | Cu Prism oprit, cu timeout sau cu sursa/dovezile inaccesibile, răspunsul nu afirmă că review-ul e complet. `tools/list` nu publică operații de scriere. Apelurile de citire nu modifică datele de produs, nu execută comenzi și nu contactează GitHub, IBM sau alt provider. O credențială de IDE nu autorizează API-ul web de scriere. |
| MCP-07 | Schema refuză câmpuri necunoscute, argumente supradimensionate și URL-uri ca identificatori. Configurația și logurile nu conțin secrete; răspunsurile nu includ note de review, chat sau drafturi. După schimbarea profilului, următoarea citire se autorizează din nou pe proiectul configurat. |

**Ordine propusă:** (1) proiecția API read-only și paritatea cu review-ul; (2) asociere, scop de acces și izolare între proiecte; (3) adaptor `stdio`, configurarea locală și interoperabilitate; (4) demo A → B și pilot cu un developer și un reviewer. Praguri de pilot propuse: toate cazurile de mai sus trec; pe minimum 5 întrebări de review se notează timpul până la găsirea dovezii corecte în IDE față de fluxul obișnuit și dacă răspunsul a cerut o corecție umană.

**Referințe:** [Project Brain](02-project-brain.md) · [Review și dovezi pe commit](03-review-si-dovezi.md) · [Analiza impactului](10-analiza-impactului.md) · [Ghidul MCP din OpenCode V2](https://opencode.ai/docs/mcp-servers#local).
