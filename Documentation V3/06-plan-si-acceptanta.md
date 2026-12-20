# 06 — Ordinea de implementare și acceptanța demo-ului

**Stare: propunere pentru aprobare.** Primele două incrementuri pot evolua împreună. Raportul Team Activity pornește după ce contribuțiile și identitățile sunt înregistrate în fluxul de echipă și review.

| Ordine | Increment | Criteriu de ieșire |
|---|---|---|
| **1** | **Memorie și intrare în Project Brain:** index local pe proiect, date din feature-uri și decizii versionate, relații explicabile. | Cererea nouă afișează automat o potrivire și o sursă. Distinge feature-ul planificat de unul cu integrare observată. Acceptă drafturi chiar dacă analiza e indisponibilă. |
| **2** | **Echipa în același flux:** drafturi, responsabili, cereri de review și permisiuni explicite. | Managerul configurează sursele o singură dată. Doi Developeri pot propune și cere review pentru feature-uri diferite, pot vedea istoricul comun și nu pot schimba setările sau accesa proiectele neatribuite. |
| **3** | **PR existent, check-uri și verdict manual:** referințe la criterii și la commit, reconciliere la schimbarea dovezilor. | Un PR făcut în IDE este verificat pe repo-ul și SHA-ul aprobate. Buildul verde nu ascunde criteriul manual deschis. Un head nou nu moștenește rezultatele vechi. Project Brain poate arăta istoricul acelui PR. |
| **4** | **Generalizare și repetiție:** același parcurs pe DishRating și RoomBooking. | La al doilea proiect, review-ul și avertismentele funcționează cu alt domeniu, alt branch și fără runnerul DishRating. Rularea live pe repo-ul de demo se notează separat de fixture. |
| **5 — P0** | **Monitoring → Team Activity:** rezumat pe proiect și contribuții pe developer. | Managerul vede ce a propus Dev A și ce a verificat Dev B, cu detalii accesibile din numerele raportate. Fiecare Developer vede propriul raport. |
| **6 — P1** | **Team Activity pe mai multe proiecte:** vedere de portofoliu cu defalcare per proiect. | Totalurile agregă doar proiectele administrate de Manager. Același PR sau review nu este numărat de două ori în totalul comun. |

## Probe de acceptanță

| Caz | Ce verificăm |
|---|---|
| Duplicat cu titlu diferit | Cererea exprimă aceeași funcționalitate în alte cuvinte din domeniul proiectului. Apare candidatul, motivul, revizia și starea implementării. Textul nou rămâne în draft când deschizi feature-ul găsit. Nu creează automat o înregistrare dublă. |
| Conflict între feature-uri, inclusiv cu reguli de business | Propunerea schimbă rezultatul pentru același context, în dezacord cu o decizie activă sau un comportament documentat. Sunt citate ambele fragmente. Un om poate accepta ori respinge avertismentul, iar o excepție documentată sau un caz cu vocabular similar dar scop diferit nu e prezentat ca un conflict confirmat. |
| Conturi și lucru concurent | Manager + Dev A + Dev B în sesiuni separate, cu cel puțin un proiect inaccesibil developerilor. Drafturile diferite nu se suprascriu; dacă amândoi propun același lucru aproape simultan, după salvare recitirea înainte de review găsește înregistrarea colegului. O confirmare bazată pe revizie depășită primește conflict, nu rescrie verdictul anterior. |
| Cine și când | Ask Prism și Overview arată aceleași roluri ale actorilor. PR autor, reviewer și merge actor rămân distincți; o identitate neconfirmată apare ca necunoscută. O funcționalitate cu merge istoric și revert nu apare ca demonstrată pe branch-ul curent. |
| CI verde, criteriu deschis | Criteriul automat are check și SHA. Criteriul manual rămâne deschis până la verdictul colegului. Un job skip/pending sau un check cu același nume din alt repo/alt SHA nu se potrivește. Schimbarea head-ului marchează rezultatele istorice; schimbarea textului într-o nouă revizie invalidează dovada criteriului, nu istoricul. |
| Provider indisponibil | Registrul și lucrul local rămân utilizabile. Nu se extinde permisiunea și nu se confundă un refuz de acces, timeout sau repo gol cu lipsa funcționalității. Istoricul permis afișează ultima observație și spune ce nu s-a verificat acum. |
| Compatibilitate | Un feature V2 salvat, un briefing de design și o livrare DishRating veche rămân accesibile după upgrade. Cea din urmă păstrează rezultatul și limita profilului vechi; nu primește dovezi noi fabricate. |
| Proiect fără profil demo | RoomBooking trece parcursul complet. Un proiect gol poate salva prima cerere fără IBM, repo sau board și afișează inventarul gol. |
| Raport cu surse și acces corect | Un PR deschis de Dev A și integrat de Manager creditează rolurile distinct. Verificarea lui Dev B are criteriu și SHA. Filtrarea, refresh-ul și datele parțiale respectă [contractul Team Activity](07-monitoring-team-activity.md). |

