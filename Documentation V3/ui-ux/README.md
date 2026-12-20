# DEV PRISM AI — propunere de redesign UI/UX

**Recomandare:** Prism să se deschidă pe lucrul echipei, nu pe instrumentele din spate. Punctul de intrare este **New feature**: scrii ce trebuie să se schimbe, vezi dacă există deja, salvezi și alegi cum continui. În feature, **Review & evidence** răspunde la întrebarea „Ce ne mai lipsește ca să livrăm?”.

**Stadiu: propunere, nu interfață implementată.** Propunerea păstrează direcția [V3 de produs](../README.md) și descrie inclusiv schimbări de navigație și flux care merită testate înainte de a fi aplicate peste tot.

| Obiectiv | Ce trebuie să poată face utilizatorul |
|---|---|
| **Consistent** | Găsește registrul în același loc, cu sau fără tracker. Recunoaște aceeași acțiune principală și aceleași tipuri de stare în orice pagină. |
| **Ușor de folosit** | Își salvează cererea fără să configureze IBM, Penpot sau runnerul. Dacă o operație este blocată, vede ce poate face acum și poate reveni la același feature. |
| **Cu sens** | Vede ce exista deja, ce s-a verificat, pe ce revizie, de către cine și ce lipsește. Un build verde nu este prezentat ca verdict asupra tuturor criteriilor. |

| Document | Conținut |
|---|---|
| [01 — Auditul interfeței actuale](01-audit.md) | Probleme din cele trei conversații, verificate în cod acolo unde a fost posibil; ce s-a corectat deja și ce rămâne de rezolvat la nivel de produs. |
| [02 — Navigație, ecrane și fluxuri propuse](02-redesign.md) | Schițe text pentru Overview, creare și review; comportamentul pentru Manager și Developeri; ce păstrăm din Board, Ask Prism și Monitoring. |
| [03 — Reguli comune de interfață](03-reguli-ui.md) | Butoane, ierarhie, teme, accesibilitate, terminologie și exemple de mesaje pentru permisiuni, salvare și dovezi. |
| [04 — Implementare și validare](04-plan-si-validare.md) | Primul increment, migrarea fără pierderea linkurilor, matricea de teste și cum măsurăm dacă schimbarea chiar ajută. |
| [05 — Audit aprofundat: așteptare și întreruperi](05-audit-responsiveness.md) | Unde se blochează interacțiunea, ce se schimbă fără intervenția utilizatorului și ce am reprodus în Chrome. |
| [06 — Contract de interacțiune și organizare desktop](06-interactiune-desktop.md) | Cum se comportă fiecare tip de operație, ce rămâne utilizabil și cum organizăm spațiul de lucru în ferestre de desktop. |
| [07 — E2E: latență, concurență și revenire](07-e2e-responsiveness.md) | Ce mutăm din testele actuale, ce cazuri lipsesc și ce praguri măsurăm. |

## De unde provin observațiile

Feedback și rezultate consemnate în sesiunile **UI enhancements**, **e2e tests** și **Prism față de alte IDE-uri**, cu verificare în codul React și în documentația V2/V3. Referința auditului static: `DEV` la `502232b`, inclusiv fișierele frontend aflate în lucru la momentul analizei. Browserul a confirmat că instanța locală cere autentificare; ecranele autentificate nu au fost reverificate live în această analiză. Rezultatele E2E citate sunt anterioare; scenariile din plan sunt propuneri de validare.

**Extinderea din 20 decembrie 2026:** analiza de responsiveness urmărește reacția UI-ului la acțiuni, întârzieri, refresh și întreruperi, precum și ierarhia în ferestre de desktop. [Trei comportamente](05-audit-responsiveness.md#ce-am-reprodus-în-chrome) au fost reproduse în Chrome pe buildul servit local, cu răspunsuri API simulate și fără accesarea datelor reale. Testarea pe mobil nu intră în criteriile acestei propuneri.
