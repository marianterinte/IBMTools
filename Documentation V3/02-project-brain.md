# 02 — Project Brain: istoric, duplicate și conflicte

**Prioritate P0.** La propunerea unui feature, Prism arată ce comportament similar a fost deja înregistrat, ce a fost integrat și ce decizie aprobată ar putea intra în conflict cu cererea. Rezultatul trebuie să fie suficient de clar pentru ca developerul să poată decide din Prism dacă reutilizează, extinde sau continuă separat.

## Fluxul din New feature și Design feature

1. Developerul completează titlul și descrierea. Când informația e suficientă și utilizatorul a făcut o pauză, Prism verifică automat memoria **proiectului activ**, fără apel la model. Rulează aceeași verificare la intrarea în review dacă textul s-a schimbat. Cererile întârziate pentru o versiune mai veche a formularului nu pot înlocui rezultatul curent. Retry-ul este explicit după eroare; simpla tastare nu declanșează citiri la provider.
2. Panoul **Ce există deja** afișează întâi cel mai util rezultat și motivul. Fiecare candidat include feature-ul, comportamentul comun sau contradictoriu, starea confirmată, data ultimei verificări și dovada disponibilă. Linkurile externe sunt detalii; ideea și sursa trebuie înțelese din Prism.
3. Developerul poate **Deschide feature-ul**, **Propune o extindere**, **Leagă ca relevant** sau **Continuă cu o cerere distinctă**. Deschiderea unui rezultat nu pierde textul propunerii. O extindere a ceva livrat păstrează istoricul și relația cu originalul, fără să-i rescrie retroactiv cerința. Dacă există un conflict plauzibil cu o decizie aprobată, developerul își poate salva draftul; trecerea la „gata pentru livrare” cere soluție documentată și review-ul managerului pentru acele dovezi. Prism nu închide, comasează sau publică automat.
4. Managerul sau reviewerul desemnat poate confirma relația, respinge candidatura sau cere clarificări. Se păstrează verdictul, autorul, momentul și sursele exacte examinate. Schimbarea cererii, a regulii aprobate sau a dovezii relevante marchează verdictul ca istoric și cere revalidare. O respingere nu ascunde permanent cazul dacă sursele s-au schimbat.

| Clasificare | Condiție și mesaj |
|---|---|
| **Posibil duplicat** | Aceeași capacitate, pentru același actor și context, apare într-o altă înregistrare. Afișează dacă este doar planificată, raportată ca livrată sau are integrare verificată. Similitudinea de titlu nu ajunge. |
| **Suprapunere / posibilă extindere** | Capabilitatea e comună, dar rolul, condiția sau rezultatul diferă. Arată exact ce este comun și ce adaugă cererea. |
| **Posibil conflict** | Două afirmații prevăd rezultate incompatibile pentru aceeași situație. Afișează fragmentele și reviziile; excepțiile explicite trebuie vizibile. Modelul, dacă e folosit, propune o relație, fără să confirme singur conflictul. |
| **Nicio potrivire în sursele verificate** | Căutarea a terminat pe sursele disponibile. Nu certifică absența funcționalității în cod sau compatibilitatea cu întregul proiect. |
| **Date parțiale / învechite / indisponibile** | Afișează sursa lipsă, data ultimului rezultat, ce s-a putut verifica și opțiunea de reîncercare. Un proiect gol afișează „Încă nu există feature-uri indexate”, nu o concluzie despre repo. |

## Ce știe și de unde

| Sursă P0 | Informație folosită |
|---|---|
| Registrul Prism | Titlu, descriere, criterii, feature-uri active, finalizate și arhivate, cu starea și revizia lor. Un feature arhivat poate rămâne relevant pentru codul deja livrat. |
| Decizii aprobate | Text, domeniu de aplicare și excepții, revizie, aprobare și justificare. Drafturile pot fi văzute ca drafturi; decizia înlocuită rămâne în istoric și nu este regula activă. |
| GitHub și CI | PR-uri verificate, branch țintă, head, starea de merge, actorii și datele pe care providerul le confirmă, rezultate pe SHA. Boardul citit prin MCP poate furniza context, dar `Done` nu dovedește merge sau comportament. |
| Review uman în Prism | Verdict pe criteriu și confirmarea unui candidat, cu identitatea din sesiune, moment și reviziile evaluate. Comentariile rămân vizibile colegilor; nu devin reguli sau teste. |

Rezumatul **Ce / Când / Cine** separă: cine a propus în Prism, cine a deschis PR-ul în GitHub, cine a revizuit criteriul, când a rulat testul și cine a făcut merge, numai când datele respective există. Autorul unui PR nu este prezentat automat drept singurul implementator; un bot sau un actor necunoscut este indicat ca atare. Pentru **„S-a integrat?”** afișează observația PR-ului pe branch-ul țintă, inclusiv dacă e istorică. Pentru **„Mai funcționează acum?”** cere dovadă pentru revizia curentă; un merge istoric urmat de un revert nu susține acea afirmație.

