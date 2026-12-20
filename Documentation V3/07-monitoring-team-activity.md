# 07 — Monitoring: Team Activity

**Stare: specificație propusă.** Adăugăm **Team Activity** lângă **Logs** și **Development Costs** în Monitoring. Raportul răspunde la „Ce a făcut fiecare developer, pe ce proiecte și în ce perioadă?”. Folosește contribuțiile deja înregistrate în [Project Brain](02-project-brain.md), [Delivery](03-review-si-dovezi.md) și [fluxul de echipă](04-lucru-in-echipa.md). Funcționează și pe proiecte fără Grafana sau IBM.

## Ce vede echipa

- **P0 · Proiectul curent:** interval 7/30/90 de zile, implicit 30, și listă de activități cu filtrare după developer și tip de contribuție. Managerul vede rezumatul tuturor membrilor autorizați în proiect. Developerul vede implicit **Activitatea mea**. Detaliile de pe feature rămân vizibile conform drepturilor existente. Listele pe persoane se ordonează după nume, nu după numărul de contribuții.
- **P1 · Mai multe proiecte:** Managerul poate selecta proiectele pe care le administrează și vede rezumatul pe developer, cu defalcare per proiect. Agregarea folosește același interval și aceleași reguli de numărare. Dacă un PR apare în două proiecte autorizate, poate apărea în detaliile ambelor, dar o singură dată în totalul portofoliului. UI explică de ce suma subtotalurilor poate diferi de total.
- **Detalii din fiecare număr:** click pe `3 review-uri`, de exemplu, deschide cele trei înregistrări, cu feature, acțiune, dată, rol, sursă și link, plus SHA pentru dovezi legate de cod. Afișează intervalul și când au fost actualizate sursele. Permisiunile se aplică și la numerele agregate, numele membrilor, filtre, linkuri și detalii, nu doar la vizibilitatea tabului.

## Ce numărăm

| Indicator | Ce înseamnă și cui se atribuie |
|---|---|
| **Feature-uri propuse** | Înregistrări distincte create în interval, atribuite autorului înregistrat în Prism. Schimbarea responsabilului nu schimbă autorul și nu adaugă o propunere. |
| **PR-uri deschise / PR-uri integrate ale developerului** | PR-uri distincte asociate unor feature-uri, atribuite autorului PR-ului din GitHub după asocierea verificată a contului. Data deschiderii sau a integrării, după indicator, stabilește intervalul. Un PR poate apărea în ambele categorii. În detaliu, persoana care a făcut merge apare separat. |
| **Review-uri de feature trimise** | Review-uri formale înregistrate în Prism, atribuite reviewerului. Pentru același feature, același reviewer și aceeași țintă de review (revizia cerințelor și SHA-ul, dacă există), se numără o singură dată. |
| **Verificări manuale pe criterii** | Verdicte înregistrate, cu status, actor, criteriu, revizie și SHA unde se aplică. O retrimitere identică nu crește totalul; o reverificare pe alt SHA este o probă separată. În istoric se vede dacă verdictul nu mai este valabil pentru head-ul curent. |

Starea **În lucru** sau **Așteaptă review** poate apărea lângă feature ca stare curentă, separată de contribuțiile din interval. Categoriile nu se însumează într-un scor. Un PR poate reflecta lucru în pereche sau contribuții multiple; afișăm rolurile confirmate, fără să deducem cine a scris tot codul. Raportul măsoară **activitate observabilă**, nu ore lucrate, efort sau productivitate. Liniile de cod și numărul de commituri nu intră în raportul propus.

## Sursă, identitate și date incomplete

- Evenimentele Prism folosesc actorul autentificat, timpul înregistrat de server și ID-ul acțiunii. Rezultatele GitHub refolosesc observațiile Delivery, cu ID-ul stabil de repo/PR și al contului GitHub; asocierea cu membrul Prism este confirmată explicit. Numele afișat, adresa dintr-un commit și contul tehnic folosit la citire nu dovedesc identitatea developerului. Botul rămâne bot, iar conturile neasociate apar ca **Neatribuit** în sumarul proiectului, fără credit acordat unei persoane.
- Totalele se recalculează din aceleași surse ca detaliile. Același eveniment citit de două ori, reluarea după timeout sau asocierea aceluiași PR cu mai multe feature-uri nu cresc artificial numărul de PR-uri. Un PR extern fără asociere la un feature nu intră în raportul P0.
- Marcăm separat **Zero activitate observată**, **Sursă neconfigurată**, **Date parțiale** și **Ultima observație la…**. Dacă GitHub nu e disponibil, afișăm datele locale și ultima observație GitHub care mai poate fi prezentată conform accesului curent. Fără istoric sau identitate verificabilă, nu reconstruim contribuția din statusul `Done` ori din nume similare.
- Accesul multi-proiect este calculat pe server pentru fiecare proiect înainte de agregare. Proiectele fără drept de administrare nu apar în selectorul Managerului și nu contribuie la total. Activitatea locală și dovezile păstrate urmează aceleași reguli de acces și retenție ca feature-ul sursă; transcripturile private și telemetria din IDE nu sunt surse pentru acest raport.

## Exemplu pentru demo

| Membru | DishRating · ultimele 30 de zile | Ce se vede la click |
|---|---|---|
| **Dev A** | 1 feature propus · 1 PR deschis · 1 PR integrat | „Favorite personale”, PR #21 și data integrării. Managerul este afișat separat ca autor al merge-ului. |
| **Dev B** | 1 review trimis · 1 verificare manuală | Criteriul „favoritele persistă după refresh”, „Trecut manual”, momentul verificării și SHA-ul. |

Datele sunt ilustrative. În proba P1 adăugăm și RoomBooking: Managerul vede contribuțiile defalcate pe ambele proiecte, iar un proiect în care nu are drept de administrare nu apare nici în total.

## Acceptanță

1. Numărul afișat pentru fiecare indicator se poate reconstitui din detalii pentru aceeași perioadă; un refresh și o reîncercare nu dublează înregistrările.
2. PR-ul deschis de Dev A, verificarea lui Dev B și merge-ul efectuat de Manager rămân contribuții distincte. Un cont GitHub neasociat nu este atribuit pe baza numelui.
3. Developerul vede raportul propriu; o cerere directă pentru raportul agregat al colegului sau pentru un proiect neatribuit este refuzată. Accesul la un feature nu acordă acces la toate rapoartele individuale ale proiectului.
4. Când GitHub este indisponibil sau proiectul nu are provider, evenimentele Prism rămân vizibile, iar indicatorii dependenți de GitHub își arată acoperirea reală.
5. În vederea P1, filtrele și răspunsurile API nu includ proiecte neautorizate. Totalul portofoliului deduplică același PR pe baza identității provider/repo/PR, fără să ascundă proiectele în care a fost asociat.
