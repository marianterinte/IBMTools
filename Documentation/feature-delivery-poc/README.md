# Prism — planul POC pentru implementarea unui feature

**Stare:** documentația a precedat implementarea; analiza inițială pornește de la `ac4843f` în IBMTools. Consultă [stadiul și dovezile POC](04-roadmap-si-acceptanta.md#stadiu-si-dovezi) pentru ce este deja utilizabil și ce rămâne de verificat.

## Rezultatul urmărit

1. Pentru o cerere clară, utilizatorul scrie ce vrea, apasă **Review plan**, corectează dacă e nevoie și apasă **Execute**. Nu trebuie să intre în chat sau să reselecteze boardul și repo-ul. Întrebările de produs care schimbă decisiv implementarea apar punctual, în wizard.
2. Pagina feature-ului răspunde la „Ce am cerut?”, „Ce s-a schimbat?” și „Cum verific?”. Issue-ul, designul, diff-ul, preview-ul și dovezile se consultă în Prism; fiecare păstrează linkul către sursa originală.

**Domeniu:** proiectul demo DishRating, GitHub repo + Projects, runnerul .NET + React existent, un frame Figma salvat și o singură rulare de implementare activă. Fără configurare nouă per proiect, editor Figma, editor GitHub generalist, deploy automat, platformă multi-agent sau înlocuirea MVP-ului Azure DevOps/Figma.

## Index

| Document | Ce găsești |
|---|---|
| [01 — Analiza codului](01-analiza-codului.md) | Fluxul efectiv, fișierele implicate, cauzele fricțiunii, ce reutilizăm și ce lipsește. |
| [02 — Flux și design](02-flux-si-design.md) | Navigare, ecrane, reguli de clarificare, wireframes și stări de eroare. |
| [03 — Arhitectură și decizii](03-arhitectura-si-decizii.md) | Model de date, contracte API, aprobări, Git, surse și preview. |
| [04 — Roadmap și acceptanță](04-roadmap-si-acceptanta.md) | Ordinea de lucru, criterii de acceptanță, scenariu live și cazuri de recuperare. |

Documentul anterior [direcție de produs și idei de UX](../product-direction-and-ux.md) rămâne context istoric pentru abordarea centrată pe chat. Acest pachet propune separarea **Ask Prism** / **New feature** pentru POC. Specificațiile canonice ([aprobări](../dev-prism-ai-specs/09_CHAT_AND_ACTIONS.md#approval-model), [Git și preview](../dev-prism-ai-specs/10_AGENT_ORCHESTRATION.md), [invariante](../dev-prism-ai-specs/00_START_HERE.md#mandatory-invariants)) rămân punctul de referință. În particular, vezi [decizia de publicare](03-arhitectura-si-decizii.md#decizii-de-produs-si-implementare): `Execute` și aprobarea unui diff care nu există încă sunt două lucruri distincte în contractul actual.