## Căutare și verificare fără logică specifică domeniului

- **Găsește candidați:** index local Postgres pe proiect, căutare după chei, titlu, descriere, criterii și decizii. Semnale utile: referințe explicite, aliasuri declarate de echipă și potriviri de text. Actualizează indexul la salvarea feature-ului sau a deciziei și la asocierea/reobservarea unui PR; afișează acoperirea și momentul surselor. Pentru două drafturi salvate concurent, recitește potențialele suprapuneri înainte de trecerea la plan sau la review; un timeout nu blochează salvarea draftului.
- **Compară comportamentul:** pentru cazurile valoroase, permite afirmații structurate per criteriu sau decizie: `capabilitate`, `actor`, `precondiție`, `rezultat`, `excepții`. Membrii le pot completa sau corecta. Regulile proiectului sunt date versionate, nu constante în C# sau regex pentru o propoziție. Relațiile de suprapunere/contradicție pot fi propuse când contextul coincide și rezultatele sunt compatibile sau incompatibile; dacă lipsesc informații, cere clarificări în loc să inventezi relația.
- **Ajutor semantic opțional:** dacă potrivirile lexicale ratează reformulări măsurate, evaluează un comparator pe candidați, căutare semantică sau `pgvector`. Căutarea automată locală funcționează fără IBM. Un apel la model cere acțiune explicită și consimțământ pentru trimiterea extraselor, pe lângă politica de proiect; trimite doar fragmentele permise. O referință necunoscută sau lipsa sursei lasă cazul neconfirmat. Datele din chat personal, secretele și sursele altor proiecte rămân în afara căutării. Citirea MCP, trimiterea la AI și scrierea la provider sunt permisiuni distincte.
- **Limita P0:** Prism cunoaște feature-urile și dovezile înregistrate sau conectate. Pentru un repo existent, PR-urile vechi devin parte din istoric prin asociere explicită și verificare. Codul nespecificat și PR-urile neasociate nu sunt convertite în afirmații de produs. Ask Prism refolosește aceeași vedere de dovezi pentru întrebări factuale; modelul poate sintetiza, fără a inventa istoric sau verdicte.

## Ce păstrăm în memorie

| Înregistrare | Contract propus |
|---|---|
| Afirmație despre comportament | Feature sau decizie sursă, ID/revizie, fragment și domeniu. Structura derivată pentru căutare nu schimbă textul sursă. Nu etichetăm afirmația „livrată” doar fiindcă apare în brief. |
| Observație de livrare | ID repo/PR, branch țintă, head și, unde există, commit integrat, starea providerului, momentele și actorii observați. Este legată de feature și reutilizată în review. |
| Relație între feature-uri | Perechea de feature-uri, tipul (`duplicat`, `extinde`, `conflict`, `relevant`), fragmentele/reviziile și cine a confirmat. Până la verdict, rezultatul rămâne candidat; nu intră în istoric ca fapt confirmat. |

Registrul, deciziile și observațiile rămân sursele de adevăr; indexul proiectului se poate reconstrui din ele. Rezultatele tranzitorii ale unui draft nesalvat nu devin vizibile altor colegi. La editarea unei surse, vechiul verdict rămâne în istoric, indexul preia revizia nouă și review-ul recitește candidatul înainte de confirmare. O verificare întârziată nu schimbă retroactiv un verdict al echipei.

## Exemplu de rezultat în UI (fixture V3)

> **Posibil duplicat · DR-12 „Favorite personale”** — „Un utilizator autentificat își regăsește favoritele după refresh.” Cererea ta descrie același rezultat. PR #21: integrat la 10:42 în branch-ul țintă; deschis de Dev A, merge de Manager conform GitHub. Persistența a fost testată pe `a8d7c21`; `main` curent nu a fost reverificat pentru acel comportament. **Deschide feature-ul** · **Propune o extindere**.

Pentru cererea „Fă implicit aceeași listă de favorite pentru toți utilizatorii”, Prism arată **Posibil conflict** cu cerința de pe DR-12, dacă se referă la aceeași listă implicită: „Fiecare utilizator vede numai propriile favorite.” Raportul citează cerința și dovada de pe DR-12 și, dacă există, decizia aprobată în sprijinul ei. „Adaugă o listă publică separată pentru recomandările echipei” poate fi o extindere compatibilă. Datele și numerele de mai sus sunt ilustrative; un test similar trebuie să treacă pe un domeniu fără ratinguri sau favorite.
