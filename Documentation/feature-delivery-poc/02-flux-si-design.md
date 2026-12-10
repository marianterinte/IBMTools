# 02 — Flux și design

## Intrări în produs

- **Features → New feature:** traseul principal pentru DishRating. Boardul și lista locală au același punct de intrare. Crearea exclusiv locală rămâne disponibilă separat.
- **Ask Prism:** întrebări și răspunsuri despre proiect. Când există o referință validă, răspunsul trimite către feature sau dovada disponibilă în Prism; linkul extern este secundar. Chatul nu declanșează o livrare doar pe baza textului. Istoricul și acțiunile asupra livrărilor vechi rămân accesibile.
- **Request changes** (increment ulterior): pornește wizardul din feature și afișează exact PR-ul și head-ul pe care le va folosi. Dacă PR-ul e închis sau modificat extern, cere o decizie explicită, fără a crea un PR nou din reflex.

## Wizard

**Describe.** Câmp principal cu exemplu: „Vreau să pot redenumi un preparat din listă”. Poți selecta un frame Figma deja salvat în proiect; el devine o referință pe pagina feature-ului și nu intră în prompt. Selectorul pentru un issue existent rămâne o extensie. Repo-ul și trackerul provin din setările deja existente. Lângă **Review plan** se explică exact ce trimiți la IBM prin acel click. Textul rămâne la eroare și la întoarcerea din review.

**Review.** Afișăm titlu, rezultat așteptat, criterii observabile, presupuneri editabile și o zonă compactă pentru ținte și verificări. Nu afișăm taskuri interne înaintea comportamentului pe care îl aprobă utilizatorul. Politica de verificări vine de la runner; criteriile propuse nu sunt teste rulate. Dacă `main` se schimbă, oferim revenire la **Review plan** cu cererea păstrată; nu schimbăm baza sub o aprobare existentă.

```text
New feature                        1 Describe  →  2 Review
Rename Dish
[Ce va putea face utilizatorul                              ]
Acceptance criteria                  Delivery target
[Numele gol este respins          ]   Repo / branch / main @ SHA
[Numele anterior rămâne la eroare ]   GitHub Projects: board selectat
Assumptions                          Checks
[Editare direct în listă          ]   .NET / React + verificări existente
Back                                          Execute
```

**Regula de clarificare.** Preferăm o propunere din prima, cu presupuneri editabile pentru decizii reversibile. Întrebăm o dată (cu 2–3 opțiuni editabile) numai când răspunsul schimbă scopul sau efectul major, de exemplu persistență după restart. Dacă nici după răspuns nu putem construi un plan valid, păstrăm textul și oferim editare, nu încă o rundă automată de întrebări. Erorile de acces, scope și model indisponibil se afișează ca erori de sistem, nu ca întrebări despre produs. După un plan valid, utilizatorul nu trebuie să mai interacționeze cu modelul pentru a edita conținutul aprobat.

## Feature Detail

| Zonă | Conținut și acțiune |
|---|---|
| Antet | Titlu, stare de lucru, acțiunea următoare și rezumat scurt. `PR open`, `Tests passed`, `Product accepted` și `Merged` nu se deduc una din alta. |
| **Overview** | Cerere, criterii și decizii. Card de issue cu titlu, rezumat, stare issue și coloană board distincte. Proveniență și momentul ultimei citiri. |
| **Delivery** | Cronologie, commit verificat, branch, PR, diff pe fișiere, dovezi și review. Valorile vechi sunt vizibile ca istorice și nu deblochează merge-ul. |
| **Design** | Un frame asociat, metadate, imagine când ruta este demonstrată, link original și momentul observării. |
| **Preview** | Pornește/oprește versiunea testată; arată SHA, health, pași pentru demo și starea `Out of date` când există alt head. |

Prima versiune integrează **Overview / Delivery**, cu citirea issue-ului și a PR-ului în Delivery. **Design** apare când există un frame atașat. Folosim antet și componente Prism existente, labeluri textuale lângă culori, diff și loguri în zone expandabile, acțiuni la tastatură și layout pe o singură coloană la lățimi mici. Statusurile se anunță când se schimbă, nu la fiecare poll. `Not linked`, `Unavailable`, `Out of date` și `Access revoked` au texte și remedii distincte.

**După Execute:** pagina rămâne linkabilă în timp ce vedem `Queued`, `Implementing`, `Checks failed` sau `Ready to publish`. La publicare, branch, issue, card și PR apar numai din confirmări separate. Următoarea acțiune se schimbă în funcție de blocaj: `Review changes and publish`, `Refresh plan`, `Retry publishing`, `Refresh sources`. Nu afișăm procente inventate. Vezi diferența dintre Execute și publicare în [decizii](03-arhitectura-si-decizii.md#decizii-de-produs-si-implementare).
