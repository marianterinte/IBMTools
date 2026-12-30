# Project Brain și memoria proiectului

În **New feature**, **Design feature** și **Edit proposal**, panoul **What already exists** caută automat, local, când cererea este suficient de clară. Caută doar în proiectul activ: feature-uri, criterii și decizii aprobate. Un rezultat poate indica un posibil duplicat, o suprapunere sau un conflict. O potrivire citează ce s-a comparat, dar nu dovedește comportamentul codului; lipsa unei potriviri nu înseamnă că funcționalitatea lipsește.

Deschide sursa separat pentru a păstra draftul. Poți salva propunerea înainte de a decide cum continui. Pe un feature salvat, revizuiește candidații în **Review & evidence → Project memory**. Un conflict local nerezolvat poate bloca aprobarea dovezilor; verdictul de conflict cere rolul corespunzător. Relația și verdictul rămân legate de reviziile examinate.

## Decizii și efect asupra review-ului

În **Overview → Decision memory** propui o regulă și o justificare. Managerul aprobă revizia exactă. O schimbare păstrează textul anterior în istoric și necesită o nouă aprobare. Ask Prism și planificarea pot include deciziile aprobate în context; niciun model nu schimbă regula activă.

- [Conflicte semantice](conflicte-semantice.md): compari la cerere un lot de fragmente aprobate pentru trimitere la IBM. Funcția nu blochează singură aprobarea și nu trimite date în timpul tastării.
- [Analiza impactului](analiza-impactului.md): vezi criteriile legate explicit de o regulă și ce trebuie revalidat după aprobarea unei alte revizii. Candidații neconfirmați nu schimbă dovezile.

**Limite:** căutarea implicită este lexicală. Oferă piste în registrele și sursele observate de Prism; nu indexează automat chatul personal, codul sau PR-urile neasociate. Un `Done` pe board nu dovedește că un PR s-a integrat sau că funcționalitatea mai este prezentă pe `main`.
