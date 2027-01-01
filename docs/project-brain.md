# Project Brain și memoria proiectului

În **New feature**, **Design feature** și **Edit proposal**, panoul **What already exists** caută automat, local, când cererea este suficient de clară. Caută doar în proiectul activ: feature-uri, criterii și decizii aprobate. Un rezultat poate indica un posibil duplicat, o suprapunere sau un conflict. O potrivire citează ce s-a comparat, dar nu dovedește comportamentul codului; lipsa unei potriviri nu înseamnă că funcționalitatea lipsește.

Deschide sursa separat pentru a păstra draftul. Poți salva propunerea înainte de a decide cum continui. Pe un feature salvat, revizuiește candidații în **Review & evidence → Project memory**. Un conflict local nerezolvat poate bloca aprobarea dovezilor; verdictul de conflict cere rolul corespunzător. Relația și verdictul rămân legate de reviziile examinate.

## Cum citești rezultatul

- **No feature records yet.** Proiectul nu are fișe de comparat în această căutare. Poți salva cererea și începe să construiești memoria proiectului.
- **No match in the checked records.** Căutarea a rulat. Dacă apare și **Partial coverage**, o parte din surse sau rezultate a fost omisă din cauza limitelor.
- **Similar feature**, **Possible duplicate**, **Overlap** sau **Possible conflict**. Citește fragmentul sursă și revizia înainte să decizi dacă adaptezi o cerință existentă, adaugi una nouă sau ceri clarificări. Dacă apare un PR, verifică și data observației.

[Componenta de căutare](../web/src/ProjectBrain.tsx) așteaptă aproximativ 550 ms după tastare și începe de la 8 caractere. [Backendul](../src/DevPrism.Api/Features/ProjectBrain.cs) compară cu până la 300 de feature-uri recente și un set limitat de decizii aprobate; afișează cel mult cinci potriviri. Normalizează diacriticele și folosește echivalențe RO/EN, de exemplu „adăuga un produs” și „add product”. Aceeași acțiune și același obiect contează mai mult decât cuvintele comune dintre „adăugare produs” și „căutare produse”. Căutarea citește și observațiile despre PR deja înregistrate.

La **Generate specification with AI** și **Generate visual draft with IBM**, Prism adaugă și numele proiectului, un eșantion din registru și fragmente de cod de la un commit verificat. Această citire are loc la generare, cu acord; nu este o indexare continuă. Vezi [contextul folosit la generare](design.md#contextul-folosit-la-generare).

## Decizii și efect asupra review-ului

În **Overview → Decision memory** propui o regulă și o justificare. Managerul aprobă revizia exactă. O schimbare păstrează textul anterior în istoric și necesită o nouă aprobare. Ask Prism și planificarea pot include deciziile aprobate în context; niciun model nu schimbă regula activă.

- [Conflicte semantice](conflicte-semantice.md): compari la cerere un lot de fragmente aprobate pentru trimitere la IBM. Funcția nu blochează singură aprobarea și nu trimite date în timpul tastării.
- [Analiza impactului](analiza-impactului.md): vezi criteriile legate explicit de o regulă și ce trebuie revalidat după aprobarea unei alte revizii. Candidații neconfirmați nu schimbă dovezile.

**Caz existent — rezervări de săli:** o regulă aprobată permite ca următoarea rezervare să înceapă exact când se termină prima. O propunere care tratează acest caz drept suprapunere merită comparată cu regula. În [scenariul de test](../tools/e2e/business-rules.test.mjs), echipa validează semnalul semantic, leagă explicit criteriul de decizie și vede ce dovadă cere revalidare după o revizie a regulii. Un criteriu separat despre afișarea capacității sălii nu își pierde dovada dacă nu este legat de regula schimbată.

**Limite:** căutarea implicită este lexicală. Oferă piste în registrele și sursele observate de Prism; nu indexează automat chatul personal, codul sau PR-urile neasociate. Un `Done` pe board nu dovedește că un PR s-a integrat sau că funcționalitatea mai este prezentă pe `main`.