Pentru Project Brain, pregătim un set etichetat de echipă cu **minimum 24 de cazuri**, repartizate între cele două domenii: duplicate reformulate (inclusiv RO/EN unde echipa folosește ambele), suprapuneri reale, conflicte, exemple compatibile și cazuri fără suficiente dovezi. Măsurăm câte referințe corecte apar în primele trei rezultate, ce sugestii greșite consumă timpul reviewerului și câte rezultate au proveniență utilă. Prag propus pentru pilot: cel puțin `80%` dintre cazurile pozitive să aibă o sursă relevantă în top 3, cu **zero** stări „implementat”, „conflict confirmat” sau „verificat” fără probele cerute. Rezultatele lipsă și falsele alarme se raportează separat. Dacă textul și semnalele declarate nu ajung la nivelul agreat, evaluăm potrivire semantică locală sau îmbogățirea vocabularului înainte să prezentăm căutarea ca pregătită pentru pilot.

## Demo-ul de echipă

- **Manager:** deschide proiectul deja configurat și arată repo-ul, sursa boardului verificată prin MCP, decizia activă și cei doi developeri. Setup-ul este făcut o dată; pe scenă arăți rezultatul, cu sursa și rolul.
- **Dev A:** formulează o cerere despre o capacitate deja existentă. Prism găsește rezultatul și arată feature-ul, legătura cu PR-ul și ce s-a verificat. Dev A schimbă cererea într-o extindere și atașează un PR pregătit, făcut în IDE.
- **Dev B:** deschide **De revizuit**, vede check-ul automat verde și criteriul manual rămas. Confirmă proba pentru SHA-ul indicat. Când head-ul se schimbă pe PR-ul de test, arată istoricul și faptul că noua revizie cere dovezi. Un conflict cu decizia activă poate fi arătat într-un draft separat, cu fragmente și opțiuni.
- **Manager:** deschide **Monitoring → Team Activity** și arată cum ajunge de la contribuția lui Dev A și verificarea lui Dev B la feature, PR și dovadă. Raportul este o vedere a acelorași date din Project Brain și Delivery.

Păstrăm un exemplu pregătit în caz de indisponibilitate a providerului, etichetat ca fixture sau observație salvată. La proba live înregistrăm buildul Prism, repo-ul, head-ul, providerul, tipul citirii și ce operații au fost simulate. Un `Connected` sau un link de tracker nu ține loc de citire MCP verificată. Pentru demo sunt suficiente citirile providerului, iar acțiunile de echipă rămân în Prism; nu e nevoie de merge live.

## Cum aflăm dacă merită pilotul

Dăm același tip de sarcină unui reviewer în **GitHub Projects + PR + CI** și în **Prism**: „Exista deja? Cine a făcut ce? Ce lipsește ca să putem livra acest SHA?” Contrabalansăm ordinea și folosim scenarii echivalente, ca al doilea parcurs să nu beneficieze doar din memorarea răspunsului. Notăm **timpul până la verdictul corect**, **criteriile neacoperite sau dovezile vechi ratate** și **numărul de treceri în alte instrumente**. Decidem pe rezultate ce merită extins: AI semantic, ingestie mai largă a istoricului, al doilea provider sau rulare automată pe mai multe stack-uri.
