# IBM DEV PRISM-AI — Rezumat de produs

**Propunere: un demo despre cum poate AI să folosească date din instrumentele echipei prin MCP. Dacă demo-ul stârnește interes, următorul pas este un pilot intern cu echipe voluntare.**

## 1. Scopul

Prism demonstrează o direcție în care credem că merge dezvoltarea software: **AI folosește context din instrumentele pe care echipa le are deja și îl aplică într-un flux de lucru pe care oamenii îl pot verifica și controla.** MCP (Model Context Protocol) permite accesul la surse autorizate; demo-ul arată cum această conectivitate devine utilă într-un flux pe care îl pot urmări deopotrivă developerii, arhitecții și managerii.

## 2. Ce face acum

- **Centralizează feature-ul într-o interfață web ușor de folosit.** După conectarea integrărilor, poți deschide un card GitHub Projects citit prin MCP și vedea în același loc brief-ul, referința de design, deciziile aprobate și, unde există, diff-ul, testele și PR-ul. Pentru activitățile suportate rămâi în Prism; linkurile către sursele originale sunt disponibile când ai nevoie de ele.
- **Păstrează contextul dincolo de conversație.** Deciziile și dovezile de livrare rămân legate de feature. Cu **Ask Prism** poți căuta în registru și verifica la cerere un eșantion din repo și board, inclusiv fără să trimiți date la IBM.
- **Arată un flux AI de la cerință la review.** În demo-ul DishRating, revizuiești planul și inspectezi diff-ul real și rezultatele testelor. Publicarea și merge-ul au confirmări separate. **VS Code** rămâne locul pentru editare și debugging; **Prism** oferă imaginea de ansamblu: cerința, deciziile și stadiul livrării.

În prezent, Prism este un prototip local pentru un singur operator.

## 3. Scalare pentru uz intern

- **Invitație la pilot.** Dacă demo-ul stârnește interes, invităm developerii, arhitecții, reviewerii și managerii interesați să propună fluxuri reale de lucru și să participe la un pilot restrâns. Urmărim dacă Prism reduce trecerile între aplicații și dacă echipele găsesc mai ușor contextul necesar pentru review.
- **Un workspace comun, cu roluri clare.** Pentru demo-ul multi-user, propunem autentificare cu utilizatori de test preîncărcați în PostgreSQL. Arhitectul sau managerul configurează proiectul, integrările și accesul; developerii lucrează în același workspace, comentează pe taskuri și urmăresc review-urile. Pentru uz intern, evaluăm autentificarea corporativă și permisiunile pe proiect.
- **Resurse pentru o versiune cloud robustă.** Dacă pilotul confirmă utilitatea, propunem alocarea de timp de inginerie și resurse cloud pentru o versiune operabilă la nivel de echipă: aplicație web găzduită în Azure, PostgreSQL gestionat, acces separat pe proiecte, gestionarea secretelor, jurnal de audit și monitorizare. **Azure Functions** este o opțiune de evaluat pentru evenimente și unele sarcini de fundal; execuția codului ar avea nevoie de un mediu izolat.
- **Memorie de proiect și semnalarea conflictelor de business logic.** Un exemplu de validat: o decizie permite jumătăți de stea, dar o cerință nouă sau codul acceptă doar valori întregi. Prism ar indica sursele și reviziile, iar echipa ar confirma dacă este un conflict. Astăzi avem decizii versionate și căutare lexicală în PostgreSQL; căutarea semantică (de exemplu, RAG cu `pgvector`) și detectarea automată rămân direcții de dezvoltare.

**Ce cerem după demo:** să identificăm una sau două echipe voluntare și câte un flux de lucru de testat. Rezultatele pilotului ne vor spune dacă merită să alocăm resurse pentru extindere.
