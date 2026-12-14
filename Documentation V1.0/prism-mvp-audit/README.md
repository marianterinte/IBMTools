# DEV PRISM AI — audit de produs și fiabilitate

**Bază a auditului:** IBMTools `5995f5f`, 12 decembrie 2026. Constatările de mai jos descriu acea versiune. După autorizare, schimbările și dovezile de verificare sunt urmărite separat în [jurnalul de implementare](06-implementare.md).

## Ce produs merită demonstrat

Prism este spațiul de lucru al echipei în jurul unui feature. Dintr-un singur loc, un PM/BA vede cererea și criteriile, un designer consultă referința Figma, un developer verifică planul și diff-ul, iar QA sau reviewerul vede ce s-a testat și ce mai rămâne. Boardul, designul și repo-ul își păstrează autoritatea și linkurile originale; Prism păstrează relațiile, deciziile, aprobările și dovezile. Pentru demo, aceste perspective pot fi arătate de un singur operator. Instalarea actuală nu este un serviciu partajat între utilizatori.

**Recomandarea:** o singură intrare de produs pentru **New feature**, Ask Prism strict informativ și Figma doar pentru citire. Pe scenă, urmărește un feature DishRating pe **GitHub Projects**, cu Figma ca referință opțională. Păstrează aplicația web locală. O demonstrație bună arată că un criteriu are o sursă, cine l-a aprobat, ce commit l-a implementat și ce dovezi îl acoperă.

## Ce am găsit

1. **Ask Prism este încă și un flux de creare.** „Design a feature” și aprobarea brief-ului există în UI; API-ul mai acceptă planificare și acțiuni legacy. Mutarea presupune UI, API și tranziția brief-urilor mai vechi.
2. **„Start implementation” poate scrie pe GitHub înainte de „Publish”.** Workerul încearcă să creeze/refolosească issue-ul și, dacă are permisiuni, să îl adauge sau mute pe board. Un board read-only nu împiedică întotdeauna crearea issue-ului: accesul la repo este separat. Pentru demo recomand implementare locală, urmată de aprobare explicită pentru issue/branch/PR și, dacă e cazul, pentru modificarea boardului.
3. **„Configured” nu înseamnă „Ready”.** Wizardul verifică setări și disponibilitatea runnerului, dar nu accesul real la board, `main`, model ori forma coloanelor. Când `main` avansează după aprobare, recuperarea actuală poate deschide un plan nou care va crea un alt feature la aprobare.
4. **Frame-ul ales în wizard este astăzi un link, nu context de implementare.** Prism nu trimite acel frame la IBM în wizard. Pagina Design poate face două citiri MCP la un singur click. Nu am găsit o cale de încărcare a ecranelor Prism pe canvas în codul auditat. Proveniența componentelor observate este nedeterminată fără linkul exact și istoricul fișierului.
5. **Demo-ul GitHub și Local MVP G0–G3 au criterii diferite.** G0–G3 cere în continuare citiri live din Azure DevOps și Figma prin MCP-ul Prism. Există dovezi istorice pentru o parte din fluxul GitHub/IBM; ele nu închid acele două porți. Recomand să denumim prezentarea **Demo Prism — Feature Delivery (GitHub)** până când se decide explicit cum se raportează la release-ul canonic.

## Documente de lucru

| Fișier | Conținut |
|---|---|
| [01 — Starea reală și dovezi](01-stare-si-dovezi.md) | Hartă UI/API/date, matrice MCP vs Git/REST/GraphQL, limitări, istoric și verificări din acest audit. |
| [02 — Wizard, Ask Prism și riscuri](02-wizard-si-ask-prism.md) | Constatări cu surse și severitate, UX țintă, recuperare, contractul read-only al chatului. |
| [03 — Figma read-only și investigația capturilor](03-figma-read-only.md) | Separarea citirii de scriere, ipoteze verificate, limite, pași pentru investigarea sursei fără editări. |
| [04 — Diferențiere, demo și formă de distribuție](04-demo-si-platforma.md) | Scenariu cu valoare AI, comparativ web/desktop/IDE, parcurs spre utilizare de echipă. |
| [05 — Decizii, backlog și acceptanță](05-decizii-si-acceptanta.md) | Decizii pentru owner, ordinea lucrărilor și verificări observabile înainte de prezentare. |

**Primul increment propus:** alinierea contractelor New feature / Ask Prism și separarea clară a efectelor externe. Apoi preflight și recuperarea. Vezi deciziile D1–D5 din [backlog](05-decizii-si-acceptanta.md). Canonul și ADR-urile rămân sursă de adevăr până la o decizie înregistrată. Acest audit continuă [POC-ul de livrare](../feature-delivery-poc/README.md) și nu îi schimbă rezultatele istorice.
