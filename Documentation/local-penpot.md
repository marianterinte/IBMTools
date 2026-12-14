# Penpot local și conectorul Prism

Penpot 2.20.0 rulează separat de Prism și de preview-ul DishRating, în mașina Podman rootless existentă. Interfața este la [http://127.0.0.1:9001/](http://127.0.0.1:9001/). PostgreSQL, Valkey, backendul și serviciul de export nu au porturi publicate. Conturile și fișierele Penpot sunt locale, în volume dedicate; nu folosesc baza de date Prism.

## Pornire și oprire pe Windows

Din rădăcina repo-ului, în PowerShell 7, cu mașina Podman rootless deja pornită:

```powershell
.\infra\penpot-local.ps1 -Action Start
.\infra\penpot-local.ps1 -Action Status
.\infra\penpot-local.ps1 -Action Stop
```

Dacă executabilul Podman nu este în PATH, adaugă `-PodmanPath` cu calea folosită pe stația ta. Prima pornire descarcă imaginile lipsă și inițializează baza de date; interfața poate apărea înainte ca API-ul să fie gata. Oprirea păstrează volumele și nu oprește mașina Podman sau DishRating. Păstrează privat fișierul de configurare generat în `.local/penpot` și nu îl șterge cât timp folosești volumele. Această instalare este pentru o stație de lucru de încredere, nu pentru expunere în rețea: permite conturi locale fără verificare prin e-mail și folosește HTTP pe loopback. Nu publică MCP sau consola administrativă Penpot.

## Conectează contul, apoi alege fișierele

1. În Penpot, generează un token din **Your account → Integrations → Personal access tokens**. Nu îl pune în chat sau într-un link.
2. Deschide [Connectivity → Global → Penpot](https://localhost:5081/settings/mcp?provider=penpot) sau cardul **Penpot** din **Connectivity → This project**. Alege **Conectează Penpot**, introdu tokenul, apoi apasă **Salvează și conectează**. Nu ai nevoie de un fișier la acest pas. Cardul devine verde, **Connected**, după ce API-ul confirmă un profil autentificat. Un token respins nu înlocuiește tokenul deja salvat.
3. În proiectul Prism ales, deschide **Connectivity → This project → Penpot**, salvează adresa completă din editor și apasă **Verifică fișierul**. Nu mai reintroduci tokenul. Folosește un cont Penpot cu acces la fișier. Un card verde confirmă contul, nu permisiunile pentru fiecare fișier.
4. Prism afișează numele, numărul de pagini, obiecte și componente, plus revizia. Un răspuns parțial înseamnă că metadatele au fost citite, dar statisticile nu au putut fi confirmate complet.

Ca la GitHub Projects, **Global** și **This project** folosesc aceeași conectare pe acest PC. Tokenul se păstrează criptat prin Windows DPAPI, pentru utilizatorul curent, nu în browser sau în baza de date Prism. După repornire, Prism verifică automat tokenul la prima cerere de stare; cardul nu devine verde până când verificarea reușește. Poți repeta proba fără să reintroduci tokenul, cu **Verifică conexiunea**. **Deconectează pe acest PC** șterge copia locală pentru toate proiectele, dar păstrează linkurile. Revocarea tokenului se face separat în Penpot.

Conectorul folosește API-ul Penpot, nu MCP. Acceptă linkuri doar de la instanța locală de pe portul 9001 și păstrează doar identificatorii de fișier, pagină și echipă, nu tokenuri de partajare. Dacă un link salvat înainte de această actualizare nu se deschide în editor, înlocuiește-l cu adresa completă copiată din Penpot. Conectorul nu modifică designul, nu citește documente integrale, nu trimite metadatele către IBM și nu le include automat în Ask Prism. Nu necesită o migrare a bazei Prism.

## Verificare locală — 14 decembrie 2026

- **Verificat local (Prism Release, pachet 20261214-150118-770):** în Chrome, cardul Penpot apare lângă GitHub Projects în ambele secțiuni. Cu un PAT de test validat, cardul a afișat **Connected** cu stilul de succes în **Global** și în **This project**, fără să expună tokenul în pagină.
- **Verificat cu date de test pe instanța Penpot 2.20.0:** Prism a salvat PAT-ul înainte să existe fișierul. Un token respins (HTTP 422) nu a schimbat conectarea existentă sau fișierul criptat. După repornire, prima cerere de stare a reconfirmat tokenul. Prism a citit fișierul asociat fără să primească token în cererea de citire (1 pagină, 0 obiecte, 0 componente, revizia 0).
- **Verificări de izolare:** salvarea tokenului fără antetul Origin a primit HTTP 403; linkul extern a primit 400; citirea selecției prin alt proiect a primit 404. Linkul local a păstrat identificatorul echipei, dar nu parametrul de partajare. Deconectarea a eliminat numai copia locală a PAT-ului și a blocat citirea, fără să elimine linkul.
- Datele temporare au fost curățate și tokenurile de probă revocate. Nu au fost folosite contul sau designul operatorului. Buildurile Prism au trecut, iar Penpot și DishRating au continuat să răspundă. Aceasta nu este o dovadă de conectare prin MCP.
