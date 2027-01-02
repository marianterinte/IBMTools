# DEV PRISM AI — Documentație V1

Acesta este indexul documentației Prism. **`docs/` este singura sursă pentru comportamentul curent.** V1 este versiunea documentației, nu o versiune lansată a aplicației. Actualizăm pagina responsabilă de subiect în același loc. Ghidurile și auditurile anterioare consolidării rămân în istoricul Git (de exemplu la `aef303d`).

Prism este workspace-ul web local în care echipa păstrează un feature, deciziile aprobate și dovezile pe commit. Developerii pot implementa și depana în IDE-ul lor, iar echipa revine în Prism pentru a verifica ce s-a cerut, ce s-a testat și ce mai rămâne de verificat. Un build verde nu confirmă automat fiecare criteriu.

## Folosești Prism

| Subiect | Ghid |
|---|---|
| Proiecte, registru, Kanban, import și publicare de issue-uri | [Workspace și Features](workspace.md) |
| Căutare locală, comparație la cerere și schimbarea regulilor | [Project Brain](project-brain.md) · [Conflicte semantice](conflicte-semantice.md) · [Analiza impactului](analiza-impactului.md) |
| PR din IDE, criterii, dovezi și roluri | [Review și lucru în echipă](review-si-echipa.md) |
| Întrebări, profil IBM și citiri de surse | [Ask Prism](ask-prism.md) · [Conectivitate](conectivitate.md) |
| Brief, design opțional și frame-uri | [Design feature](design.md) |
| Code, implementare, preview, revizie și merge | [Delivery](livrare.md) · [Runner gestionat](runner-gestionat.md) |
| Sugestii AI și reguli de produs care trebuie păstrate | [Feature suggestions și Project Specs](feature-suggestions-si-project-specs.md) |
| Logs, costuri și activitate pe proiect | [Monitoring](monitoring.md) |

## Pornești, demonstrezi sau dezvolți

| Subiect | Ghid |
|---|---|
| Pornire completă sau numai Prism | [Demo local](demo-local.md) · [Operare pe Windows](operare-windows.md) |
| Conturi demo și scenarii cu roluri diferite | [Demo de echipă](demo-echipa.md) |
| Prezentare și scenarii de rezervă | [Showcase Ask Prism + MCP](prezentare-mcp.md) |
| Componente, persistență și contracte HTTP | [Arhitectură și API](arhitectura-si-api.md) · [Decizii tehnice](decizii.md) |
| Repetiție și dovezi locale, simulate sau live | [Verificare](verificare.md) |

Pentru exemple complete, începe cu [o cerere adusă din GitHub](workspace.md#caz-de-lucru-o-cerere-a-intrat-mai-întâi-în-github), [extinderea catalogului DishRating](livrare.md#caz-existent-extinderea-catalogului-dishrating) sau [review-ul unei rezervări de sală](review-si-echipa.md#alegerea-dovezii-pentru-fiecare-criteriu).

## Limite actuale

- **Boardul și registrul sunt distincte.** GitHub Projects oferă Kanban, asociere, import explicit și publicare confirmată. Nu există sincronizare automată în ambele sensuri. Azure DevOps permite verificarea unui work item salvat, nu listare de board, import sau publicare.
- **Review-ul și execuția sunt distincte.** Un PR făcut în IDE poate fi revizuit fără runner. Implementarea automată în Prism folosește profilul DishRating sau starterul gestionat .NET + React. Publicarea, scrierea pe board și merge-ul au confirmări separate.
- **Analiza semantică este disponibilă implicit**, cu politica stației și preferința proiectului respectate. Trimiterea fragmentelor la IBM cere confirmare explicită. Prism nu extrage reguli din întregul cod și nu stabilește automat verdictul.
- [Prism Project MCP pentru IDE-uri](propuneri/prism-project-mcp.md) este o propunere. Se menține sub `propuneri/` cât timp funcția nu există în produs.
