# 03 — Review de feature și dovezi pe commit

**Prioritate P0.** Un Developer poate duce un feature la review chiar dacă a scris codul în alt editor sau proiectul nu are runner Prism. Reviewerul trebuie să vadă în **Delivery** care cerințe au dovezi valabile, ce a rămas de verificat și de ce.

## Fluxul propus

1. **Cerință:** fiecare criteriu are un ID stabil în feature, text, revizie și tipul de dovadă așteptat: automat, manual sau ambele. Politica proiectului stabilește ce este obligatoriu. Reordonarea rândurilor nu schimbă identitatea; o modificare de comportament creează o revizie care trebuie reverificată. Astfel, înlocuirea formulării nu schimbă ce test este asociat, dar un rezultat vechi nu se transferă automat la o cerință modificată.
2. **Atașează pull request:** developerul alege un PR din repo-ul proiectului sau introduce linkul. Prism verifică la GitHub identitatea repo-ului și a PR-ului, branch-ul țintă, starea și head-ul. În P0, feature-ul poate avea mai multe referințe istorice, cu **un PR activ pentru review**. Atașarea e explicită și nu creează sau modifică issue-uri, branch-uri sau PR-uri. Dacă repo-ul nu corespunde, Prism arată ce repo este configurat și nu atașează PR-ul ca livrare verificată.
3. **Adu dovezile:** Prism citește checks accesibile pentru acel head și afișează sursa, momentul, rezultatul și linkul. O mapare criteriu ↔ check este confirmată în review pe o revizie definită; un job generic `build` dovedește compilarea, nu verifică implicit o regulă de business. Un job în așteptare, eșuat, anulat, sărit sau inaccesibil nu se transformă în rezultat `Trecut`. Dacă CI publică doar rezultatul unei suite, Prism arată dovada la nivel de suită; poate indica un test individual numai dacă raportul accesibil îl identifică și îl leagă de execuție și SHA (sau dacă are un check dedicat). Un link dat de utilizator rămâne referință până când e verificat.
4. **Review manual:** colegul vede pașii și condițiile, rulează proba pe commitul indicat și salvează `Trecut` sau `Respins`, cu o notă scurtă și, opțional, un link la artefact. Prism stabilește autorul și ora pe server. Review-ul arată clar de unde vine commitul testat și dacă revizia mediului de preview poate fi confirmată sau a fost doar declarată. Lipsa unui mediu sau a unui SHA confirmabil nu poate produce eticheta de probă confirmată. Regula de echipă propusă pentru P0: autorul nu poate acorda singur aprobarea finală pe propriul feature; observațiile lui rămân utile și vizibile.
5. **Rezumat de livrare:** Prism afișează „Dovezi suficiente în Prism” doar când criteriile obligatorii au dovezile cerute pe revizia evaluată și nu există conflict obligatoriu nerezolvat. Aceasta este starea de review a echipei, distinctă de aprobările GitHub și de merge. `Trecut`, `Eșuat`, `De verificat`, `Dovadă veche` și `Sursă indisponibilă` trebuie să fie inteligibile fără coduri de culoare.

## Ce conține o dovadă și când nu mai este curentă

| Element | Informație necesară |
|---|---|
| Criteriu | Proiect, feature, ID/revizie criteriu, tip de probă și maparea aprobată la check, dacă există. |
| Țintă verificată | Identitate repo, PR sau livrare locală, head; branch țintă și baza observată când dovada este pentru integrare. |
| Probă | Provider, ID stabil al check-ului sau al verdictului, rezultat, actor confirmat dacă există, dată, link, momentul ultimei observații și dacă sursa a putut fi verificată. |

- Un **head nou** păstrează dovezile vechi în istoric și cere verificări pentru noul head. Dacă Prism nu poate afla head-ul curent, arată „ultima observație la …”; nu reutilizează ca actual un head salvat fără să-l eticheteze.
- Un **criteriu, o mapare sau o decizie relevantă schimbată** invalidează confirmările ancorate în revizia veche. Un build valid își păstrează identitatea, dar legătura lui cu o cerință nouă nu este automată. Dacă branch-ul țintă avansează, verificările pure pe head rămân valabile pentru acel SHA, dar concluzia despre integrarea în baza nouă trebuie reverificată.
- Pentru **squash / rebase / merge queue**, SHA-ul rulat de CI poate diferi de head sau de commitul final integrat. P0 etichetează ținta observată și nu atribuie automat rezultatele altui SHA. Păstrează separat istoricul merge-ului și dovada că funcționalitatea e prezentă pe ramura observată acum.
- La trimiterea unui verdict, serverul reverifică o revizie concurentă și respinge confirmarea depășită. La review-ul final reverifică head-ul, criteriile și deciziile relevante. Refresh-ul și reîncercarea nu dublează dovezile. `Ready` local sau un PR legat nu oferă bypass pentru GitHub.

## Exemplu: două criterii și un singur build verde

| Criteriu propus | Dovadă arătată | Stare în Prism |
|---|---|---|
| `C-1`: Payload cu nume gol → `400` | Check API dedicat pe `a8d7c21`, cu link la execuția CI. | **Trecut automat** |
| `C-2`: Formularul rămâne utilizabil la 390 px | Pași: deschide preview-ul pentru `a8d7c21`, completează și trimite; verifică acțiunile și lipsa scrollului orizontal. | **De verificat manual** → **Trecut manual**, Dev B, ora și SHA, după probă |

Pe un PR nou la `b91cd04`, ambele dovezi pentru `a8d7c21` rămân accesibile în istoric. Când CI termină pe noul SHA, `C-1` se actualizează; Dev B vede că trebuie să repete verificarea `C-2`. Rândurile sunt exemple de date, fără nume de teste sau fișiere DishRating în mecanism.

## Compatibilitate și integrare

Păstrăm livrările existente și etichetăm verificările lor ca dovezi ale profilului vechi. Nu le migrăm la „testul X verifică criteriul Y” dacă istoricul nu conține acea legătură. Refactorul trebuie să păstreze difful, SHA-ul și operațiile existente din [Delivery V2](../Documentation%20V2.0/04-design-si-livrare.md). Delivery și Ask Prism consumă aceeași proiecție a dovezilor, ca să nu existe două verdicte diferite pentru aceeași revizie.
