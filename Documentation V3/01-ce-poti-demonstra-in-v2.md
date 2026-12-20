# 01 — Ce poți demonstra în V2, cu conturile existente

Ghid pentru o repetiție manuală. [Documentația conturilor](../Documentation%20V2.0/09-demo-echipa.md) descrie autentificarea și rolurile. Folosește două profiluri separate de browser. Pașii de inspecție nu cer publicare sau merge.

## Exemplu concret: build verde, dar încă lipsește o verificare

**Unde te uiți:** Manager → **Projects → DishRating → Features → Prism features → [feature cu livrare testată] → Delivery**. Dacă intri din Overview și vezi **Review delivery**, butonul duce la același tab. În Delivery caută mai jos **Configured checks passed** și **Acceptance criteria coverage**. Secțiunea apare doar dacă feature-ul are o livrare, iar rândurile depind de criteriile salvate pe planul lui. Un record local sau un brief salvat nu generează rezultate de test.

| Exemplu de rând | Ce poate afișa V2 | De ce |
|---|---|---|
| `POST /api/dishes returns 400 for a blank name` | **Automated check passed** și SHA | Numai dacă planul a folosit profilul `CreateDish`, formularea este recunoscută și verificările au trecut pe un commit valid. |
| `Formularul poate fi folosit la 390 px fără scroll orizontal` | **Manual verification required** | Acea rulare nu are o probă automată asociată acestui criteriu. Preview-ul permite inspecția, dar V2 nu salvează verdictul manual pe rând. |

Tabelul descrie perechea de criterii pe care ai vrea s-o vezi în repetiție. Nu presupune că sunt deja pe aceeași înregistrare. [Documentația Delivery](../Documentation%20V2.0/04-design-si-livrare.md) consemnează o livrare istorică la `0099341bb9cc` cu verificări trecute și preview; nu confirmă că recordul mai există pe stație sau că are exact aceste criterii. Dacă recordul nu mai e disponibil, folosește altă livrare testată și citește criteriile ei reale. Dacă nicio livrare nu acoperă automat și manual câte un criteriu, exemplul complet trebuie pregătit pe un proiect de test; nu îl prezenta ca stare verificată a bazei curente.

**Ce vede Developerul:** deschide același feature din contul atribuit. Poate vedea **Delivery**, rezultatele și **View tested diff**. Din **Overview** poate lăsa un comentariu cu observația sa, iar Managerul vede autorul după recitire. **Ask about this feature** poate răspunde din înregistrările salvate, inclusiv la întrebări despre teste și ce lipsește. Pornirea preview-ului de branch și publicarea din Prism sunt acțiuni de Manager în fluxul actual. Dacă Managerul pornește preview-ul în repetiție, colegul îl poate inspecta pe stația demo; asta nu creează o dovadă sau un verdict în Prism.

## Ce arată și ce lipsește

| Moment | Disponibil în V2 | Golul acoperit de V3 |
|---|---|---|
| Managerul pregătește proiectul | Setup, roluri și acces pe proiect, integrări și profil AI. Poate adăuga un al doilea Developer din **Admin dashboard**. | Două persoane pot conduce independent propriile feature-uri prin draft, implementare externă, atașare PR și review colegial. |
| Developerul verifică ce s-a testat | Citește criteriile, logul și diff-ul unei livrări Prism. Maparea automată are două cazuri cu formulări recunoscute, pentru `CreateDish` și `DeleteDish`. | Criterii cu identitate stabilă, rezultate CI pe un PR făcut în orice IDE și verdict manual legat de revizie și commit. |
| Developerul întreabă ce există | Registru și Ask Prism cu răspunsuri pe feature; proba de rating cere declanșare explicită și recunoaște un caz fix. | La completarea unei cereri noi, Prism caută automat feature-uri și decizii relevante, arată ce știe și avertizează când identifică suprapuneri sau posibile conflicte. |
| Proiectul e altul decât DishRating | Registrul, deciziile, comentariile și configurația de proiect funcționează separat de runner; există starter local .NET + React. | Un proiect nou își verifică propriile PR-uri și rezultate CI, fără configurare specială a runnerului DishRating. |

**Referințe în cod:** [Delivery UI](../web/src/FeatureDeliveryView.tsx#L118), [acoperirea criteriilor](../web/src/DeliveryCriteriaCoverage.tsx), [maparea V2](../src/DevPrism.Api/Ai/FeatureVerification.cs), [colaborarea](../web/src/FeatureCollaboration.tsx), [faptele Ask Prism](../src/DevPrism.Api/Ai/ProjectChatFacts.cs#L73).
